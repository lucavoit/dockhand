using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Dockhand.Core.Actions;
using KeyCanvas = Dockhand.Core.Rendering.KeyCanvas;
using IconLibrary = Dockhand.Core.Rendering.IconLibrary;
using Avalonia.Controls.Primitives;
using Avalonia.Platform.Storage;
using Dockhand.Device;
using DeckControl = Dockhand.Device.Control;
using Dockhand.Core.Configuration;
using Dockhand.Core.Remote;
using Dockhand.Core.Runtime;

namespace Dockhand.Editor;

/// <summary>Right-hand panel: the selected control's action, title and settings form.</summary>
internal sealed partial class Inspector : FormPanel
{
    private string? _shownFor;

    public Inspector(EditorSession session) : base(session)
    {
    }

    private string SelectionKey => $"{_session.EditingDeckStyle}|{_session.Page}|{_session.Selected}|{_session.SelectedSlot?.Action}|{_session.SelectedSlot?.Menu}|{_session.SelectedSlot?.Display?.Action}|{MenuKey}|{_session.Document.Pages.Count}|{_session.Live}|{_session.Revision}";

    public void RebuildIfSelectionChanged()
    {
        if (_shownFor != SelectionKey)
            Rebuild();
    }

    protected override void Reload() => Rebuild();

    public void Rebuild()
    {
        _building = true;
        try
        {
            _shownFor = SelectionKey;
            _panel.Children.Clear();
            if (_session.EditingDeckStyle)
            {
                BuildDeckStyle();
                return;
            }
            if (_session.EditingMenu is { } editing && _session.MenuOf(editing) is { } edited)
            {
                BuildMenu(editing, edited);
                return;
            }
            var control = _session.Selected;
            var whole = _session.SelectedSlot;
            var slot = whole is { Action.Length: 0 } ? null : whole; // it may have only a menu
            var reg = slot is null ? null : _session.Catalog.Registry.Get(slot.Action);

            AddHeading(Heading(control), $"{Kind(control)} \u00B7 {_session.Page}");
            var actionCard = Section(null);

            // Action picker
            var items = new List<ActionItem> { ActionItem.None };
            // Only what works here. On a knob, actions that use turning come first.
            var knob = control.Type == ControlType.Knob;
            items.AddRange(_session.Catalog.For(control)
                .OrderBy(r => knob && !r.CanTurn).ThenBy(r => r.Group).ThenBy(r => r.DisplayName)
                .Select(r => new ActionItem(r.Id, r.DisplayName, knob ? r.CanTurn ? "Turn and press" : "Press only" : r.Group)));
            // Keep showing what the profile has, even if it is unknown or wouldn't be offered here.
            if (slot is not null && items.All(i => i.Id != slot.Action))
                items.Add(new ActionItem(slot.Action, reg?.DisplayName ?? slot.Action, reg is null ? "Unknown" : reg.Placement == ActionPlacement.Knob ? "Needs a knob" : "Needs a screen"));
            var picker = new ComboBox
            {
                ItemsSource = items,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemTemplate = new FuncDataTemplate<ActionItem>((item, _) => ItemView(item)),
                SelectedItem = items.FirstOrDefault(i => i.Id == slot?.Action) ?? ActionItem.None,
            };
            picker.SelectionChanged += (_, _) =>
            {
                if (!_building && picker.SelectedItem is ActionItem item)
                    _session.SetAction(control, item.Id);
            };
            actionCard.Children.Add(Field("Action", picker, reg?.Description));
            if (slot is not null && _session.Stats is { } stats)
            {
                var entry = _session.StatsFor(control, slot.Action);
                actionCard.Children.Add(new TextBlock
                {
                    Text = entry is { Count: > 0 } e
                        ? $"Pressed {e.Count} time{(e.Count == 1 ? "" : "s")}, last {e.Last:d MMM HH:mm}"
                        : $"Not pressed since {stats.Since:d MMM}",
                    Foreground = MainWindow.Faint, FontSize = 12,
                });
            }

            if (slot is null && whole is null)
            {
                actionCard.Children.Add(new TextBlock
                {
                    Text = control.Type == ControlType.Knob
                        ? "Pick what this knob does when you turn or press it."
                        : "Pick an action to put on this control.",
                    Foreground = MainWindow.Faint, TextWrapping = TextWrapping.Wrap,
                });
                BuildPress(control, null, null);
                BuildDisplay(control, null, null);
                return;
            }

            // Title: actions with their own "label" setting use that instead, unless the profile already has a title.
            var fields = slot is null ? [] : _session.Catalog.Fields(slot.Action);
            var hasLabel = fields.Any(f => f.Key == "label");
            if (!hasLabel || whole!.Title is not null)
            {
                var title = new TextBox { Text = whole!.Title ?? "", PlaceholderText = slot is null ? whole.Menu : "Optional" };
                title.TextChanged += (_, _) => { if (!_building) _session.SetTitle(control, title.Text); };
                actionCard.Children.Add(Field("Title", title, slot is null ? "Empty: the menu's name." : hasLabel ? "Used when Label below is empty." : "Shown while the action is loading."));
            }

            // Settings
            if (slot is not null && fields.Count > 0)
            {
                var settingsCard = Section("Settings");
                var editor = new SettingsEditor(fields, slot.Settings);
                foreach (var field in fields)
                    settingsCard.Children.Add(FieldEditor(editor, field, v => _session.SetSettings(control, v)));
            }

            BuildPress(control, whole, reg);
            BuildDisplay(control, whole, reg);

            // Appearance: only keys have a screen.
            if (control.Type == ControlType.Key)
            {
                var appearance = Section("Appearance", "Overrides the deck style for this key. Leave empty to use the deck style.");
                var style = new SettingsEditor(_session.Catalog.StyleFields, EditorSession.StyleValues(whole!.Style));
                foreach (var field in _session.Catalog.StyleFields)
                    appearance.Children.Add(FieldEditor(style, field, v => _session.SetStyle(control, v)));
            }

            // Actions
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 2, 0, 0) };
            var press = Ui.Button("Press now", "primary", "Run this action on the running deck");
            press.IsEnabled = _session.Live;
            press.Click += async (_, _) => await _session.PressAsync(control);
            var clear = Ui.Button("Clear", "ghost", "Remove the action from this control");
            clear.Click += (_, _) => _session.Clear(control);
            buttons.Children.Add(press);
            buttons.Children.Add(clear);
            _panel.Children.Add(buttons);
        }
        finally
        {
            _building = false;
        }
    }

    private const string DefaultLook = "\u0001default";

    /// <summary>
    /// What a key shows, apart from what it does: by default the action's own picture (or the one
    /// its app gave it), but any action's picture can be put on any key.
    /// </summary>
    private void BuildDisplay(DeckControl control, Slot? whole, DeckActionRegistration? reg)
    {
        if (control.Type != ControlType.Key)
            return;
        var registry = _session.Catalog.Registry;
        var preset = reg is { AppId: { } app, External.Display: { Length: > 0 } id } ? registry.Get(Dockhand.Core.Connect.ConnectCatalog.ActionId(app, id)) : null;
        var card = Section("What the key shows",
            "The picture and the press are separate: a key can show one action and do another. Leave it on the default unless you want a different picture.");
        var items = new List<ActionItem> { new(DefaultLook, preset is null ? "Same as the action" : $"Default: {preset.DisplayName}", null) };
        if (preset is not null)
            items.Add(new ActionItem("", "Same as the action", "Ignore the default"));
        items.AddRange(_session.Catalog.For(control).OrderBy(r => r.Group).ThenBy(r => r.DisplayName)
            .Select(r => new ActionItem(r.Id, r.DisplayName, r.Group)));
        var shown = whole?.Display;
        if (shown is { Action.Length: > 0 } && items.All(i => i.Id != shown.Action))
            items.Add(new ActionItem(shown.Action, registry.Get(shown.Action)?.DisplayName ?? shown.Action, registry.Get(shown.Action) is null ? "Unknown" : null));
        var picker = new ComboBox
        {
            Name = "KeyShows",
            ItemsSource = items,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = new FuncDataTemplate<ActionItem>((item, _) => ItemView(item)),
            SelectedItem = items.First(i => i.Id == (shown is null ? DefaultLook : shown.Action)),
        };
        picker.SelectionChanged += (_, _) =>
        {
            if (!_building && picker.SelectedItem is ActionItem item)
                _session.SetDisplay(control, item.Id == DefaultLook ? null : item.Id);
        };
        card.Children.Add(Field("Shows", picker, shown is null
            ? preset is null ? "What the action draws." : $"{reg!.DisplayName} comes with the picture of {preset.DisplayName}. Pick another to override it."
            : null));
        if (shown is not { Action.Length: > 0 })
            return;
        var fields = _session.Catalog.Fields(shown.Action);
        if (fields.Count == 0)
            return;
        var settings = Section("Picture settings", "Options it has under the same name as the key's own settings are taken from there when you leave them empty.");
        var editor = new SettingsEditor(fields, shown.Settings);
        foreach (var field in fields)
            settings.Children.Add(FieldEditor(editor, field, v => _session.SetDisplaySettings(control, v)));
    }

    private void BuildDeckStyle()
    {
        AddHeading("Deck style", "All keys");
        var card = Section(null, "Font, text and background for every key. A key's own Appearance settings win.");
        var style = new SettingsEditor(_session.Catalog.StyleFields, EditorSession.StyleValues(_session.Document.Profile.Style));
        foreach (var field in _session.Catalog.StyleFields)
            card.Children.Add(FieldEditor(style, field, v => _session.SetDeckStyle(v)));
    }

    private static Avalonia.Controls.Control ItemView(ActionItem? item)
    {
        // Avalonia asks for the view of "nothing" while a list is rebuilt or its selection is cleared.
        if (item is null)
            return new TextBlock();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(new TextBlock { Text = item.Name });
        if (item.Group is { } g)
            row.Children.Add(new TextBlock { Text = g, Foreground = MainWindow.Faint, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private static string Kind(DeckControl c) => c.Type switch
    {
        ControlType.Key => "Display key",
        ControlType.Button => "Button under the keys",
        _ => "Turn and press",
    };

    private sealed record ActionItem(string? Id, string Name, string? Group)
    {
        public static readonly ActionItem None = new(null, "Nothing", null);

        public override string ToString() => Name;
    }
}
