using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using IconPainter = Dockhand.Core.Rendering.KeyRenderer;
using KeyCanvas = Dockhand.Core.Rendering.KeyCanvas;
using PressMarks = Dockhand.Core.Rendering.PressMarks;
using Dockhand.Device;
using DeckControl = Dockhand.Device.Control;

namespace Dockhand.Editor;

/// <summary>
/// A control as a list: its display (keys only), and what a press, a double press and a long press do. One row is
/// open at a time; the others say in a line what they are set to.
/// </summary>
internal sealed partial class Inspector
{
    private readonly List<(ControlRow Row, Border Card)> _rows = [];
    private readonly List<Action> _heads = [];

    /// <summary>Common choices for a double or long press, in the row itself; the shelf has all of them.</summary>
    private static readonly string[] CommonExtras = ["system.hotkey", "system.launch", "system.url", "media.key", "audio.mute", "deck.page", "system.screenshot", "system.text"];

    internal static string NameOf(DeckControl control) => Heading(control);

    private static string Noun(DeckControl control) => control.Type.ToString().ToLowerInvariant();

    private static string Seconds(int ms) => (ms / 1000.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " s";

    private string ActionName(string id) => _session.Catalog.Registry.Get(id)?.DisplayName
        ?? (Dockhand.Core.Connect.ConnectCatalog.Split(id) is { App: var app } ? $"Removed ({app})" : id);

    /// <summary>The row a dragged tile is over, with its area.</summary>
    public (ControlRow Row, Rect Area)? RowAt(Point at, Visual root)
    {
        foreach (var (row, card) in _rows)
        {
            if (card.TranslatePoint(default, root) is { } from && card.TranslatePoint(new Point(card.Bounds.Width, card.Bounds.Height), root) is { } to
                && new Rect(from, to) is var area && area.Contains(at))
                return (row, area);
        }
        return null;
    }

    private void BuildRows(DeckControl control, Slot? whole)
    {
        var slot = whole is { Action.Length: 0 } ? null : whole;
        var open = _session.Row;
        if (_session.HasScreen(control) && whole is not null)
        {
            var linked = _session.IsLinked(control);
            var shown = _session.Catalog.Registry.DisplayOf(whole);
            AddRow(ControlRow.Picture, "Display", open, () => (_session.KeyImage(control.Index), linked ? "From the press action"
                : shown is not null ? ActionName(shown.Action) : slot is not null ? ActionName(slot.Action) : whole.Menu ?? "Nothing", null),
                () => BuildPictureRow(control, whole, linked));
        }
        AddRow(ControlRow.Press, "Press", open, () => PressHead(control), () => BuildPressRow(control, whole, slot));
        if (whole is null)
            return;
        foreach (var row in new[] { ControlRow.Double, ControlRow.Long })
        {
            var label = row == ControlRow.Double ? "Double press" : "Long press";
            var extra = _session.ExtraOf(control, row);
            var own = extra is null ? _session.OwnExtraOf(control) : null;
            if (extra is null && row == ControlRow.Long && _session.OnPad)
                continue; // a pad's shortcut doesn't say when you let go
            if (extra is null && own is null && open != row)
            {
                AddMissingRow(control, row, label);
                continue;
            }
            AddRow(row, label, open, () => ExtraHead(control, row, own), () => BuildExtraRow(control, row, _session.ExtraOf(control, row), own));
        }
    }

    private void AddRow(ControlRow row, string label, ControlRow open, Func<(byte[]? Picture, string Name, string? Detail)> head, Action body)
    {
        var isOpen = row == open;
        var image = new Image();
        var plus = IconView("plus", 20)!;
        var picture = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(10), ClipToBounds = true, Background = Ui.Bezel, Child = new Panel { Children = { plus, image } } };
        plus.HorizontalAlignment = HorizontalAlignment.Center;
        plus.VerticalAlignment = VerticalAlignment.Center;
        var name = new TextBlock { FontSize = 14.5, FontWeight = FontWeight.SemiBold, Foreground = Ui.Text, TextTrimming = TextTrimming.CharacterEllipsis, Name = $"RowName_{row}" };
        var detail = new TextBlock { FontSize = 12, Foreground = Ui.Faint, TextTrimming = TextTrimming.CharacterEllipsis, Name = $"RowDetail_{row}" };
        var header = Ui.Button("", "ghost");
        void Refresh()
        {
            var (png, text, more) = head();
            image.Source = png is null ? null : new Bitmap(new MemoryStream(png));
            plus.IsVisible = png is null;
            name.Text = text;
            detail.Text = more;
            detail.IsVisible = !string.IsNullOrEmpty(more);
            Avalonia.Automation.AutomationProperties.SetName(header, $"{label}: {text}");
        }
        Refresh();
        _heads.Add(Refresh);

        var texts = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0), Children = { new TextBlock { Text = label, FontSize = 12, Foreground = Ui.Dim }, name, detail } };
        var arrow = new ContentControl { Content = IconView(isOpen ? "chevron-up" : "chevron-down", 16), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(texts, 1);
        Grid.SetColumn(arrow, 2);
        line.Children.Add(picture);
        line.Children.Add(texts);
        line.Children.Add(arrow);
        header.Name = $"Row_{row}";
        header.Content = line;
        header.HorizontalAlignment = HorizontalAlignment.Stretch;
        header.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        header.Padding = new Thickness(10, 9, 14, 9);
        header.CornerRadius = new CornerRadius(13);
        header.Click += (_, _) => _session.OpenRow(row);

        var stack = new StackPanel { Children = { header } };
        if (isOpen)
        {
            var inside = new StackPanel { Spacing = 14, Margin = new Thickness(16, 6, 16, 16), Name = "OpenRow" };
            _into = inside;
            try
            {
                body();
            }
            finally
            {
                _into = null;
            }
            stack.Children.Add(inside);
        }
        AddRowCard(row, stack, isOpen);
    }

    private void AddRowCard(ControlRow row, Avalonia.Controls.Control content, bool open)
    {
        var card = Ui.CardOf(content);
        card.Padding = new Thickness(0);
        card.Margin = new Thickness(0, 0, 0, -6); // closer than the cards of other forms: they are one list
        card.BorderThickness = new Thickness(1.5);
        card.BorderBrush = open ? Ui.Amber : Ui.LineSoft;
        _rows.Add((row, card));
        _panel.Children.Add(card);
    }

    /// <summary>The place in the list where a double or long press can be added.</summary>
    private void AddMissingRow(DeckControl control, ControlRow row, string label)
    {
        var texts = new StackPanel
        {
            Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0),
            Children =
            {
                new TextBlock { Text = $"Add {label.ToLowerInvariant()}", FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = Ui.Amber },
                new TextBlock { Text = row == ControlRow.Double ? "Press twice quickly" : "Press and hold", FontSize = 12, Foreground = Ui.Faint },
            },
        };
        var plus = new ContentControl { Content = IconView("plus", 18), Width = 46, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var marks = Marks(row == ControlRow.Double, row == ControlRow.Long);
        Grid.SetColumn(texts, 1);
        Grid.SetColumn(marks, 2);
        line.Children.Add(plus);
        line.Children.Add(texts);
        line.Children.Add(marks);
        var add = Ui.Button("", "ghost");
        add.Name = $"Add_{row}";
        add.Content = line;
        add.HorizontalAlignment = HorizontalAlignment.Stretch;
        add.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        add.Padding = new Thickness(10, 9, 14, 9);
        add.CornerRadius = new CornerRadius(13);
        Avalonia.Automation.AutomationProperties.SetName(add, $"Add {label.ToLowerInvariant()}");
        add.Click += (_, _) => _session.OpenRow(row);
        AddRowCard(row, new Panel
        {
            Children =
            {
                new Avalonia.Controls.Shapes.Rectangle { Stroke = Ui.Line, StrokeThickness = 1.5, StrokeDashArray = [4, 3], RadiusX = 13, RadiusY = 13, IsHitTestVisible = false },
                add,
            },
        }, open: false);
        var card = _rows[^1].Card;
        (card.Background, card.BorderBrush) = (Brushes.Transparent, Brushes.Transparent);
    }

    /// <summary>Two dots for a double press, a dash for a long one: the same marks as on the deck.</summary>
    internal static StackPanel Marks(bool twice, bool hold)
    {
        var marks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        for (var i = 0; twice && i < 2; i++)
            marks.Children.Add(new Border { Width = 5, Height = 5, CornerRadius = new CornerRadius(2.5), Background = Ui.Amber });
        if (hold)
            marks.Children.Add(new Border { Width = 11, Height = 5, CornerRadius = new CornerRadius(2.5), Background = Ui.Amber, Margin = new Thickness(twice ? 2 : 0, 0, 0, 0) });
        return marks;
    }

    // ---- what a closed row says ----

    private (byte[]? Picture, string Name, string? Detail) PressHead(DeckControl control)
    {
        var slot = _session.SlotOf(control);
        if (slot is { Menu: { } menu } && (slot.Action.Length == 0 || control.Type != ControlType.Knob))
            return (Icon(new ExtraPress { Menu = menu }), $"Opens {menu}", null);
        if (slot is not { Action.Length: > 0 })
            return (null, slot is null ? "Choose an action" : "Nothing", null);
        var name = ActionName(slot.Action);
        var detail = Detail(slot.Action, slot.Settings) ?? (string.IsNullOrEmpty(slot.Title) ? null : slot.Title);
        return (_session.Catalog.Preview(new Slot { Action = slot.Action, Settings = slot.Settings, Title = slot.Title, Display = new SlotDisplay { Action = "" } }, _session.DeckStyle, _session.Document.Profile, control.Type == ControlType.Key ? control.Index : 0),
            name, slot.Menu is { } opens ? $"A press opens {opens}" : detail == name ? null : detail);
    }

    private (byte[]? Picture, string Name, string? Detail) ExtraHead(DeckControl control, ControlRow row, string? own)
    {
        if (_session.ExtraOf(control, row) is not { } press)
            return own is null ? (null, "Choose an action", null)
                : (IconPainter.RenderPreviewPng(c => { c.Surface(); c.Icon("rotate-ccw", KeyCanvas.Center, KeyCanvas.Center, 72, Dockhand.Core.Actions.Theme.Accent); }), own, $"Comes with {ActionName(_session.SlotOf(control)!.Action)}");
        var (face, kind) = _session.Catalog.FaceOf(press, _session.Document.Profile);
        var detail = press.Menu is null ? Detail(press.Action, press.Settings) : kind;
        if (string.IsNullOrEmpty(press.Label))
            return (Icon(press), press.Menu is { } menu ? $"Opens {menu}" : kind, press.Menu is not null || detail == kind ? null : detail);
        return (Icon(press), face.Label, press.Menu is null ? kind : $"Opens {press.Menu}");
    }

    private byte[] Icon(ExtraPress press)
    {
        var (face, _) = _session.Catalog.FaceOf(press, _session.Document.Profile);
        return IconPainter.RenderPreviewPng(c =>
        {
            c.Surface();
            if (face.Icon is { } icon)
                icon(c, KeyCanvas.Center, KeyCanvas.Center, 76);
            else
                c.Circle(KeyCanvas.Center, KeyCanvas.Center, 18, face.Color);
        });
    }

    /// <summary>The setting that tells two uses of an action apart, e.g. the shortcut or the page.</summary>
    private static string? Detail(string action, System.Text.Json.JsonElement? settings)
    {
        if (settings is not { ValueKind: System.Text.Json.JsonValueKind.Object } s || action == "system.password")
            return null;
        if (s.TryGetProperty("keys", out var keys) && keys.ValueKind == System.Text.Json.JsonValueKind.Array)
            return string.Join(", ", keys.EnumerateArray().Select(k => k.ToString()));
        return new[] { "label", "page", "path", "key" }
            .Select(k => s.TryGetProperty(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null)
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
    }

    // ---- what an open row holds ----

    private void BuildPictureRow(DeckControl control, Slot whole, bool linked)
    {
        var card = Section(null);
        var same = new ToggleSwitch { Name = "Link", IsChecked = linked, OnContent = "On", OffContent = "Off" };
        same.IsCheckedChanged += (_, _) =>
        {
            if (!_building)
                _session.SetLinked(control, same.IsChecked == true);
        };
        card.Children.Add(Field("Same as the press action", same, linked
            ? "Switch it off, or click a tile below, to show something else. The press stays the same."
            : "Tiles you click below change only the display."));
        BuildPictureSettings(control, whole);
        if (whole.Extras.Any())
        {
            var marks = new ToggleSwitch { Name = "ShowMarks", IsChecked = PressMarks.Shows(whole, _session.Presses, _session.GroupCell(control.Index) is not null), OnContent = "On", OffContent = "Off" };
            marks.IsCheckedChanged += (_, _) =>
            {
                if (!_building)
                    _session.SetMarks(control, marks.IsChecked == true);
            };
            Section(null).Children.Add(Field("Show press marks", marks, "Two dots for a double press, a dash for a long press."));
        }
        var appearance = Folded("look", "Look of this key", "What you leave empty follows the theme.");
        var style = new SettingsEditor(_session.Catalog.StyleFields, EditorSession.StyleValues(whole.Style));
        foreach (var field in _session.Catalog.StyleFields)
            appearance.Children.Add(FieldEditor(style, field, v => _session.SetStyle(control, v)));
        if (whole.Style is { IsEmpty: false })
        {
            var back = Ui.Link("Back to the theme", "ResetLook");
            back.Click += (_, _) => _session.ResetLooks(control);
            appearance.Children.Add(back);
        }
        BuildLive(control, whole);
    }

    private void BuildPressRow(DeckControl control, Slot? whole, Slot? slot)
    {
        var action = slot is null ? null : _session.Catalog.Registry.Get(slot.Action);
        var card = Section(null);
        if (whole is null)
        {
            card.Children.Add(Note("Drag a tile here, or click one below."));
            return;
        }
        if (slot is not null)
        {
            var about = action is null ? "The app that added this was removed. It works again once you allow the app."
                : control.Type == ControlType.Knob && whole.Menu is not null && !action.CanTurn ? "This does nothing here: it can't be turned, and the press opens the menu."
                : action.Description;
            if (!string.IsNullOrEmpty(about))
                card.Children.Add(Note(about));
        }
        else if (whole.Menu is null)
            card.Children.Add(Note("Drag a tile here, or click one below, for what a press does."));
        BuildMenuPart(card, control, whole.Menu, slot is not null, action);

        if (whole.Extras.Any())
        {
            var atOnce = new ToggleSwitch { Name = "PressAtOnce", IsChecked = whole.PressAtOnce, OnContent = "On", OffContent = "Off" };
            atOnce.IsCheckedChanged += (_, _) =>
            {
                if (!_building)
                    _session.SetPressAtOnce(control, atOnce.IsChecked == true);
            };
            var twice = whole.Double is not null || _session.OwnExtraOf(control) is not null;
            card.Children.Add(Field("Run without waiting", atOnce, whole.PressAtOnce ? "Runs at once. A double or long press runs it too."
                : twice ? $"Runs after {Seconds(_session.Presses.DoubleWindow)}, in case a second press follows." : "Runs when you let go, in case you hold."));
        }

        // What the action needs comes first, then its look, then what few people change.
        var fields = slot is null ? [] : _session.Catalog.Fields(slot.Action);
        var editor = new SettingsEditor(fields, slot?.Settings);
        void AddFields(StackPanel to, IEnumerable<SettingField> some)
        {
            foreach (var field in some)
                to.Children.Add(FieldEditor(editor, field, v => _session.SetSettings(control, v)));
        }
        var main = fields.Where(f => !f.IsLook && !f.Advanced).ToList();
        if (main.Count > 0)
            AddFields(Section(null), main);

        // Actions with their own "label" setting use that instead of a title, unless the profile already has one.
        // Without a screen only the name counts: it stands under the control in the editor.
        var look = fields.Where(f => f.IsLook && !f.Advanced && (f.Key == "label" || _session.HasScreen(control)))
            .Select(f => _session.HasScreen(control) ? f : f with { Description = "Only shown here, under the control." }).ToList();
        var hasLabel = fields.Any(f => f.Key == "label");
        if (look.Count > 0 || !hasLabel || whole.Title is not null)
        {
            var naming = Section(null);
            if (!hasLabel || whole.Title is not null)
            {
                var title = new TextBox { Text = whole.Title ?? "", PlaceholderText = slot is null ? whole.Menu : "Optional", Name = "SlotTitle" };
                title.TextChanged += (_, _) => { if (!_building) _session.SetTitle(control, title.Text); };
                naming.Children.Add(Field("Name", title, slot is null ? "Without one, the key shows the name of its menu."
                    : hasLabel ? "The key shows this when it has no label." : _session.HasScreen(control) ? "Shown until the key has something to show." : "Only shown here, under the control."));
            }
            AddFields(naming, look);
        }
        if (fields.Any(f => f.Advanced))
            AddFields(Folded("more", "More options"), fields.Where(f => f.Advanced));

        if (slot is not null && _session.Stats is { } stats)
        {
            var entry = _session.StatsFor(control, slot.Action);
            Section(null).Children.Add(Note(entry is { Count: > 0 } e
                ? $"Pressed {e.Count} time{(e.Count == 1 ? "" : "s")}, last {e.Last:d MMM HH:mm}"
                : $"Not pressed since {stats.Since:d MMM}"));
        }
        if ((slot is not null || whole.Menu is not null) && _session.HasScreen(control) && !_session.IsLinked(control))
        {
            var button = Ui.Button("Do nothing when pressed", "ghost", "Keeps the display");
            button.Name = "RemovePress";
            button.HorizontalAlignment = HorizontalAlignment.Left;
            button.Margin = new Thickness(-10, 0, 0, 0);
            button.Click += (_, _) => _session.RemovePress(control);
            Section(null).Children.Add(button);
        }
    }

    private void BuildMenuPart(StackPanel card, DeckControl control, string? menu, bool acts, DeckActionRegistration? action)
    {
        if (control.Type == ControlType.Knob && action?.Menu is { } kind)
        {
            var from = _session.Document.Profile.Menus.FirstOrDefault(m => string.Equals(m.Value.Show, kind, StringComparison.OrdinalIgnoreCase)).Key;
            card.Children.Add(Note((menu is null ? "Turning or pressing the knob opens a popup on the screen." : "Turning the knob opens a popup on the screen.")
                + (from is null ? " To choose what it lists, add a menu of this kind in the shelf below." : $" It lists what the menu \u201C{from}\u201D says.")));
        }
        if (menu is null)
            return;
        var exists = _session.MenuOf(menu) is not null;
        card.Children.Add(Note(!exists ? $"The menu \u201C{menu}\u201D was deleted." : acts ? $"A press opens the menu \u201C{menu}\u201D." : "A press opens this menu."));
        var opened = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(-10, -6, 0, 0) };
        if (exists)
        {
            var edit = Ui.Button("Edit menu", "ghost");
            edit.Name = "EditMenu";
            edit.Click += (_, _) => _session.EditMenu(menu);
            opened.Children.Add(edit);
        }
        var stop = Ui.Button("Don't open it", "ghost", acts ? "The press does what the action does again" : "Leaves the press empty");
        stop.Name = "StopMenu";
        stop.Click += (_, _) => _session.SetMenu(control, null);
        opened.Children.Add(stop);
        card.Children.Add(opened);
    }

    private void BuildExtraRow(DeckControl control, ControlRow row, ExtraPress? press, string? own)
    {
        Section(null).Children.Add(Explain(control, row));
        var name = row == ControlRow.Double ? "double press" : "long press";
        if (press is null || _session.ChoosingExtra)
        {
            if (press is null && own is not null)
                Section(null).Children.Add(Note($"{ActionName(_session.SlotOf(control)!.Action)} does this by itself. Pick an action to use that instead."));
            BuildPicker(control, row);
            if (press is not null)
                AddFooter(($"Keep {_session.Catalog.FaceOf(press, _session.Document.Profile).Kind}", "KeepExtra", () => _session.OpenRow(row)));
            else if (own is null)
                AddFooter(($"Remove {name}", "RemoveExtra", () => _session.OpenRow(ControlRow.Press)));
            return;
        }

        if (press.Menu is { } menu)
        {
            var exists = _session.MenuOf(menu) is not null;
            var card = Section(null);
            card.Children.Add(Note(exists ? $"Opens the menu \u201C{menu}\u201D." : $"The menu \u201C{menu}\u201D was deleted."));
            if (exists)
            {
                var edit = Ui.Button("Edit menu", "ghost");
                edit.Name = "EditMenu";
                edit.Margin = new Thickness(-10, -6, 0, 0);
                edit.Click += (_, _) => _session.EditMenu(menu);
                card.Children.Add(edit);
            }
        }
        else
        {
            var fields = _session.Catalog.Fields(press.Action);
            var editor = new SettingsEditor(fields, press.Settings);
            void AddFields(StackPanel to, IEnumerable<SettingField> some)
            {
                foreach (var field in some)
                    to.Children.Add(FieldEditor(editor, field, v => _session.SetExtraSettings(control, row, v)));
            }
            // Its look comes from "Name and icon" below; it has no key of its own to draw.
            var main = fields.Where(f => !f.IsLook && !f.Advanced).ToList();
            if (_session.Catalog.Registry.Get(press.Action) is null)
                Section(null).Children.Add(Note("The app that added this was removed. It works again once you allow the app."));
            if (main.Count > 0)
                AddFields(Section(null), main);
            if (fields.Any(f => f.Advanced && !f.IsLook))
                AddFields(Folded("more", "More options"), fields.Where(f => f.Advanced && !f.IsLook));

            var face = Folded("extra", "Name and icon", _session.HasScreen(control) ? "The key shows them for a second when this runs." : "A note on your screen shows them when this runs.");
            var look = new SettingsEditor(_session.Catalog.ExtraFields, System.Text.Json.JsonSerializer.SerializeToElement(new { label = press.Label, color = press.Color, icon = press.Icon }));
            foreach (var field in _session.Catalog.ExtraFields)
                face.Children.Add(FieldEditor(look, field, v => _session.SetExtraFace(control, row, v)));
        }
        AddFooter(("Change action", "ChangeExtra", () => _session.OpenRow(row, choose: true)), ($"Remove {name}", "RemoveExtra", () => _session.RemoveExtra(control, row)));
    }

    private void AddFooter(params (string Text, string Name, Action Run)[] links)
    {
        var line = new WrapPanel { Margin = new Thickness(-10, 0, 0, -6) };
        foreach (var (text, name, run) in links)
        {
            var button = Ui.Button(text, "ghost");
            button.Name = name;
            button.Padding = new Thickness(10, 5);
            button.Click += (_, _) => run();
            line.Children.Add(button);
        }
        Section(null).Children.Add(line);
    }

    /// <summary>How the press works and what it costs, in the row itself.</summary>
    private Border Explain(DeckControl control, ControlRow row)
    {
        var (noun, slot, presses) = (Noun(control), _session.SlotOf(control), _session.Presses);
        var atOnce = slot?.PressAtOnce == true || slot?.Extras.Any() != true && _session.OwnExtraOf(control) is not null;
        var hasDouble = slot?.Double is not null || _session.OwnExtraOf(control) is not null;
        var text = row == ControlRow.Double
            ? $"Press the {noun} twice within {Seconds(presses.DoubleWindow)}. " + (atOnce ? "A double press runs the normal press too."
                : $"The normal press then runs {Seconds(presses.DoubleWindow)} later, because Dockhand waits for a second one.")
            : _session.OnPad ? "A pad's shortcut doesn't say when you let go, so a long press can't work here. A double press can."
            : $"Hold the {noun} for {Seconds(presses.LongHold)}. " + (atOnce ? "A long press runs the normal press too." : hasDouble ? "Let go sooner for a normal press." : "The normal press then runs when you let go.")
                + " Doesn't work on extra macro pads.";
        var timing = Ui.Link("Change timing", "ChangeTiming");
        timing.Margin = new Thickness(-8, 0, 0, -4);
        timing.Click += (_, _) => _session.EditDeckStyle(DeckScreen.Presses);
        return new Border
        {
            Name = "HowItWorks", Background = Brush.Parse("#16233A"), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10),
            Child = new StackPanel { Spacing = 4, Children = { new TextBlock { Text = text, FontSize = 12.5, LineHeight = 18, Foreground = Ui.Text, TextWrapping = TextWrapping.Wrap }, timing } },
        };
    }

    /// <summary>The usual actions and the menus, right in the row. A click uses one.</summary>
    private void BuildPicker(DeckControl control, ControlRow row)
    {
        var card = Section(null);
        var tiles = new WrapPanel { Name = "ExtraPicker", ItemWidth = 78 };
        void Tile(string id, string text, byte[] png, string? tip, Action pick)
        {
            var tile = Ui.Button("", "ghost", tip);
            tile.Name = "Pick_" + id;
            tile.Padding = new Thickness(2, 6);
            tile.HorizontalAlignment = HorizontalAlignment.Stretch;
            tile.HorizontalContentAlignment = HorizontalAlignment.Center;
            tile.VerticalAlignment = VerticalAlignment.Top;
            tile.Content = new StackPanel
            {
                Spacing = 5,
                Children =
                {
                    new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(10), ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Center, Child = new Image { Source = new Bitmap(new MemoryStream(png)) } },
                    new TextBlock { Text = text, FontSize = 11.5, Foreground = Ui.Text, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis },
                },
            };
            Avalonia.Automation.AutomationProperties.SetName(tile, text);
            tile.Click += (_, _) => pick();
            tiles.Children.Add(tile);
        }
        foreach (var action in CommonExtras.Select(_session.Catalog.Registry.Get).OfType<DeckActionRegistration>().Where(a => _session.WhyNotExtra(a.Id) is null))
            Tile(action.Id, action.DisplayName, Icon(new ExtraPress { Action = action.Id }), action.Description, () => _session.AssignExtra(control, row, action.Id));
        foreach (var menu in _session.Menus)
            Tile("menu_" + menu, menu, Icon(new ExtraPress { Menu = menu }), "Opens this menu", () => _session.SetExtraMenu(control, row, menu));
        card.Children.Add(tiles);
        card.Children.Add(Note("The tiles under the deck have all actions. Click one there, or drag it here."));
    }

    /// <summary>Timing of double and long presses, and what the deck shows of them.</summary>
    private void BuildPressTiming()
    {
        var card = Section(null, "You add them on a key, button or knob.");
        void Slide(string label, string name, int min, int max, Func<PressSettings, int> get, Func<PressSettings, int, PressSettings> set)
        {
            var value = new TextBlock { Text = Seconds(get(_session.Presses)), Foreground = Ui.Dim, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Right };
            var slider = new Slider { Name = name, Minimum = min, Maximum = max, Value = get(_session.Presses), TickFrequency = 50, IsSnapToTickEnabled = true, Margin = new Thickness(0, -6) };
            slider.ValueChanged += (_, e) =>
            {
                var ms = (int)Math.Round(e.NewValue / 50) * 50;
                value.Text = Seconds(ms);
                if (!_building)
                    _session.SetPresses(set(_session.Presses, ms));
            };
            card.Children.Add(new Panel { Children = { new TextBlock { Text = label, FontWeight = FontWeight.Medium, FontSize = 13 }, value } });
            card.Children.Add(slider);
        }
        Slide("Time for the second press", "DoubleMs", PressSettings.MinDoubleMs, PressSettings.MaxDoubleMs, p => p.DoubleWindow, (p, ms) => p with { DoubleMs = ms });
        Slide("Hold for a long press", "LongMs", PressSettings.MinLongMs, PressSettings.MaxLongMs, p => p.LongHold, (p, ms) => p with { LongMs = ms });
        void Switch(string label, string name, Func<PressSettings, bool> get, Func<PressSettings, bool, PressSettings> set)
        {
            var toggle = new ToggleSwitch { Name = name, IsChecked = get(_session.Presses), OnContent = label, OffContent = label };
            toggle.IsCheckedChanged += (_, _) =>
            {
                if (!_building)
                    _session.SetPresses(set(_session.Presses, toggle.IsChecked == true));
            };
            card.Children.Add(toggle);
        }
        Switch("Mark keys that have more presses", "PressMarks", p => p.Marks, (p, on) => p with { Marks = on });
        Switch("Fill a frame while you hold a key", "PressProgress", p => p.Progress, (p, on) => p with { Progress = on });
        Switch("Show what a double or long press ran", "PressRan", p => p.ShowRan, (p, on) => p with { ShowRan = on });
    }
}
