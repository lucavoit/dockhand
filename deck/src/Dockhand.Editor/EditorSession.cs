using System.Text.Json;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using Dockhand.Core.Remote;
using Dockhand.Core.Runtime;
using Dockhand.Device;

namespace Dockhand.Editor;

/// <summary>
/// Everything the editor window shows, without any UI code: the profile being edited, the
/// selected page and control, and key images (live from the running deck, or drawn locally).
/// </summary>
public sealed partial class EditorSession : IDisposable
{
    private readonly DeckClient _client;
    private DeckSnapshot? _live;
    private string? _lastLivePage;
    private bool _polling;
    private bool _disposed;

    public EditorSession(DeckPaths paths, ActionCatalogView? catalog = null, DeckClient? client = null)
    {
        _client = client ?? new DeckClient();
        Paths = paths;
        Document = new ProfileDocument(paths.ProfilePath);
        Catalog = catalog ?? new ActionCatalogView();
        Catalog.UseProfile(() => Document.Profile);
        Page = Document.Profile.FirstPage;
    }

    public DeckPaths Paths { get; }
    public ProfileDocument Document { get; }
    public ActionCatalogView Catalog { get; }
    public string Page { get; private set; }
    public Control Selected { get; private set; } = Control.Key(0);

    /// <summary>True while the running deck answers on the control pipe.</summary>
    public bool Live => _live is not null;
    public string? Device => _live?.Device;
    public int Keys => _live?.Keys ?? 6;
    public int Buttons => _live?.Buttons ?? 3;
    public int Knobs => _live?.Knobs ?? 3;

    /// <summary>Raised after anything the window shows changed.</summary>
    public event Action? Changed;

    /// <summary>Raised after the profile was written.</summary>
    public event Action? Saved;

    public Slot? SelectedSlot => Document.Get(Page, Selected);

    public Slot? SlotOf(Control control) => Document.Get(Page, control);

    public DeckActionRegistration? RegistrationOf(Control control) =>
        SlotOf(control) is { } slot ? Catalog.Registry.Get(slot.Action) : null;

    /// <summary>The image for a key: the running deck's frame when it shows this page, else a local preview.</summary>
    public byte[] KeyImage(int index)
    {
        if (OnSaver)
            return SaverImage(index);
        if (_live is { Frames: { } frames, Screensaver: false } live && string.Equals(live.Page, Page, StringComparison.OrdinalIgnoreCase)
            && frames.TryGetValue(index, out var png) && png is not null && !Document.Dirty)
            return png;
        if (GroupCell(index) is { } member)
        {
            var slot = SlotOf(Control.Key(index));
            return GroupPainter.Preview(member.Group, member.Column, member.Row, Catalog.GroupData,
                GroupPainter.IndicatorOf(slot, member.Group, Catalog.Registry), KeyStyle.Merge(Document.Profile.Style, slot?.Style), AppFaceOf(member.Group));
        }
        return Catalog.Preview(SlotOf(Control.Key(index)), Document.Profile.Style, Document.Profile);
    }

    /// <summary>True while the inspector shows the deck-wide style instead of one control.</summary>
    public bool EditingDeckStyle { get; private set; }

    public void EditDeckStyle()
    {
        EditingDeckStyle = true;
        _tryKeys = false;
        EditingMenu = null;
        Changed?.Invoke();
    }

    /// <summary>Leaves the deck's settings and shows the selected control again.</summary>
    public void CloseDeckStyle()
    {
        if (!EditingDeckStyle)
            return;
        EditingDeckStyle = false;
        Changed?.Invoke();
    }

    private bool _tryKeys;

    /// <summary>
    /// While on, a click presses a control on the running deck instead of selecting it. It is
    /// switched on in the deck's settings and ends when those are left.
    /// </summary>
    public bool TryKeys
    {
        get => _tryKeys && EditingDeckStyle && Live;
        set
        {
            _tryKeys = value;
            if (value)
                LeaveSaver(); // nothing can be pressed there
            Changed?.Invoke();
        }
    }

    public void Select(Control control)
    {
        if (OnSaver && !HasScreen(control))
            return;
        EditingDeckStyle = false;
        EditingMenu = null;
        if (control != Selected)
            (_row, ChoosingExtra) = (ControlRow.Press, false);
        Selected = control;
        Changed?.Invoke();
    }

    public void SelectPage(string page)
    {
        if (!Document.Profile.Pages.ContainsKey(page))
            return;
        LeaveSaver();
        Page = page;
        if (OnPad)
            Selected = Selected.Type == ControlType.Knob && Selected.Index < PadShape!.Knobs ? Selected : Control.Key(0);
        else if (Live)
            _ = _client.SendAsync(new DeckRequest("page", Name: page));
        Changed?.Invoke();
    }

    public void SetAction(Control control, string? actionId)
    {
        var current = SlotOf(control);
        // The menu a press opens doesn't belong to the action, so it survives a new one.
        // The picture the key shows is its own choice too, so it survives a new action.
        if (actionId is null)
            Document.Set(Page, control, current is { Menu: not null } or { Display: not null } or { Chord: not null } or { TurnLeft: not null } or { TurnRight: not null } or { Double: not null } or { Long: not null }
                ? new Slot { Double = current.Double, Long = current.Long, PressAtOnce = current.PressAtOnce, Marks = current.Marks, Menu = current.Menu, Title = current.Title, Style = current.Style, Display = current.Display, Chord = current.Chord, TurnLeft = current.TurnLeft, TurnRight = current.TurnRight } : null);
        else if (current?.Action != actionId)
            Document.Set(Page, control, new Slot
            {
                Action = actionId, Title = current?.Title, Menu = current?.Menu, Display = current?.Display,
                Chord = current?.Chord, TurnLeft = current?.TurnLeft, TurnRight = current?.TurnRight,
                Double = current?.Double, Long = current?.Long, PressAtOnce = current?.PressAtOnce ?? false, Marks = current?.Marks,
            });
        Changed?.Invoke();
    }

    /// <summary>Counts changes that replace whole controls, so open forms know to reload.</summary>
    public int Revision { get; private set; }

    public void Undo() => Travel(Document.CanUndo, Document.Undo);

    public void Redo() => Travel(Document.CanRedo, Document.Redo);

    private void Travel(bool possible, Func<string?> step)
    {
        if (!possible)
            return;
        var index = Document.Pages.ToList().FindIndex(p => string.Equals(p, Page, StringComparison.OrdinalIgnoreCase));
        var brightness = Document.Profile.Brightness;
        var page = step();
        if (page == ProfileDocument.ScreensaverPage)
        {
            Revision++;
            SelectSaver();
            return;
        }
        var stays = OnSaver && page is null; // about no page, e.g. the brightness
        // Show the page the edit was on. If this page is gone or was renamed, stay at its position.
        if (page is null || !Document.Profile.Pages.ContainsKey(page))
            page = Document.Profile.Pages.ContainsKey(Page) ? Page : Document.Pages[Math.Clamp(index, 0, Document.Pages.Count - 1)];
        if (Live && Document.Profile.Brightness != brightness)
            _ = _client.SendAsync(new DeckRequest("brightness", Value: Document.Profile.Brightness));
        Revision++;
        if (EditingMenu is not null && !Document.Profile.Menus.ContainsKey(EditingMenu))
            EditingMenu = null; // undone, or it has its old name again
        if (stays)
            Page = page;
        if (page != Page || (OnSaver && !stays))
            SelectPage(page);
        else
            Changed?.Invoke();
    }

    /// <summary>The control last copied or cut. Kept while the editor is open, across pages.</summary>
    public Slot? Copied { get; private set; }

    public void Copy(Control control)
    {
        if (OnSaver)
        {
            _copiedTile = TileOf(control) is { } tile ? CloneOf(tile) : _copiedTile;
            return;
        }
        if (SlotOf(control) is { } slot)
            Copied = Clone(slot);
    }

    public void Cut(Control control)
    {
        if (!IsUsed(control))
            return;
        Copy(control);
        Clear(control);
    }

    public void Clear(Control control)
    {
        if (!IsUsed(control))
            return;
        if (OnSaver)
        {
            SetTile(control, null);
            return;
        }
        Document.Set(Page, control, null);
        Revision++;
        Changed?.Invoke();
    }

    public bool CanPaste(Control target) => OnSaver ? _copiedTile is not null && HasScreen(target) : Copied is { } slot && Fits(slot, target);

    public bool Paste(Control target)
    {
        if (!CanPaste(target))
            return false;
        if (OnSaver)
        {
            SetTile(target, CloneOf(_copiedTile!));
            return true;
        }
        var pasted = Clone(Copied!);
        (pasted.Chord, pasted.TurnLeft, pasted.TurnRight) = (SlotOf(target)?.Chord, SlotOf(target)?.TurnLeft, SlotOf(target)?.TurnRight); // a shortcut belongs to the pad's key, not to the action
        Document.Set(Page, target, pasted);
        Revision++;
        Changed?.Invoke();
        return true;
    }

    /// <summary>True if dragging <paramref name="from"/> onto <paramref name="to"/> works: both actions must fit their new place.</summary>
    public bool CanMove(Control from, Control to) =>
        OnSaver ? from != to && HasScreen(to) && TileOf(from) is not null
        : from != to && SlotOf(from) is { } slot && Fits(slot, to) && (SlotOf(to) is not { } other || Fits(other, from));

    /// <summary>Moves a control's action to another control; if that one is taken, the two swap.</summary>
    public bool Move(Control from, Control to)
    {
        if (!CanMove(from, to))
            return false;
        if (OnSaver)
        {
            var tiles = Tiles();
            (tiles[from.Index], tiles[to.Index]) = (tiles[to.Index], tiles[from.Index]);
            Selected = to;
            SaveTiles(tiles);
            return true;
        }
        var (moved, other) = (SlotOf(from), SlotOf(to));
        var step = $"move{Revision}"; // both halves are one undo step
        Document.Set(Page, from, other, step);
        Document.Set(Page, to, moved, step);
        Revision++;
        Select(to);
        return true;
    }

    /// <summary>Actions that need turning only fit knobs. Unknown actions may go anywhere.</summary>
    private bool Fits(Slot slot, Control target) =>
        slot.Action.Length == 0 || Catalog.Registry.Get(slot.Action) is not { } reg || Catalog.For(target).Contains(reg);

    private static Slot Clone(Slot slot) =>
        JsonSerializer.Deserialize<Slot>(JsonSerializer.Serialize(slot, ProfileJson.Options), ProfileJson.Options)!;

    public void SetTitle(Control control, string? title)
    {
        if (SlotOf(control) is not { } slot)
            return;
        var value = string.IsNullOrWhiteSpace(title) ? null : title;
        if (value == slot.Title)
            return; // controls echo their initial value; that is not an edit
        slot.Title = value;
        Document.Set(Page, control, slot, $"title {Page} {control}");
        Changed?.Invoke();
    }

    public void SetSettings(Control control, JsonElement? settings)
    {
        if (SlotOf(control) is not { } slot)
            return;
        if (Same(slot.Settings, settings))
            return;
        slot.Settings = settings;
        Document.Set(Page, control, slot, $"settings {Page} {control}");
        Changed?.Invoke();
    }

    /// <summary>Sets a key's own style from the inspector's form values; empty removes it.</summary>
    public void SetStyle(Control control, JsonElement? values)
    {
        if (SlotOf(control) is not { } slot)
            return;
        var style = ToStyle(values);
        if (Slot.StyleKey(slot.Style) == Slot.StyleKey(style))
            return;
        slot.Style = style;
        Document.Set(Page, control, slot, $"style {Page} {control}");
        Changed?.Invoke();
    }

    /// <summary>
    /// What the key shows: null = the default (the picture its action's app gave it, else the action
    /// itself), "" = the action itself even if it has a default, or another action's picture.
    /// </summary>
    public void SetDisplay(Control control, string? actionId)
    {
        var slot = SlotOf(control);
        if (slot is null && actionId is null)
            return;
        if (slot?.Display?.Action == actionId || (slot?.Display is null && actionId is null))
            return;
        slot = slot is null ? new Slot() : Clone(slot);
        slot.Display = actionId is null ? null : new SlotDisplay { Action = actionId };
        Document.Set(Page, control, slot.Action.Length == 0 && slot.Menu is null && slot.Display is null && !slot.Extras.Any() ? null : slot);
        Changed?.Invoke();
    }

    /// <summary>The settings of the picture's action (when it is the key's own choice).</summary>
    public void SetDisplaySettings(Control control, JsonElement? settings)
    {
        if (SlotOf(control) is not { Display: { } display } slot || Same(display.Settings, settings))
            return;
        display.Settings = settings;
        Document.Set(Page, control, slot, $"display settings {Page} {control}");
        Changed?.Invoke();
    }

    /// <summary>Sets the menu a control's press opens; null = the action's own press.</summary>
    public void SetMenu(Control control, string? menu)
    {
        var slot = SlotOf(control);
        if (slot?.Menu == menu)
            return;
        slot = slot is null ? new Slot() : Clone(slot);
        slot.Menu = menu;
        Document.Set(Page, control, slot.IsEmpty ? null : slot);
        Changed?.Invoke();
    }

    // ---- menus ----

    /// <summary>The menu the inspector shows instead of a control, or null.</summary>
    public string? EditingMenu { get; private set; }

    public IReadOnlyList<string> Menus => [.. Document.Profile.Menus.Keys];

    public DeckMenu? MenuOf(string? name) => Document.Profile.FindMenu(name);

    public void EditMenu(string name)
    {
        if (MenuOf(name) is null)
            return;
        EditingDeckStyle = false;
        EditingMenu = Menus.First(m => string.Equals(m, name, StringComparison.OrdinalIgnoreCase));
        Changed?.Invoke();
    }

    /// <summary>Makes an empty menu and shows it. With <paramref name="opener"/>, that control opens it.</summary>
    public string AddMenu(Control? opener = null, string stem = "Menu", DeckMenu? menu = null)
    {
        var name = Document.Profile.NewMenuName(stem);
        var step = $"menu{++Revision}"; // one undo step
        Document.SetMenu(name, menu ?? new DeckMenu(), step);
        if (opener is { } control)
        {
            var slot = SlotOf(control) is { } old ? Clone(old) : new Slot();
            slot.Menu = name;
            Document.Set(Page, control, slot, step);
        }
        EditMenu(name);
        return name;
    }

    /// <summary>Changes a menu. Edits with the same <paramref name="field"/> in quick succession are one undo step.</summary>
    public void ChangeMenu(string name, Func<DeckMenu, DeckMenu> edit, string? field = null)
    {
        if (MenuOf(name) is not { } menu)
            return;
        var changed = edit(menu);
        if (DeckMenu.KeyOf(changed) == DeckMenu.KeyOf(menu))
            return;
        Document.SetMenu(name, changed, field is null ? null : $"menu {name} {field}");
        Changed?.Invoke();
    }

    /// <summary>What a menu's own style is merged over: the look of the first control that opens it, or the deck's.</summary>
    public KeyStyle? StyleBehind(string menu)
    {
        var opener = Document.OpenersOf(menu) is [var first, ..] ? Document.Get(first.Page, first.Control) : null;
        return KeyStyle.Merge(Document.Profile.Style, opener?.Style);
    }

    public void RenameMenu(string from, string to)
    {
        Document.RenameMenu(from, to);
        EditMenu(to.Trim());
    }

    public void DeleteMenu(string name)
    {
        Document.DeleteMenu(name);
        EditingMenu = null;
        Revision++;
        Changed?.Invoke();
    }

    /// <summary>Sets the style every key starts from.</summary>
    public void SetDeckStyle(JsonElement? values)
    {
        var style = ToStyle(values);
        if (Slot.StyleKey(Document.Profile.Style) == Slot.StyleKey(style))
            return;
        Document.SetDeckStyle(style);
        Changed?.Invoke();
    }

    /// <summary>Sets the screensaver and sleep settings.</summary>
    public void SetScreen(JsonElement? values)
    {
        var screen = values is { ValueKind: JsonValueKind.Object } v ? v.Deserialize<ScreenSettings>(ProfileJson.Options) : null;
        if (screen is not null) // the form doesn't show these, so it may hold old ones
            (screen.Keys, screen.ScreensaverClock) = (Screen.Keys, Screen.ScreensaverClock);
        Document.SetScreen(screen is null || screen.IsDefault ? null : screen);
        Changed?.Invoke();
    }

    /// <summary>Sets the shortcuts of extra pads and knobs (an empty list removes the block).</summary>
    public void SetInputs(IReadOnlyList<InputBinding> inputs)
    {
        Document.Edit(p => p.Inputs = inputs.Count == 0 ? null : [.. inputs]);
        Changed?.Invoke();
    }

    /// <summary>Sets one of the profile's settings blocks (popup, remote, backup) from editor values.</summary>
    public void SetSection<T>(JsonElement? values, Action<Profile, T?> assign, Func<T, bool> isDefault) where T : class, new()
    {
        var section = values is { ValueKind: JsonValueKind.Object } v ? v.Deserialize<T>(ProfileJson.Options) : null;
        Document.Edit(p => assign(p, section is null || isDefault(section) ? null : section));
        Changed?.Invoke();
    }

    public static JsonElement SectionValues<T>(T? section) where T : class, new() =>
        JsonSerializer.SerializeToElement(section ?? new T(), ProfileJson.Options);

    /// <summary>Press counts from the running deck (it writes them about once a minute).</summary>
    public PressStats.Data? Stats => PressStats.Load(Paths.StatsPath);

    public PressStats.Entry? StatsFor(Control control, string action) =>
        Stats is { } data && data.Keys.TryGetValue(PressStats.Id(Page, control), out var e)
            && string.Equals(e.Action, action, StringComparison.OrdinalIgnoreCase) ? e : null;

    /// <summary>Replaces the profile with an exported one; the current file is kept as a .bak.</summary>
    public void Import(string archivePath)
    {
        var json = ProfileArchive.Import(archivePath, Paths.AssetsDirectory);
        if (File.Exists(Document.Path))
            File.Copy(Document.Path, $"{Document.Path}.{DateTime.Now:yyyyMMdd-HHmmss}.bak");
        File.WriteAllText(Document.Path, json);
        Document.Reload(undoable: true);
        LeaveSaver();
        Page = Document.Profile.FirstPage;
        EditingMenu = null;
        Revision++;
        Changed?.Invoke();
    }

    public JsonElement ScreenValues()
    {
        return JsonSerializer.SerializeToElement(Screen, ProfileJson.Options);
    }

    public static JsonElement? StyleValues(KeyStyle? style) =>
        style is null || style.IsEmpty ? null : JsonSerializer.SerializeToElement(style, ProfileJson.Options);

    internal static KeyStyle? ToStyle(JsonElement? values)
    {
        if (values is not { ValueKind: JsonValueKind.Object } v)
            return null;
        var style = v.Deserialize<KeyStyle>(ProfileJson.Options);
        return style is null || style.IsEmpty ? null : style;
    }

    private static bool Same(JsonElement? a, JsonElement? b)
    {
        static bool Empty(JsonElement? e) => e is null || e.Value.ValueKind == JsonValueKind.Null
            || (e.Value.ValueKind == JsonValueKind.Object && !e.Value.EnumerateObject().Any());
        if (Empty(a) || Empty(b))
            return Empty(a) && Empty(b);
        return System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse(a!.Value.GetRawText()), System.Text.Json.Nodes.JsonNode.Parse(b!.Value.GetRawText()));
    }

    public string AddPage()
    {
        var name = Document.AddPage();
        SelectPage(name);
        return name;
    }

    public void RenamePage(string to)
    {
        Document.RenamePage(Page, to);
        Page = Document.Pages.First(p => string.Equals(p, to.Trim(), StringComparison.OrdinalIgnoreCase));
        Changed?.Invoke();
    }

    public string HomePage => Document.Profile.FirstPage;

    public void SetHomePage()
    {
        Document.SetHomePage(Page);
        Changed?.Invoke();
    }

    /// <summary>Programs that bring this page up when they come to the front.</summary>
    public IReadOnlyList<string> PageApps => Document.Profile.Pages.GetValueOrDefault(Page)?.Apps ?? [];

    public void SetPageApps(IEnumerable<string> apps)
    {
        Document.SetPageApps(Page, apps);
        Changed?.Invoke();
    }

    public void SetPageLook(string page, string? icon, string? color)
    {
        Document.SetPageLook(page, icon, color);
        Changed?.Invoke();
    }

    /// <summary>Programs with a window right now, for the dropdown.</summary>
    public static IReadOnlyList<string> OpenPrograms()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in System.Diagnostics.Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id != Environment.ProcessId && process.MainWindowHandle != IntPtr.Zero && process.MainWindowTitle.Length > 0
                        && process.ProcessName is not ("ApplicationFrameHost" or "TextInputHost" or "Dockhand"))
                        names.Add(process.ProcessName);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    // Closed meanwhile, or not ours to look at.
                }
            }
        }
        return [.. names];
    }

    public void DeletePage()
    {
        Document.DeletePage(Page);
        Page = Document.Profile.FirstPage;
        Changed?.Invoke();
    }

    public void SetBrightness(int value)
    {
        Document.SetBrightness(value);
        if (Live)
            _ = _client.SendAsync(new DeckRequest("brightness", Value: value));
        Changed?.Invoke();
    }

    /// <summary>Writes pending edits; the running deck reloads the file by itself.</summary>
    public void SaveIfDirty()
    {
        if (!Document.Dirty)
            return;
        Document.Save();
        Saved?.Invoke();
    }

    /// <summary>Picks up edits made in a text editor while nothing is pending here.</summary>
    public void ReloadIfChangedOnDisk()
    {
        if (Document.Dirty || !Document.ChangedOnDisk)
            return;
        try
        {
            Document.Reload();
        }
        catch (JsonException)
        {
            return; // half-written or broken by hand; try again later
        }
        if (MenuOf(EditingMenu) is null)
            EditingMenu = null;
        if (!Document.Profile.Pages.ContainsKey(Page))
            Page = Document.Profile.FirstPage;
        Changed?.Invoke();
    }

    /// <summary>Asks the running deck for its state. Cheap when nothing changed.</summary>
    public async Task PollAsync()
    {
        if (_polling || _disposed)
            return;
        _polling = true;
        try
        {
            var wasLive = Live;
            var reply = await _client.SendAsync(new DeckRequest("snapshot", Since: _live?.Version ?? -1));
            if (_disposed)
                return; // the editor was closed meanwhile
            if (reply?.Snapshot is not { } snapshot)
            {
                _live = null;
                if (wasLive)
                    Changed?.Invoke();
                return;
            }
            var changed = snapshot.Frames is not null || !wasLive;
            _live = snapshot with { Frames = snapshot.Frames ?? _live?.Frames };
            if (_lastLivePage is not null && !string.Equals(_lastLivePage, snapshot.Page, StringComparison.OrdinalIgnoreCase)
                && Document.Profile.Pages.ContainsKey(snapshot.Page))
            {
                Page = snapshot.Page; // a page key was pressed on the deck: follow it
                changed = true;
            }
            _lastLivePage = snapshot.Page;
            if (changed)
                Changed?.Invoke();
        }
        finally
        {
            _polling = false;
        }
    }

    public Task PressAsync(Control control) =>
        _client.SendAsync(new DeckRequest("input", Control: Name(control.Type), Index: control.Index, Kind: "press"));

    public Task TurnAsync(Control knob, int delta) =>
        _client.SendAsync(new DeckRequest("input", Control: "knob", Index: knob.Index, Kind: "turn", Delta: delta));

    private static string Name(ControlType type) => type switch
    {
        ControlType.Key => "key",
        ControlType.Button => "button",
        _ => "knob",
    };

    /// <summary>The apps allowed to connect, asked from the running deck; null if it isn't running.</summary>
    public async Task<IReadOnlyList<Dockhand.Core.Connect.ConnectAppInfo>?> ConnectedAppsAsync() =>
        (await _client.SendAsync(new DeckRequest("connect.list")))?.Apps;

    /// <summary>Takes an app's permission away. False if the deck isn't running or doesn't know the app.</summary>
    public async Task<bool> RevokeAppAsync(string app) =>
        (await _client.SendAsync(new DeckRequest("connect.revoke", Name: app)))?.Ok == true;

    public void Dispose()
    {
        _disposed = true;
        _client.Dispose();
        Catalog.Dispose();
    }
}
