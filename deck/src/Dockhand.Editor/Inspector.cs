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
internal sealed class Inspector : FormPanel
{
    private string? _shownFor;

    public Inspector(EditorSession session) : base(session)
    {
    }

    private string SelectionKey => $"{_session.EditingDeckStyle}|{_session.Page}|{_session.Selected}|{_session.SelectedSlot?.Action}|{PopupKey}|{_session.Document.Pages.Count}|{_session.Live}|{_session.Revision}";

    /// <summary>Without the picked items: their list updates itself, and a rebuild would scroll away from it.</summary>
    private string? PopupKey => _session.SelectedSlot?.Popup is { } p ? $"{p.Show}/{p.Look}/{p.Seconds}" : null;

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
            var control = _session.Selected;
            var slot = _session.SelectedSlot;
            var popup = slot?.Popup;
            if (slot is { Action.Length: 0 })
                slot = null; // a knob with only a popup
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

            if (slot is null)
            {
                actionCard.Children.Add(new TextBlock
                {
                    Text = control.Type == ControlType.Knob
                        ? "Pick what this knob does when you turn or press it."
                        : "Pick an action to put on this control.",
                    Foreground = MainWindow.Faint, TextWrapping = TextWrapping.Wrap,
                });
                if (knob)
                    BuildPopup(control, popup, null);
                return;
            }

            // Title: actions with their own "label" setting use that instead, unless the profile already has a title.
            var fields = _session.Catalog.Fields(slot.Action);
            var hasLabel = fields.Any(f => f.Key == "label");
            if (!hasLabel || slot.Title is not null)
            {
                var title = new TextBox { Text = slot.Title ?? "", PlaceholderText = "Optional" };
                title.TextChanged += (_, _) => { if (!_building) _session.SetTitle(control, title.Text); };
                actionCard.Children.Add(Field("Title", title, hasLabel ? "Used when Label below is empty." : "Shown while the action is loading."));
            }

            // Settings
            if (fields.Count > 0)
            {
                var settingsCard = Section("Settings");
                var editor = new SettingsEditor(fields, slot.Settings);
                foreach (var field in fields)
                    settingsCard.Children.Add(FieldEditor(editor, field, v => _session.SetSettings(control, v)));
            }

            if (knob)
                BuildPopup(control, popup, reg);

            // Appearance: only keys have a screen.
            if (control.Type == ControlType.Key)
            {
                var appearance = Section("Appearance", "Overrides the deck style for this key. Leave empty to use the deck style.");
                var style = new SettingsEditor(_session.Catalog.StyleFields, EditorSession.StyleValues(slot.Style));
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

    /// <summary>What a press opens on the PC's screen, in place of the action's own press.</summary>
    private void BuildPopup(DeckControl control, KnobPopup? popup, DeckActionRegistration? action)
    {
        var card = Section("When pressed");
        var menus = _session.Catalog.KnobMenus;
        var own = action is null ? "Nothing" : "Normal press";
        var items = new List<ActionItem> { new(null, own, action?.DisplayName) };
        items.AddRange(menus.Select(m => new ActionItem(m.Id, m.Name, "Popup")));
        if (popup is not null && items.All(i => i.Id != popup.Show))
            items.Add(new ActionItem(popup.Show, popup.Show, "Unknown"));
        var menu = menus.FirstOrDefault(m => m.Id == popup?.Show);
        var picker = new ComboBox
        {
            Name = "KnobPopup",
            ItemsSource = items,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = new FuncDataTemplate<ActionItem>((item, _) => ItemView(item)),
            SelectedItem = items.First(i => i.Id == popup?.Show),
        };
        picker.SelectionChanged += (_, _) =>
        {
            if (!_building && picker.SelectedItem is ActionItem item)
                _session.SetPopup(control, item.Id is null ? null : new KnobPopup { Show = item.Id, Seconds = popup?.Seconds ?? KnobPopup.DefaultSeconds });
        };
        card.Children.Add(Field("Press opens", picker, menu?.Description
            ?? (popup is null ? "A press can open a small popup on your screen instead. Turning keeps its normal job until it is open." : null)));
        if (popup is null || menu is null)
            return;
        KnobPopup Now() => _session.SlotOf(control)?.Popup ?? popup;

        if (menu.Looks.Count > 1)
        {
            var look = new ComboBox
            {
                Name = "KnobPopupLook",
                ItemsSource = menu.Looks.Select(l => l.Name).ToList(),
                SelectedIndex = Math.Max(0, menu.Looks.ToList().FindIndex(l => l.Id == popup.Look)),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            look.SelectionChanged += (_, _) =>
            {
                if (!_building && look.SelectedIndex >= 0)
                    _session.SetPopup(control, Now() with { Look = menu.Looks[look.SelectedIndex].Id });
            };
            card.Children.Add(Field("Look", look, null));
        }
        if (_session.Catalog.Options(menu) is { } source)
            card.Children.Add(Field("Show only", PopupItems(source, () => Now().Items ?? [],
                items => _session.SetPopup(control, Now() with { Items = items.Count == 0 ? null : items })),
                "In this order. Leave it empty to show all, the ones used today first."));
        var choices = Enumerable.Range(1, 5).Append(popup.Seconds).Distinct().Order().ToList();
        var seconds = new ComboBox
        {
            Name = "KnobPopupSeconds",
            ItemsSource = choices.Select(s => s == 1 ? "1 second" : $"{s} seconds").ToList(),
            SelectedIndex = choices.IndexOf(popup.Seconds),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        seconds.SelectionChanged += (_, _) =>
        {
            if (!_building && seconds.SelectedIndex >= 0)
                _session.SetPopup(control, Now() with { Seconds = choices[seconds.SelectedIndex] });
        };
        card.Children.Add(Field("Closes after", seconds, "Counted from the last turn. Before the first turn it waits twice as long."));
    }

    /// <summary>The picked choices with buttons to move and remove them, and a dropdown to add more.</summary>
    private StackPanel PopupItems(ISettingOptions source, Func<IReadOnlyList<KnobPopupItem>> get, Action<IReadOnlyList<KnobPopupItem>> set)
    {
        var rows = new StackPanel { Spacing = 4, Name = "KnobPopupItems" };
        var add = new ComboBox
        {
            Name = "KnobPopupAdd",
            PlaceholderText = "Add\u2026",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = new FuncDataTemplate<SettingOption>((option, _) => OptionView(option)),
        };
        IReadOnlyList<SettingOption> all = [];
        var filling = false;
        string Id(SettingOption option) => option.Values.GetValueOrDefault(source.Keys[0])?.ToString() ?? "";

        void Change(Action<List<KnobPopupItem>> edit)
        {
            var items = get().ToList();
            edit(items);
            set(items);
            Show();
        }
        void Show()
        {
            var items = get();
            rows.Children.Clear();
            for (var i = 0; i < items.Count; i++)
            {
                var (index, item) = (i, items[i]);
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto") };
                // The account's current name and colour win over the saved ones.
                var known = all.FirstOrDefault(o => Id(o) == item.Id);
                var name = OptionView(known ?? new SettingOption(item.Name, item.Color, new Dictionary<string, System.Text.Json.Nodes.JsonNode?> { [source.Keys[0]] = item.Id }));
                name.VerticalAlignment = VerticalAlignment.Center;
                name.ClipToBounds = true;
                row.Children.Add(name);
                void Tool(int column, string text, string tip, bool enabled, Action<List<KnobPopupItem>> edit)
                {
                    var button = Ui.Button(text, "ghost", tip);
                    button.IsEnabled = enabled;
                    button.Opacity = enabled ? 1 : 0; // keeps its place, so the others stay in line
                    button.Padding = new Thickness(9, 4);
                    button.Click += (_, _) => Change(edit);
                    Grid.SetColumn(button, column);
                    row.Children.Add(button);
                }
                Tool(1, "\u2191", "Move up", index > 0, l => (l[index - 1], l[index]) = (l[index], l[index - 1]));
                Tool(2, "\u2193", "Move down", index < items.Count - 1, l => (l[index + 1], l[index]) = (l[index], l[index + 1]));
                Tool(3, "\u2715", "Remove", true, l => l.RemoveAt(index));
                rows.Children.Add(row);
            }
            rows.IsVisible = items.Count > 0;
            filling = true;
            add.ItemsSource = all.Where(o => items.All(i => i.Id != Id(o))).ToList();
            add.SelectedItem = null;
            filling = false;
        }

        add.SelectionChanged += (_, _) =>
        {
            if (_building || filling || add.SelectedItem is not SettingOption option)
                return;
            // Not from inside the selection event: it replaces the list that is being used.
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Change(l => l.Add(new KnobPopupItem(Id(option), option.Name, option.Color))));
        };
        Show();
        var account = AccountChoices(source, add, options => { all = options; Show(); });
        account.Children.Insert(0, rows);
        return account;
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
