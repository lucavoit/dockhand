using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Connect;
using Dockhand.Device;

namespace Dockhand.Editor;

/// <summary>The two halves of a control: the picture it shows and what a press does.</summary>
[Flags]
public enum KeyPart
{
    Picture = 1,
    Press = 2,
    Both = Picture | Press,
}

/// <summary>What the shelf does to the profile: tiles put on a control, and into menus.</summary>
public sealed partial class EditorSession
{
    /// <summary>The picture a key had before its halves were linked, so that unlinking brings it back.</summary>
    private readonly Dictionary<(string Page, Control Control), (Slot Apart, string Action)> _apart = [];

    private KeyPart _half = KeyPart.Picture;

    /// <summary>
    /// True while a control's picture simply follows its action. Not for a key that shows an action
    /// but opens a menu: those are two choices.
    /// </summary>
    public bool IsLinked(Control control) =>
        !HasScreen(control) || SlotOf(control) is not { } slot || (slot.Display is null && (slot.Menu is null || slot.Action.Length == 0));

    /// <summary>What a click on a tile changes on the selected control.</summary>
    public KeyPart ActivePart => !HasScreen(Selected) ? KeyPart.Press : IsLinked(Selected) ? KeyPart.Both : _half;

    /// <summary>Picks which half the tiles change. Only matters while they are apart.</summary>
    public void SelectHalf(KeyPart half)
    {
        if (half == KeyPart.Both || half == _half)
            return;
        _half = half;
        Changed?.Invoke();
    }

    /// <summary>Why an action can't go on that part of a control, or null if it can.</summary>
    public string? WhyNot(string actionId, Control target, KeyPart part = KeyPart.Both) => Catalog.Registry.Get(actionId) switch
    {
        null => "Not available",
        { Placement: ActionPlacement.Knob } when target.Type != ControlType.Knob => "Needs a knob",
        { Placement: ActionPlacement.Screen } when !HasScreen(target) => "Needs a screen",
        _ when part == KeyPart.Picture && !HasScreen(target) => "Needs a screen",
        _ => null,
    };

    /// <summary>
    /// Puts an action on a control: its picture, its press, or both. The other half stays as it is,
    /// so a new press on a key keeps the picture the old action drew. One undo step.
    /// </summary>
    public bool Assign(Control control, string actionId, KeyPart part)
    {
        if (WhyNot(actionId, control, part) is not null)
            return false;
        Used(actionId);
        if (!HasScreen(control))
            part = KeyPart.Both;
        var slot = SlotOf(control) is { } old ? Clone(old) : new Slot();
        if (part == KeyPart.Picture)
        {
            if (slot.Display?.Action != actionId)
                slot.Display = new SlotDisplay { Action = actionId };
        }
        else
        {
            if (part == KeyPart.Both)
                slot.Display = null;
            else
                KeepPicture(slot);
            if (slot.Action != actionId)
                (slot.Action, slot.Settings) = (actionId, null);
            // A knob turns with its action and may still open a menu when pressed. Elsewhere the
            // action is the press, so it replaces the menu.
            if (control.Type != ControlType.Knob)
                slot.Menu = null;
        }
        return Put(control, slot);
    }

    /// <summary>Ties what a key shows to what it does, or takes the two apart. Neither changes the press.</summary>
    public void SetLinked(Control control, bool linked)
    {
        if (!HasScreen(control) || SlotOf(control) is not { } old || IsLinked(control) == linked)
            return;
        var slot = Clone(old);
        if (linked)
        {
            _apart[(Page, control)] = (Clone(old), old.Menu is null ? old.Action : "");
            if (slot is { Action.Length: 0, Menu: null, Display: { } only })
                (slot.Action, slot.Settings) = (only.Action, only.Settings); // it only had a picture: that becomes the action
            else if (slot.Menu is not null)
                (slot.Action, slot.Settings) = ("", null); // a press opens the menu, so the key shows the menu
            slot.Display = null;
        }
        else if (_apart.GetValueOrDefault((Page, control)) is { Apart: { } apart, Action: var action } && action == slot.Action && apart.Menu == slot.Menu)
        {
            slot.Display = apart.Display;
            if (slot.Menu is not null)
                (slot.Action, slot.Settings) = (apart.Action, apart.Settings);
        }
        else
        {
            slot.Display = Catalog.Registry.DisplayOf(slot) is { } preset ? new SlotDisplay { Action = preset.Action } : new SlotDisplay { Action = "" };
        }
        _half = KeyPart.Picture;
        Put(control, slot);
    }

    /// <summary>Before the press changes: writes down what the key shows now, if that came from the press.</summary>
    private void KeepPicture(Slot slot)
    {
        if (slot.Display is { Action.Length: > 0 } own)
        {
            own.Settings ??= slot.Settings;
            return;
        }
        var shown = slot.Display is null ? Catalog.Registry.DisplayOf(slot) : null;
        slot.Display = shown is not null ? new SlotDisplay { Action = shown.Action, Settings = shown.Settings }
            : slot.Action.Length > 0 ? new SlotDisplay { Action = slot.Action, Settings = slot.Settings }
            : null; // it was empty or showed its menu
    }

    /// <summary>Takes a control's press away and keeps its picture.</summary>
    public void RemovePress(Control control)
    {
        if (SlotOf(control) is not { } old)
            return;
        var slot = Clone(old);
        if (HasScreen(control) && !IsLinked(control))
            KeepPicture(slot);
        (slot.Action, slot.Settings, slot.Menu) = ("", null, null);
        Put(control, slot);
    }

    private bool Put(Control control, Slot slot)
    {
        var empty = slot is { Action.Length: 0, Menu: null, Display: null or { Action.Length: 0 } };
        Document.Set(Page, control, empty ? null : slot);
        Revision++;
        Changed?.Invoke();
        return true;
    }

    // ---- recently used ----

    private const int RecentCount = 4;
    private List<string>? _recent;

    private string RecentPath => System.IO.Path.Combine(Paths.DataDirectory, "recent-actions.json");

    /// <summary>The actions put on keys last, for the front of the shelf. Kept between runs, on this PC only.</summary>
    public IReadOnlyList<string> Recent => _recent ??= LoadRecent();

    private List<string> LoadRecent()
    {
        try
        {
            return File.Exists(RecentPath) ? System.Text.Json.JsonSerializer.Deserialize<List<string>>(File.ReadAllText(RecentPath)) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return []; // only a convenience
        }
    }

    /// <summary>Known ones keep their place, so that the tiles don't jump about under the pointer.</summary>
    private void Used(string actionId)
    {
        if (Recent.Contains(actionId))
            return;
        _recent = [actionId, .. Recent.Take(RecentCount - 1)];
        try
        {
            Directory.CreateDirectory(Paths.DataDirectory);
            File.WriteAllText(RecentPath, System.Text.Json.JsonSerializer.Serialize(_recent));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Next time then.
        }
    }

    // ---- menus ----

    /// <summary>Leaves the menu and shows the selected control again.</summary>
    public void CloseMenu()
    {
        if (EditingMenu is null)
            return;
        EditingMenu = null;
        Changed?.Invoke();
    }

    /// <summary>The menu whose entries come from the shelf right now, or null.</summary>
    public string? FillingMenu => MenuOf(EditingMenu)?.Show == DeckMenu.Own ? EditingMenu : null;

    /// <summary>Adds an entry for an action. Returns false for actions that need a key of their own.</summary>
    public bool InsertEntry(string menu, int index, string actionId)
    {
        if (MenuOf(menu) is not { Show: DeckMenu.Own } || Catalog.ForMenus.All(r => r.Id != actionId))
            return false;
        Used(actionId);
        ChangeMenu(menu, m =>
        {
            List<Slot> entries = [.. m.Entries ?? []];
            entries.Insert(Math.Clamp(index, 0, entries.Count), new Slot { Action = actionId });
            return m with { Entries = entries };
        });
        return true;
    }

    /// <summary>Lists of connected apps that no menu shows yet: the shelf offers them ready-made.</summary>
    public IReadOnlyList<(string Source, string Name, ConnectAppFile App)> UnusedAppLists =>
        [.. from app in Catalog.ConnectedApps
            from list in app.Lists.Keys
            let source = $"{app.Id}/{list}"
            where !Document.Profile.Menus.Values.Any(m => m.Show == "app" && string.Equals(m.Source, source, StringComparison.OrdinalIgnoreCase))
            select (source, $"{app.Name} {list}", app)];

    /// <summary>Makes a menu of an app's list; with <paramref name="opener"/>, that control opens it.</summary>
    public string? AddAppMenu(string source, Control? opener = null)
    {
        if (UnusedAppLists.FirstOrDefault(l => l.Source == source) is not { Name: { } name })
            return null;
        return AddMenu(opener, name, new DeckMenu { Show = "app", Source = source });
    }

    // ---- connected apps ----

    /// <summary>Which allowed apps are running, by id; null while Dockhand itself isn't.</summary>
    public IReadOnlyDictionary<string, bool>? AppsOnline { get; private set; }

    /// <summary>False only if Dockhand knows that the app isn't running.</summary>
    public bool IsAppOnline(string app) => AppsOnline?.GetValueOrDefault(app, true) ?? true;

    /// <summary>Asks the running deck which apps are connected. Nothing is sent while there are none.</summary>
    public async Task RefreshAppsAsync()
    {
        if (_disposed)
            return;
        var apps = Live && Catalog.ConnectedApps.Count > 0 ? await ConnectedAppsAsync() : null;
        if (_disposed)
            return; // the editor was closed meanwhile
        var now = apps?.ToDictionary(a => a.App, a => a.Online, StringComparer.OrdinalIgnoreCase);
        string Key(IReadOnlyDictionary<string, bool>? d) => d is null ? "-" : string.Join(',', d.OrderBy(a => a.Key).Select(a => $"{a.Key}={a.Value}"));
        if (Key(now) == Key(AppsOnline))
            return;
        AppsOnline = now;
        Changed?.Invoke();
    }
}
