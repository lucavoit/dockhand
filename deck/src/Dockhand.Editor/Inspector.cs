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

    private string SelectionKey => $"{_session.OnSaver}|{_session.OnSaver && _session.SaverShows}|{(_session.OnSaver ? _session.TileOf(_session.Selected)?.Show : null)}|{_session.EditingDeckStyle}|{_session.Page}|{_session.PadShape?.Rows}x{_session.PadShape?.Columns}|{_session.Selected}|{_session.SelectedSlot?.Chord}|{_session.SelectedSlot?.TurnLeft}|{_session.SelectedSlot?.TurnRight}|{_session.SelectedSlot?.Action}|{_session.SelectedSlot?.Menu}|{_session.SelectedSlot?.Display?.Action}|{MenuKey}|{_session.Document.Pages.Count}|{_session.ActivePart}|{_session.Live}|{_session.Revision}|{_session.GroupsKey}|{_session.SelectedSlot?.Indicator}";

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
            if (_session.OnSaver)
            {
                BuildSaver();
                return;
            }
            var control = _session.Selected;
            var whole = _session.SelectedSlot;
            var slot = whole is { Action.Length: 0 } ? null : whole; // it may have only a menu
            var reg = slot is null ? null : _session.Catalog.Registry.Get(slot.Action);

            AddControlHeading(control, whole is not null, slot is not null);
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

            if (_session.OnPad)
                BuildPadShortcuts(control);

            if (whole is null)
            {
                BuildGroup(control);
                return;
            }

            // What the action needs comes first, then how the key looks, then what few people change.
            var fields = slot is null ? [] : _session.Catalog.Fields(slot.Action);
            var pictureFirst = _session.ActivePart == KeyPart.Picture;
            if (pictureFirst)
                BuildPictureSettings(control, whole);

            var editor = new SettingsEditor(fields, slot?.Settings);
            void AddFields(StackPanel card, IEnumerable<SettingField> some)
            {
                foreach (var field in some)
                    card.Children.Add(FieldEditor(editor, field, v => _session.SetSettings(control, v)));
            }
            var main = fields.Where(f => !f.IsLook && !f.Advanced).ToList();
            if (main.Count > 0)
                AddFields(Section(slot!.Display is null ? null : "Press"), main);

            // Actions with their own "label" setting use that instead of a title, unless the profile already has one.
            var look = fields.Where(f => f.IsLook && !f.Advanced).ToList();
            var hasLabel = fields.Any(f => f.Key == "label");
            if (look.Count > 0 || !hasLabel || whole.Title is not null)
            {
                var card = Section(null);
                if (!hasLabel || whole.Title is not null)
                {
                    var title = new TextBox { Text = whole.Title ?? "", PlaceholderText = slot is null ? whole.Menu : "Optional", Name = "SlotTitle" };
                    title.TextChanged += (_, _) => { if (!_building) _session.SetTitle(control, title.Text); };
                    card.Children.Add(Field("Name", title, slot is null ? "Without one, the key shows the name of its menu."
                        : hasLabel ? "The key shows this when it has no label." : _session.HasScreen(control) ? "Shown until the key has something to show." : "Only shown here, under the control."));
                }
                AddFields(card, look);
            }
            if (!pictureFirst)
                BuildPictureSettings(control, whole);

            if (fields.Any(f => f.Advanced))
                AddFields(Folded("more", "More options"), fields.Where(f => f.Advanced));

            // Only keys have a screen.
            if (control.Type == ControlType.Key && !_session.OnPad)
            {
                var appearance = Folded("look", "Look of this key", "What you leave empty follows the look of all keys, which you set under Deck.");
                var style = new SettingsEditor(_session.Catalog.StyleFields, EditorSession.StyleValues(whole.Style));
                foreach (var field in _session.Catalog.StyleFields)
                    appearance.Children.Add(FieldEditor(style, field, v => _session.SetStyle(control, v)));
                BuildLive(control, whole);
            }

            BuildGroup(control);
        }
        finally
        {
            _building = false;
        }
    }

    /// <summary>The control's name, with what can be done to it as a whole.</summary>
    private void AddControlHeading(DeckControl control, bool used, bool acts)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(2, 0, -6, 0) };
        row.Children.Add(new TextBlock { Text = Heading(control), FontSize = 22, FontWeight = FontWeight.SemiBold, FontFamily = Ui.DisplayFont, VerticalAlignment = VerticalAlignment.Center });
        if (used)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            if (acts)
            {
                var press = Ui.Button("Press now", "ghost", _session.Live ? "Runs this action on the deck" : "Start Dockhand to try this");
                press.Name = "PressNow";
                press.IsEnabled = _session.Live;
                press.Click += async (_, _) => await _session.PressAsync(control);
                buttons.Children.Add(press);
            }
            var clear = Ui.Button("Clear", "ghost", "Empties it. Undo brings it back.");
            clear.Name = "ClearControl";
            clear.Click += (_, _) => _session.Clear(control);
            buttons.Children.Add(clear);
            Grid.SetColumn(buttons, 1);
            row.Children.Add(buttons);
        }
        _panel.Children.Add(row);
    }

    /// <summary>
    /// What the control shows and does. Usually that is one thing, so it is one card; the link in it
    /// takes the two apart. Then they are side by side, and the shelf changes the marked half.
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
            if (slot is null)
            {
                card.Children.Add(OneCard(Picture(null), null, "Nothing here yet", "Drag a tile here, or click one below."));
                return;
            }
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), Name = "Halves" };
            void Add(Avalonia.Controls.Control child, int column)
            {
                Grid.SetColumn(child, column);
                row.Children.Add(child);
            }
            var picture = Ui.Half("HalfPicture", "Shows", shownName, Picture(slot, live), part.HasFlag(KeyPart.Picture), "Click, then pick a tile: only the picture changes");
            var press = Ui.Half("HalfPress", "Does when pressed", menu is not null ? $"Opens {menu}" : action?.DisplayName ?? (own is null ? "Nothing" : NameOf(slot!.Action)), Picture(opens ?? own), part.HasFlag(KeyPart.Press),
                "Click, then pick a tile: only the press changes");
            picture.Click += (_, _) => _session.SelectHalf(KeyPart.Picture);
            press.Click += (_, _) => _session.SelectHalf(KeyPart.Press);
            var link = Ui.Button("", "ghost", linked ? "Set picture and press separately" : "Join them again: the picture then follows the press");
            link.Name = "Link";
            link.Content = IconView(linked ? "link" : "unlink", 18);
            link.Padding = new Thickness(8);
            link.Margin = new Thickness(4, 0);
            link.CornerRadius = new CornerRadius(20);
            link.Background = linked ? Ui.AmberSoft : Brushes.Transparent;
            link.VerticalAlignment = VerticalAlignment.Center;
            Avalonia.Automation.AutomationProperties.SetName(link, linked ? "Separate picture and press" : "Link picture and press");
            link.Click += (_, _) => _session.SetLinked(control, !linked);
            if (linked)
            {
                var name = own is not null ? NameOf(slot.Action) : $"Opens {menu}";
                card.Children.Add(OneCard(Picture(slot, live), link, name, own is null ? null
                    : action is null ? "The app that added this was removed. The key works again once you allow the app." : action.Description));
            }
            else
            {
                Add(picture, 0);
                Add(link, 1);
                Add(press, 2);
                card.Children.Add(row);
                card.Children.Add(Note(part == KeyPart.Picture ? "Tiles you click below change only the picture." : "Tiles you click below change only the press."));
            }
            if (!linked && part == KeyPart.Press && (menu is not null || own is not null))
                card.Children.Add(RemovePressButton("Do nothing when pressed", control));
        }
        else
        {
            var knob = control.Type == ControlType.Knob;
            card.Children.Add(slot is null
                ? OneCard(Picture(null), null, "Nothing here yet", "Drag a tile here, or click one below.")
                : OneCard(Picture(own ?? opens), null, own is not null ? NameOf(slot.Action) : $"Opens {menu}",
                    own is null ? null : action is null ? "The app that added this was removed. It works again once you allow the app."
                    : knob && action is { CanTurn: false } && menu is not null ? "This does nothing here: it can't be turned, and the press opens the menu." : action.Description));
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
        card.Children.Add(new TextBlock { Text = exists ? own is null ? "A press opens this menu." : $"A press opens the menu \u201C{menu}\u201D." : $"The menu \u201C{menu}\u201D was deleted.", Foreground = Ui.Dim, FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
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

    /// <summary>A picture, with the link beside it where there is one, and what it is.</summary>
    private static Grid OneCard(Border picture, Button? link, string name, string? about)
    {
        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(link is null ? 14 : 4, 0, 0, 0) };
        text.Children.Add(new TextBlock { Name = "ActionName", Text = name, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Ui.Text, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(about))
            text.Children.Add(Note(about));
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), Name = "OneCard" };
        row.Children.Add(picture);
        if (link is not null)
        {
            Grid.SetColumn(link, 1);
            row.Children.Add(link);
        }
        Grid.SetColumn(text, 2);
        row.Children.Add(text);
        return row;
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
        // Only what can change the picture; how a shortcut is pressed can't.
        var fields = _session.Catalog.Fields(shown.Action).Where(f => !f.Advanced && f.Format != SettingFormat.Shortcut).OrderBy(f => f.IsLook).ToList();
        if (fields.Count == 0)
            return;
        var settings = Section("Picture", "What you leave empty is taken from the press settings, where they have the same option.");
        var editor = new SettingsEditor(fields, shown.Settings);
        foreach (var field in fields)
            settings.Children.Add(FieldEditor(editor, field, v => _session.SetDisplaySettings(control, v)));
    }

    private void BuildDeckStyle()
    {
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(2, 0, -6, 0) };
        head.Children.Add(new TextBlock { Text = "Deck", FontSize = 22, FontWeight = FontWeight.SemiBold, FontFamily = Ui.DisplayFont, VerticalAlignment = VerticalAlignment.Center });
        var close = Ui.Button("Close", "ghost", "Back to the selected key");
        close.Name = "CloseDeck";
        close.Click += (_, _) => _session.CloseDeckStyle();
        Grid.SetColumn(close, 1);
        head.Children.Add(close);
        _panel.Children.Add(head);

        var light = Section(null);
        var percent = new TextBlock { Text = $"{_session.Document.Profile.Brightness} %", Foreground = Ui.Dim, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Right };
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = _session.Document.Profile.Brightness, Name = "Brightness", Margin = new Thickness(0, -6) };
        slider.ValueChanged += (_, e) =>
        {
            var value = (int)Math.Round(e.NewValue);
            percent.Text = $"{value} %";
            if (!_building && value != _session.Document.Profile.Brightness)
                _session.SetBrightness(value);
        };
        light.Children.Add(new Panel { Children = { new TextBlock { Text = "Brightness", FontWeight = FontWeight.Medium, FontSize = 13 }, percent } });
        light.Children.Add(slider);

        var trying = Section(null);
        var toggle = new ToggleSwitch { Name = "TryKeys", IsChecked = _session.TryKeys, IsEnabled = _session.Live, OnContent = "On: a click presses the key", OffContent = "Off: a click selects the key" };
        toggle.IsCheckedChanged += (_, _) =>
        {
            if (!_building)
                _session.TryKeys = toggle.IsChecked == true;
        };
        trying.Children.Add(Field("Try the keys", toggle, _session.Live ? null : "Start Dockhand to try them."));

        var card = Section("Look of all keys", "A single key can have its own look. You set that on the key.");
        var style = new SettingsEditor(_session.Catalog.StyleFields, EditorSession.StyleValues(_session.Document.Profile.Style));
        foreach (var field in _session.Catalog.StyleFields)
            card.Children.Add(FieldEditor(style, field, v => _session.SetDeckStyle(v)));
        BuildVisuals();
    }
}
