using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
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

    private readonly Action<Avalonia.Controls.Control, DragItem> _draggable;

    public Inspector(EditorSession session, Action<Avalonia.Controls.Control, DragItem> draggable) : base(session)
    {
        _draggable = draggable;
    }

    private string SelectionKey => $"{_session.EditingDeckStyle}|{_session.Page}|{_session.Selected}|{_session.SelectedSlot?.Action}|{_session.SelectedSlot?.Menu}|{_session.SelectedSlot?.Display?.Action}|{MenuKey}|{_session.Document.Pages.Count}|{_session.ActivePart}|{_session.Live}|{_session.Revision}";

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

            BuildHalves(actionCard, control, whole, reg);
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

            if (whole is null)
                return;

            // Title: actions with their own "label" setting use that instead, unless the profile already has a title.
            var fields = slot is null ? [] : _session.Catalog.Fields(slot.Action);
            var hasLabel = fields.Any(f => f.Key == "label");
            if (!hasLabel || whole!.Title is not null)
            {
                var title = new TextBox { Text = whole!.Title ?? "", PlaceholderText = slot is null ? whole.Menu : "Optional" };
                title.TextChanged += (_, _) => { if (!_building) _session.SetTitle(control, title.Text); };
                actionCard.Children.Add(Field("Title", title, slot is null ? "Empty: the menu's name." : hasLabel ? "Used when Label below is empty." : "Shown while the action is loading."));
            }

            // The settings of the half that is being changed come first.
            var pictureFirst = _session.ActivePart == KeyPart.Picture;
            if (pictureFirst)
                BuildPictureSettings(control, whole);
            if (slot is not null && fields.Count > 0)
            {
                var settingsCard = Section(slot.Display is null ? "Settings" : "Press settings");
                var editor = new SettingsEditor(fields, slot.Settings);
                foreach (var field in fields)
                    settingsCard.Children.Add(FieldEditor(editor, field, v => _session.SetSettings(control, v)));
            }

            if (!pictureFirst)
                BuildPictureSettings(control, whole);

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

    /// <summary>
    /// What the control shows and what it does, side by side. The link between them says whether
    /// they change together; while they are apart, the marked half is the one the shelf changes.
    /// </summary>
    private void BuildHalves(StackPanel card, DeckControl control, Slot? slot, DeckActionRegistration? action)
    {
        var registry = _session.Catalog.Registry;
        var style = _session.Document.Profile.Style;
        string NameOf(string id) => registry.Get(id)?.DisplayName ?? (Dockhand.Core.Connect.ConnectCatalog.Split(id) is { App: var app } ? $"Removed ({app})" : id);
        // The deck's own picture where there is one: it has the live values.
        var live = slot is not null && control.Type == ControlType.Key ? _session.KeyImage(control.Index) : null;
        Border Picture(Slot? of, byte[]? png = null)
        {
            var frame = new Border { Width = 60, Height = 60, CornerRadius = new CornerRadius(11), ClipToBounds = true, Background = Ui.Bezel, HorizontalAlignment = HorizontalAlignment.Center };
            if (of is not null)
                frame.Child = new Image { Source = new Bitmap(new MemoryStream(png ?? _session.Catalog.Preview(of, style, _session.Document.Profile))) };
            return frame;
        }

        var menu = slot?.Menu;
        var opens = menu is not null ? new Slot { Menu = menu } : null;
        var own = slot is { Action.Length: > 0 } ? new Slot { Action = slot.Action, Settings = slot.Settings, Title = slot.Title, Display = new SlotDisplay { Action = "" } } : null;
        if (control.Type == ControlType.Key)
        {
            var linked = _session.IsLinked(control);
            var part = _session.ActivePart;
            var shown = slot is null ? null : registry.DisplayOf(slot);
            var shownName = shown is not null ? NameOf(shown.Action) : slot is { Action.Length: > 0 } ? NameOf(slot.Action) : menu ?? "Nothing";
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), Name = "Halves" };
            void Add(Avalonia.Controls.Control child, int column)
            {
                Grid.SetColumn(child, column);
                row.Children.Add(child);
            }
            var picture = Ui.Half("HalfPicture", "Shows", shownName, Picture(slot, live), part.HasFlag(KeyPart.Picture), linked ? "Follows the action while the two are linked" : "Click, then pick a tile: only the picture changes");
            var press = Ui.Half("HalfPress", "Does when pressed", menu is not null ? $"Opens {menu}" : action?.DisplayName ?? (own is null ? "Nothing" : NameOf(slot!.Action)), Picture(opens ?? own, linked && shown is null ? live : null), part.HasFlag(KeyPart.Press),
                linked ? "Pick a tile to change both" : "Click, then pick a tile: only the press changes");
            picture.Click += (_, _) => _session.SelectHalf(linked ? KeyPart.Both : KeyPart.Picture);
            press.Click += (_, _) => _session.SelectHalf(linked ? KeyPart.Both : KeyPart.Press);
            var link = Ui.Button("", "ghost", linked ? "Linked: picture and press change together. Click to set them separately." : "Separate: click to let the picture follow the press again.");
            link.Name = "Link";
            link.Content = IconView(linked ? "link" : "unlink", 18);
            link.Padding = new Thickness(8);
            link.Margin = new Thickness(4, 0);
            link.CornerRadius = new CornerRadius(20);
            link.Background = linked ? Ui.AmberSoft : Brushes.Transparent;
            link.VerticalAlignment = VerticalAlignment.Center;
            link.IsEnabled = slot is not null;
            link.Opacity = slot is null ? 0.4 : 1;
            Avalonia.Automation.AutomationProperties.SetName(link, linked ? "Separate picture and press" : "Link picture and press");
            link.Click += (_, _) => _session.SetLinked(control, !linked);
            Add(picture, 0);
            Add(link, 1);
            Add(press, 2);
            card.Children.Add(row);
            card.Children.Add(Note(slot is null ? "Drag a tile here from the shelf below, or click one."
                : linked ? "Tiles you click below change both. Click the link to set them separately."
                : part == KeyPart.Picture ? "Tiles you click below change only the picture." : "Tiles you click below change only the press."));
            if (!linked && part == KeyPart.Press && (menu is not null || own is not null))
                card.Children.Add(RemovePressButton("Do nothing when pressed", control));
        }
        else
        {
            var knob = control.Type == ControlType.Knob;
            card.Children.Add(Ui.Half("HalfPress", knob ? action is { CanTurn: false } ? "Does when pressed" : menu is not null ? "Does when turned" : "Does when turned and pressed" : "Does when pressed",
                own is not null ? NameOf(slot!.Action) : menu is not null && !knob ? $"Opens {menu}" : "Nothing", Picture(own ?? (knob ? null : opens)), true, "Pick a tile to change it"));
            if (slot is null)
                card.Children.Add(Note("Drag a tile here from the shelf below, or click one."));
        }
        if (control.Type == ControlType.Knob && action?.Menu is { } kind)
        {
            var from = _session.Document.Profile.Menus.FirstOrDefault(m => string.Equals(m.Value.Show, kind, StringComparison.OrdinalIgnoreCase)).Key;
            card.Children.Add(Note((menu is null ? "Turning or pressing the knob opens a popup on the screen." : "Turning the knob opens a popup on the screen.")
                + (from is null ? " To choose what it lists, add a menu of this kind in the shelf below." : $" It lists what the menu \u201C{from}\u201D says.")));
        }
        if (menu is null)
            return;
        var exists = _session.MenuOf(menu) is not null;
        var opened = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(-12, -8, 0, 0) };
        card.Children.Add(new TextBlock { Text = exists ? $"A press opens the menu \u201C{menu}\u201D." : $"The menu \u201C{menu}\u201D was deleted.", Foreground = Ui.Dim, FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
        if (exists)
        {
            var edit = Ui.Button("Edit menu", "ghost");
            edit.Name = "EditMenu";
            edit.Click += (_, _) => _session.EditMenu(menu);
            opened.Children.Add(edit);
        }
        var stop = Ui.Button("Don't open it", "ghost", own is null ? "Leaves this control empty" : "The press does what the action does again");
        stop.Name = "StopMenu";
        stop.Click += (_, _) => _session.SetMenu(control, null);
        opened.Children.Add(stop);
        card.Children.Add(opened);
    }

    private Button RemovePressButton(string text, DeckControl control)
    {
        var button = Ui.Button(text, "ghost", "Keeps the picture");
        button.Name = "RemovePress";
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Click += (_, _) => _session.RemovePress(control);
        return button;
    }

    private static TextBlock Note(string text) => new() { Text = text, Foreground = Ui.Faint, FontSize = 12, TextWrapping = TextWrapping.Wrap };

    /// <summary>The settings of a picture that isn't the action's own.</summary>
    private void BuildPictureSettings(DeckControl control, Slot? slot)
    {
        if (control.Type != ControlType.Key || slot?.Display is not { Action.Length: > 0 } shown)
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

    private static string Kind(DeckControl c) => c.Type switch
    {
        ControlType.Key => "Display key",
        ControlType.Button => "Button under the keys",
        _ => "Turn and press",
    };
}
