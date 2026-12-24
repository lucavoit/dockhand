using System.Text.Json;
using System.Text.Json.Serialization;
using Dockhand.Core.Configuration;
using Dockhand.Core.Runtime;
using Dockhand.Device;

namespace Dockhand.Editor;

/// <summary>
/// profile.json as the editor sees it: read, change slots and pages, write back atomically.
/// The running deck picks up every save by itself (it watches the file).
/// </summary>
public sealed class ProfileDocument
{
    private static readonly JsonSerializerOptions WriteOptions = new(ProfileJson.Options)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private DateTime _lastWrite;

    public ProfileDocument(string path)
    {
        Path = path;
        Profile = Read();
        _current = Serialize();
    }

    public string Path { get; }
    public Profile Profile { get; private set; }
    public bool Dirty { get; private set; }

    /// <summary>Where a hand-written profile (with comments) is kept before the editor first rewrites it.</summary>
    public string BackupPath => Path + ".bak";

    public IReadOnlyList<string> Pages => [.. Profile.Pages.Keys];

    private Profile Read()
    {
        if (!File.Exists(Path))
        {
            _lastWrite = DateTime.MinValue;
            return Parse("{}");
        }
        _lastWrite = File.GetLastWriteTimeUtc(Path);
        return Parse(File.ReadAllText(Path));
    }

    private static Profile Parse(string json)
    {
        var profile = ProfileJson.Parse(json);
        profile.Pages = new Dictionary<string, Page>(profile.Pages, StringComparer.OrdinalIgnoreCase);
        profile.Menus = new Dictionary<string, DeckMenu>(profile.Menus, StringComparer.OrdinalIgnoreCase);
        if (profile.Pages.Count == 0)
            profile.Pages["main"] = new Page();
        return profile;
    }

    /// <summary>True if someone else saved the file since we read or wrote it.</summary>
    public bool ChangedOnDisk => File.Exists(Path) && File.GetLastWriteTimeUtc(Path) != _lastWrite;

    /// <summary>Reads the file again. Edits made elsewhere can't be undone here; an import can.</summary>
    public void Reload(bool undoable = false)
    {
        Profile = Read();
        if (undoable)
        {
            Changed();
        }
        else
        {
            _undo.Clear();
            _redo.Clear();
            _current = Serialize();
        }
        Dirty = false;
    }

    // ---- undo ----

    private const int MaxUndo = 100;
    private static readonly TimeSpan MergeWindow = TimeSpan.FromSeconds(1.5);
    private readonly List<Step> _undo = [];
    private readonly List<Step> _redo = [];
    private string _current;
    private string? _mergeKey;
    private long _lastChange;

    /// <summary>The whole profile before (undo) or after (redo) an edit, and the page the edit was on.</summary>
    private sealed record Step(string Json, string? Page);

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Counts edits and steps through them, to tell whether an "Undo" offered earlier still means the same.</summary>
    internal int Edits { get; private set; }

    /// <summary>
    /// Records an edit. Edits with the same merge key in quick succession, such as typing a
    /// title or dragging a slider, become one undo step.
    /// </summary>
    private void Changed(string? mergeKey = null, string? page = null)
    {
        Dirty = true;
        var now = Serialize();
        if (now == _current)
            return;
        var merge = mergeKey is not null && mergeKey == _mergeKey && _undo.Count > 0
            && System.Diagnostics.Stopwatch.GetElapsedTime(_lastChange) < MergeWindow;
        if (!merge)
        {
            Edits++;
            _undo.Add(new Step(_current, page));
            if (_undo.Count > MaxUndo)
                _undo.RemoveAt(0);
        }
        _redo.Clear();
        _current = now;
        _mergeKey = mergeKey;
        _lastChange = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    /// <summary>Takes the last edit back. Returns the page it was on, if it was about one.</summary>
    public string? Undo() => Travel(_undo, _redo);

    public string? Redo() => Travel(_redo, _undo);

    private string? Travel(List<Step> from, List<Step> to)
    {
        if (from.Count == 0)
            return null;
        Edits++;
        var step = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(new Step(_current, step.Page));
        Profile = Parse(step.Json);
        _current = step.Json;
        _mergeKey = null;
        Dirty = true;
        return step.Page;
    }

    public Slot? Get(string page, Control control) => Profile.Pages.GetValueOrDefault(page)?.Get(control);

    /// <summary>Puts a slot on a control. See <see cref="Changed"/> for <paramref name="mergeKey"/>.</summary>
    public void Set(string page, Control control, Slot? slot, string? mergeKey = null)
    {
        Place(page, control, slot);
        Changed(mergeKey, page);
    }

    private void Place(string page, Control control, Slot? slot)
    {
        var p = Profile.Pages.GetValueOrDefault(page) ?? throw new KeyNotFoundException($"No page '{page}'");
        var list = control.Type switch
        {
            ControlType.Key => p.Keys,
            ControlType.Button => p.Buttons,
            _ => p.Knobs,
        };
        while (list.Count <= control.Index)
            list.Add(null);
        list[control.Index] = slot;
        while (list.Count > 0 && list[^1] is null)
            list.RemoveAt(list.Count - 1);
    }

    public void Edit(Action<Profile> change, string? mergeKey = "section")
    {
        change(Profile);
        Changed(mergeKey);
    }

    /// <summary>Stands for the screensaver where an undo step names its page; no page can be called that.</summary>
    internal const string ScreensaverPage = "\0screensaver";

    public void SetScreen(ScreenSettings? screen, string mergeKey = "screen")
    {
        Profile.Screen = screen;
        Profile.SleepAfterMinutes = 0; // moved into "screen"
        Changed(mergeKey, ScreensaverPage);
    }

    public string AddPage(string? name = null)
    {
        name = string.IsNullOrWhiteSpace(name) ? UniqueName("page") : name.Trim();
        if (Profile.Pages.ContainsKey(name))
            throw new InvalidOperationException($"A page named '{name}' already exists.");
        Profile.Pages[name] = new Page();
        Changed();
        return name;
    }

    /// <summary>Adds the page of an extra pad: a grid of keys of its own, and perhaps knobs.</summary>
    public string AddPad(int rows = 2, int columns = 3, int knobs = 0)
    {
        var name = UniqueName("pad");
        Profile.Pages[name] = new Page { Pad = new PadShape { Rows = rows, Columns = columns, Knobs = knobs } };
        Changed();
        return name;
    }

    /// <summary>Resizes a pad. Keys that no longer fit are dropped; Undo brings them back.</summary>
    public void SetPadShape(string page, int rows, int columns, int knobs)
    {
        var p = Profile.Pages.GetValueOrDefault(page);
        if (p?.Pad is not { } shape)
            return;
        shape.Rows = Math.Clamp(rows, 1, PadShape.MaxSide);
        shape.Columns = Math.Clamp(columns, 1, PadShape.MaxSide);
        shape.Knobs = Math.Clamp(knobs, 0, PadShape.MaxKnobs);
        if (p.Keys.Count > shape.KeyCount)
            p.Keys.RemoveRange(shape.KeyCount, p.Keys.Count - shape.KeyCount);
        if (p.Knobs.Count > shape.Knobs)
            p.Knobs.RemoveRange(shape.Knobs, p.Knobs.Count - shape.Knobs);
        Changed("padshape " + page, page);
    }

    /// <summary>Renames a page and updates "go to page" keys that point at it.</summary>
    public void RenamePage(string from, string to)
    {
        to = to.Trim();
        if (string.Equals(from, to, StringComparison.Ordinal))
            return;
        if (to.Length == 0 || (Profile.Pages.ContainsKey(to) && !string.Equals(from, to, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Cannot rename to '{to}'.");
        // Keep page order: rebuild the dictionary.
        var pages = new Dictionary<string, Page>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, page) in Profile.Pages)
            pages[string.Equals(name, from, StringComparison.OrdinalIgnoreCase) ? to : name] = page;
        Profile.Pages = pages;
        if (string.Equals(Profile.StartPage, from, StringComparison.OrdinalIgnoreCase))
            Profile.StartPage = to;
        JsonElement? Renamed(string action, JsonElement? settings)
        {
            if (action != "deck.page" || settings is not { ValueKind: JsonValueKind.Object } s
                || !s.TryGetProperty("page", out var target) || !string.Equals(target.GetString(), from, StringComparison.OrdinalIgnoreCase))
                return settings;
            var obj = System.Text.Json.Nodes.JsonNode.Parse(s.GetRawText())!.AsObject();
            obj["page"] = to;
            return JsonSerializer.SerializeToElement(obj);
        }
        foreach (var slot in Slots().Select(s => s.Slot).Concat(Profile.Menus.Values.SelectMany(m => m.Entries ?? [])))
        {
            slot.Settings = Renamed(slot.Action, slot.Settings);
            foreach (var extra in slot.Extras)
                extra.Settings = Renamed(extra.Action, extra.Settings);
        }
        ChangePagePicks(p => string.Equals(p.Id, from, StringComparison.OrdinalIgnoreCase) ? p with { Id = to, Name = to } : p);
        Changed();
    }

    /// <summary>Keeps the order and names in menus of pages in step with the pages.</summary>
    private void ChangePagePicks(Func<MenuPick, MenuPick?> change)
    {
        foreach (var (name, menu) in Profile.Menus.Where(m => m.Value is { Show: "pages", Items: not null }).ToList())
        {
            var items = menu.Items!.Select(change).OfType<MenuPick>().ToList();
            Profile.Menus[name] = menu with { Items = items.Count == 0 ? null : items };
        }
    }

    public void DeletePage(string name)
    {
        if (Profile.Pages.Count <= 1)
            throw new InvalidOperationException("The last page cannot be deleted.");
        Profile.Pages.Remove(name);
        if (string.Equals(Profile.StartPage, name, StringComparison.OrdinalIgnoreCase))
            Profile.StartPage = null;
        ChangePagePicks(p => string.Equals(p.Id, name, StringComparison.OrdinalIgnoreCase) ? null : p);
        Changed();
    }

    // ---- menus ----

    /// <summary>Every control with something on it, on all pages.</summary>
    private IEnumerable<(string Page, Control Control, Slot Slot)> Slots() =>
        from page in Profile.Pages
        from list in new[] { (ControlType.Key, page.Value.Keys), (ControlType.Button, page.Value.Buttons), (ControlType.Knob, page.Value.Knobs) }
        from item in list.Item2.Select((slot, index) => (slot, index))
        where item.slot is not null
        select (page.Key, new Control(list.Item1, item.index), item.slot);

    /// <summary>The menus a control opens, with any kind of press.</summary>
    private static IEnumerable<string> MenusOf(Slot slot) => slot.Extras.Select(e => e.Menu).Prepend(slot.Menu).OfType<string>();

    /// <summary>The controls that open a menu.</summary>
    public IReadOnlyList<(string Page, Control Control)> OpenersOf(string menu) =>
        [.. Slots().Where(s => MenusOf(s.Slot).Contains(menu, StringComparer.OrdinalIgnoreCase)).Select(s => (s.Page, s.Control))];

    /// <summary>Adds a menu, or replaces the one with that name.</summary>
    public void SetMenu(string name, DeckMenu menu, string? mergeKey = null)
    {
        Profile.Menus[name] = menu;
        Changed(mergeKey);
    }

    /// <summary>Renames a menu, also on every control that opens it.</summary>
    public void RenameMenu(string from, string to)
    {
        to = to.Trim();
        if (string.Equals(from, to, StringComparison.Ordinal))
            return;
        if (to.Length == 0)
            throw new InvalidOperationException("A menu needs a name.");
        if (Profile.Menus.ContainsKey(to) && !string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"There is a menu named '{to}' already.");
        // Keep the order: rebuild the dictionary.
        Profile.Menus = Profile.Menus.ToDictionary(m => string.Equals(m.Key, from, StringComparison.OrdinalIgnoreCase) ? to : m.Key, m => m.Value, StringComparer.OrdinalIgnoreCase);
        foreach (var (page, control) in OpenersOf(from))
        {
            var slot = Get(page, control)!;
            if (string.Equals(slot.Menu, from, StringComparison.OrdinalIgnoreCase))
                slot.Menu = to;
            foreach (var extra in slot.Extras.Where(e => string.Equals(e.Menu, from, StringComparison.OrdinalIgnoreCase)))
                extra.Menu = to;
        }
        Changed();
    }

    /// <summary>Deletes a menu. Controls that opened it get their own press back, or become empty.</summary>
    public void DeleteMenu(string name)
    {
        if (Profile.IsReadyMade(name))
            throw new InvalidOperationException($"The menu '{name}' is always there.");
        var openers = OpenersOf(name);
        Profile.Menus = Profile.Menus.Where(m => !string.Equals(m.Key, name, StringComparison.OrdinalIgnoreCase)).ToDictionary(StringComparer.OrdinalIgnoreCase);
        foreach (var (page, control) in openers)
        {
            var slot = Get(page, control)!;
            bool Opens(string? menu) => string.Equals(menu, name, StringComparison.OrdinalIgnoreCase);
            if (Opens(slot.Menu))
                slot.Menu = null;
            if (Opens(slot.Double?.Menu))
                slot.Double = null;
            if (Opens(slot.Long?.Menu))
                slot.Long = null;
            if (slot.Action.Length == 0 && slot.Menu is null && slot.Display is null && !slot.Extras.Any())
                Place(page, control, null);
        }
        Changed();
    }

    /// <summary>
    /// Sets the programs a page is shown for. A program belongs to one page, so it is taken off
    /// any other.
    /// </summary>
    public void SetPageLook(string name, string? icon, string? color)
    {
        if (Profile.Pages.GetValueOrDefault(name) is not { } page)
            return;
        (page.Icon, page.Color) = (string.IsNullOrWhiteSpace(icon) ? null : icon, string.IsNullOrWhiteSpace(color) ? null : color);
        Changed("pagelook " + name, name);
    }

    public void SetPageApps(string name, IEnumerable<string> apps)
    {
        var list = apps.Select(a => a.Trim()).Where(a => a.Length > 0).DistinctBy(DeckRuntime.AppKey).ToList();
        var keys = list.Select(DeckRuntime.AppKey).ToHashSet();
        foreach (var (other, page) in Profile.Pages)
        {
            if (string.Equals(other, name, StringComparison.OrdinalIgnoreCase))
                page.Apps = list.Count > 0 ? list : null;
            else if (page.Apps?.RemoveAll(a => keys.Contains(DeckRuntime.AppKey(a))) > 0 && page.Apps.Count == 0)
                page.Apps = null;
        }
        Changed(page: name);
    }

    /// <summary>The page the "home" button goes to, and the first one shown.</summary>
    public void SetHomePage(string name)
    {
        Profile.StartPage = name;
        Changed();
    }

    public void SetBrightness(int value)
    {
        Profile.Brightness = Math.Clamp(value, 0, 100);
        Changed("brightness");
    }

    private string UniqueName(string stem)
    {
        for (var i = 2; ; i++)
        {
            var name = $"{stem}{i}";
            if (!Profile.Pages.ContainsKey(name))
                return name;
        }
    }

    public string Serialize() => JsonSerializer.Serialize(Profile, WriteOptions);

    /// <summary>Writes the file. A hand-written file with comments is copied to <see cref="BackupPath"/> once, first.</summary>
    public void Save()
    {
        var dir = System.IO.Path.GetDirectoryName(Path)!;
        Directory.CreateDirectory(dir);
        if (File.Exists(Path) && !File.Exists(BackupPath) && HasComments(File.ReadAllText(Path)))
            File.Copy(Path, BackupPath);
        var temp = Path + ".tmp";
        File.WriteAllText(temp, Serialize() + Environment.NewLine);
        File.Move(temp, Path, overwrite: true);
        _lastWrite = File.GetLastWriteTimeUtc(Path);
        Dirty = false;
    }

    internal static bool HasComments(string json)
    {
        var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(json),
            new JsonReaderOptions { CommentHandling = JsonCommentHandling.Allow, AllowTrailingCommas = true });
        try
        {
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.Comment)
                    return true;
            }
        }
        catch (JsonException)
        {
        }
        return false;
    }
}
