using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using DeckControl = Dockhand.Device.Control;

namespace Dockhand.Editor;

/// <summary>Menus in the inspector: which one a press opens, and what is in them.</summary>
internal sealed partial class Inspector
{
    /// <summary>Entry whose settings are open.</summary>
    private int _openEntry = -1;
    private string? _openEntryOf;

    /// <summary>Draws the menu's preview again; null while there is none.</summary>
    private Action? _refreshPreview;

    /// <summary>Without the lists: they update themselves, and a rebuild would scroll away from them.</summary>
    private string? MenuKey => _session.EditingMenu is { } name && _session.MenuOf(name) is { } m ? $"{name}|{m.Show}|{m.Look}|{m.Knob}|{m.Seconds}|{m.Source}" : string.Join('/', _session.Menus);

    /// <summary>What a press opens on the PC's screen, in place of the action's own press.</summary>
    private void BuildPress(DeckControl control, Slot? slot, DeckActionRegistration? action)
    {
        const string New = "\u0001new";
        var card = Section("When pressed");
        var current = slot?.Menu;
        var items = new List<ActionItem> { new(null, action is null ? "Nothing" : "Normal press", action?.DisplayName) };
        items.AddRange(_session.Menus.Select(m => new ActionItem(m, m, "Menu")));
        if (current is not null && items.All(i => !string.Equals(i.Id, current, StringComparison.OrdinalIgnoreCase)))
            items.Add(new ActionItem(current, current, "Deleted menu"));
        items.Add(new ActionItem(New, "New menu\u2026", null));
        var picker = new ComboBox
        {
            Name = "PressOpens",
            ItemsSource = items,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = new FuncDataTemplate<ActionItem>((item, _) => ItemView(item)),
            SelectedItem = items.First(i => string.Equals(i.Id, current, StringComparison.OrdinalIgnoreCase)),
        };
        picker.SelectionChanged += (_, _) =>
        {
            if (_building || picker.SelectedItem is not ActionItem item)
                return;
            if (item.Id == New)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => _session.AddMenu(control));
            else
                _session.SetMenu(control, item.Id);
        };
        var menu = _session.MenuOf(current);
        card.Children.Add(Field("Press opens", picker, menu is null
            ? "A press can open a menu on your screen instead. A knob then turns and chooses."
            : $"The {Heading(DeckControl.Knob(menu.Knob)).ToLowerInvariant()} turns and chooses. Press this again to close it without choosing."
                + (action is not null && control.HasDisplay ? " The key keeps showing its action; set Action to Nothing to show the menu's icon and name." : "")));
        if (menu is null)
            return;
        var edit = Ui.Button("Edit this menu", "ghost");
        edit.Name = "EditMenu";
        edit.Click += (_, _) => _session.EditMenu(current!);
        card.Children.Add(edit);
    }

    private void BuildMenu(string name, DeckMenu menu)
    {
        if (_openEntryOf != name)
            (_openEntryOf, _openEntry) = (name, -1);
        var kinds = _session.Catalog.MenuKinds;
        var kind = kinds.FirstOrDefault(k => k.Id == menu.Show);
        AddHeading(name, "Menu");
        var card = Section(null);

        var box = new TextBox { Text = name, Name = "MenuName" };
        var error = new TextBlock { Foreground = MainWindow.Warn, FontSize = 12, IsVisible = false, TextWrapping = TextWrapping.Wrap };
        void Rename()
        {
            if (_building || _session.EditingMenu != name || (box.Text ?? "").Trim() == name)
                return;
            try
            {
                _session.RenameMenu(name, box.Text ?? "");
            }
            catch (InvalidOperationException ex)
            {
                error.Text = ex.Message;
                error.IsVisible = true;
            }
        }
        box.LostFocus += (_, _) => Rename();
        box.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) Rename(); };
        var named = (StackPanel)Field("Name", box, null);
        named.Children.Add(error);
        card.Children.Add(named);

        card.Children.Add(Dropdown("Shows", "MenuShow", kinds.Select(k => (k.Id, k.Name)), menu.Show,
            id => _session.ChangeMenu(name, m => m with { Show = id, Look = null }), kind?.Description));
        if (kind?.Looks.Count > 1)
            card.Children.Add(Dropdown("Look", "MenuLook", kind.Looks.Select(l => (l.Id, l.Name)), menu.Look ?? kind.Looks[0].Id,
                id => _session.ChangeMenu(name, m => m with { Look = id })));

        _refreshPreview = null;
        if (menu.Show == DeckMenu.Own)
            BuildEntries(name);
        else if (menu.Show == "app")
        {
            var lists = _session.Catalog.AppLists.ToList();
            if (menu.Source is { Length: > 0 } now && lists.All(l => l.Source != now))
                lists.Add((now, $"{now} (not offered now)"));
            lists.Insert(0, ("", "None picked"));
            var listCard = Section("List", "A list that a connected app serves. What you pick is sent to the app. Apps appear here once they have connected.");
            listCard.Children.Add(Dropdown("Shows", "MenuSource", lists, menu.Source ?? "",
                id => _session.ChangeMenu(name, m => m with { Source = id.Length == 0 ? null : id })));
        }
        else if (kind is not null && _session.Catalog.Options(kind) is { } source)
            Section("Show only", "In this order. Leave it empty to show all, the ones used today first.").Children.Add(
                Picks(source, () => _session.MenuOf(name)?.Items ?? [], items => _session.ChangeMenu(name, m => m with { Items = items.Count == 0 ? null : items })));

        var turning = Section("Turning and choosing");
        turning.Children.Add(Dropdown("Turned with", "MenuKnob", new[] { 1, 0, 2 }.Append(menu.Knob).Distinct().Select(k => (k, Heading(DeckControl.Knob(k)))), menu.Knob,
            knob => _session.ChangeMenu(name, m => m with { Knob = knob }), "Turning moves, pressing it chooses. It does its normal job again when the menu is closed."));
        turning.Children.Add(Dropdown("Closes after", "MenuSeconds",
            new[] { 2, 3, 4, 6, 10 }.Append(menu.Seconds).Where(s => s > 0).Distinct().Order().Append(0).Select(s => (s, s == 0 ? "Never by itself" : s == 1 ? "1 second" : $"{s} seconds")), menu.Seconds,
            seconds => _session.ChangeMenu(name, m => m with { Seconds = seconds }),
            menu.Seconds == 0 ? "Only a press of the knob chooses."
                : menu.Show == "media" ? "Counted from the last turn."
                : "Counted from the last turn, and then it takes your choice. Without a turn it only closes."));

        var look = Section("Keys that open it", "For keys with no action of their own.");
        var editor = new SettingsEditor(_session.Catalog.MenuFields, System.Text.Json.JsonSerializer.SerializeToElement(new { icon = menu.Icon, color = menu.Color }));
        foreach (var field in _session.Catalog.MenuFields)
            look.Children.Add(FieldEditor(editor, field, _ =>
            {
                string? Value(string key) => editor.Get(key)?.ToString() is { Length: > 0 } v ? v : null;
                _session.ChangeMenu(name, m => m with { Icon = Value("icon"), Color = Value("color") }, "face");
                _refreshPreview?.Invoke();
            }));
        var openers = _session.Document.OpenersOf(name);
        if (openers.Count == 0)
            look.Children.Add(new TextBlock { Text = "Nothing opens this menu yet. Click a key, button or knob and pick it under Press opens.", Foreground = Ui.Amber, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        else
        {
            var links = new WrapPanel();
            foreach (var (page, control) in openers)
            {
                var link = Ui.Button($"{Heading(control)} \u00B7 {page}", "ghost", "Go there");
                link.Click += (_, _) =>
                {
                    _session.SelectPage(page);
                    _session.Select(control);
                };
                links.Children.Add(link);
            }
            look.Children.Add(Field("Opened by", links, null));
        }

        var appearance = Section("Appearance", "Leave a field empty to use the look of the key that opens the menu, and then the deck style.");
        var style = new SettingsEditor(_session.Catalog.MenuStyleFields, EditorSession.StyleValues(menu.Style));
        foreach (var field in _session.Catalog.MenuStyleFields)
            appearance.Children.Add(FieldEditor(style, field, v =>
            {
                _session.ChangeMenu(name, m => m with { Style = EditorSession.ToStyle(v) }, "style");
                _refreshPreview?.Invoke();
            }));

        var delete = Ui.Button("Delete menu", "ghost", "Controls that open it get their normal press back");
        delete.Foreground = Ui.Error;
        delete.HorizontalAlignment = HorizontalAlignment.Left;
        delete.Name = "DeleteMenu";
        delete.Click += (_, _) => _session.DeleteMenu(name); // Undo brings it back
        _panel.Children.Add(delete);
    }

    /// <summary>The entries of a menu: sort, remove, add, and a click opens one's settings below it.</summary>
    private void BuildEntries(string name)
    {
        var card = Section("Entries");
        var preview = new Image { MaxWidth = 290, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -8, 0, -14), Name = "MenuPreview" };
        var rows = new StackPanel { Spacing = 4, Name = "MenuEntries" };
        var add = new ComboBox
        {
            Name = "MenuEntryAdd",
            PlaceholderText = "Add an action\u2026",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = new FuncDataTemplate<ActionItem>((item, _) => ItemView(item)),
            ItemsSource = _session.Catalog.ForMenus.Select(r => new ActionItem(r.Id, r.DisplayName, r.Group)).ToList(),
        };
        List<Slot> Entries() => [.. _session.MenuOf(name)?.Entries ?? []];

        void ShowPreview()
        {
            var png = _session.MenuOf(name) is { } menu ? _session.Catalog.Preview(name, menu, _session.StyleBehind(name)) : null;
            preview.IsVisible = png is not null;
            preview.Source = png is null ? null : new Bitmap(new MemoryStream(png));
        }
        void Change(Action<List<Slot>> edit)
        {
            var entries = Entries();
            var open = entries.ElementAtOrDefault(_openEntry);
            edit(entries);
            _openEntry = open is null ? -1 : entries.IndexOf(open); // it stays open when it moves
            _session.ChangeMenu(name, m => m with { Entries = entries.Count == 0 ? null : entries });
            Show();
        }
        void Show()
        {
            ShowPreview();
            var entries = Entries();
            var building = _building;
            _building = true;
            rows.Children.Clear();
            for (var i = 0; i < entries.Count; i++)
            {
                var index = i;
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto") };
                var head = Ui.Button("", "ghost", "Change this entry");
                head.HorizontalAlignment = HorizontalAlignment.Stretch;
                head.HorizontalContentAlignment = HorizontalAlignment.Left;
                head.Padding = new Thickness(6, 5);
                head.Content = EntryView(entries[i]);
                head.Click += (_, _) =>
                {
                    _openEntry = _openEntry == index ? -1 : index;
                    Show();
                };
                row.Children.Add(head);
                AddTools<Slot>(row, index, entries.Count, Change);
                rows.Children.Add(row);
                if (index == _openEntry)
                    rows.Children.Add(EntryForm(name, index, entries[i], () =>
                    {
                        if (Entries().ElementAtOrDefault(index) is { } now)
                            head.Content = EntryView(now);
                        ShowPreview();
                    }));
            }
            _building = building;
        }
        add.SelectionChanged += (_, _) =>
        {
            if (_building || add.SelectedItem is not ActionItem { Id: { } id })
                return;
            // Not from inside the selection event: it clears the selection.
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                add.SelectedItem = null;
                Change(l => l.Add(new Slot { Action = id }));
                _openEntry = Entries().Count - 1;
                Show();
            });
        };
        _refreshPreview = ShowPreview;
        Show();
        card.Children.Add(preview);
        card.Children.Add(rows);
        card.Children.Add(Field("Add an entry", add, "An entry does what a key with that action does."));
    }

    private Avalonia.Controls.Control EntryView(Slot entry)
    {
        var (face, kind) = _session.Catalog.FaceOf(entry);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(new Image { Source = new Bitmap(new MemoryStream(_session.Catalog.EntryIcon(face))), Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center });
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = face.Label, Foreground = Ui.Text, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 210 });
        if (!string.Equals(kind, face.Label, StringComparison.OrdinalIgnoreCase))
            text.Children.Add(new TextBlock { Text = kind, Foreground = Ui.Faint, FontSize = 11.5 });
        row.Children.Add(text);
        return row;
    }

    /// <summary>The same form a key with this action has.</summary>
    private Border EntryForm(string name, int index, Slot entry, Action changed)
    {
        var form = new StackPanel { Spacing = 14, Name = "MenuEntryForm" };
        var fields = _session.Catalog.Fields(entry.Action);
        var editor = new SettingsEditor(fields, entry.Settings);
        void Set(Action<Slot> edit)
        {
            _session.ChangeMenu(name, m =>
            {
                List<Slot> entries = [.. m.Entries ?? []];
                if (index >= entries.Count)
                    return m;
                var copy = new Slot { Action = entries[index].Action, Title = entries[index].Title, Settings = entries[index].Settings };
                edit(copy);
                entries[index] = copy;
                return m with { Entries = entries };
            }, $"entry {index}");
            changed();
        }
        if (fields.All(f => f.Key != "label"))
        {
            var title = new TextBox { Text = entry.Title ?? "", PlaceholderText = "Optional" };
            title.TextChanged += (_, _) =>
            {
                var value = string.IsNullOrWhiteSpace(title.Text) ? null : title.Text;
                if (!_building && value != _session.MenuOf(name)?.Entries?.ElementAtOrDefault(index)?.Title)
                    Set(e => e.Title = value);
            };
            form.Children.Add(Field("Name", title, null));
        }
        foreach (var field in fields)
            form.Children.Add(FieldEditor(editor, field, v => Set(e => e.Settings = v)));
        return new Border { Child = form, Padding = new Thickness(8, 12), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(10), Background = Ui.Surface, BorderBrush = Ui.Line, BorderThickness = new Thickness(1) };
    }

    private Avalonia.Controls.Control Dropdown<T>(string label, string id, IEnumerable<(T Value, string Name)> choices, T current, Action<T> set, string? help = null)
    {
        var list = choices.ToList();
        var box = new ComboBox
        {
            Name = id,
            ItemsSource = list.Select(c => c.Name).ToList(),
            SelectedIndex = list.FindIndex(c => EqualityComparer<T>.Default.Equals(c.Value, current)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        box.SelectionChanged += (_, _) =>
        {
            if (!_building && box.SelectedIndex >= 0)
                set(list[box.SelectedIndex].Value);
        };
        return Field(label, box, help);
    }

    /// <summary>Buttons to move and remove a row, in columns 1 to 3.</summary>
    private static void AddTools<T>(Grid row, int index, int count, Action<Action<List<T>>> change)
    {
        void Tool(int column, string text, string tip, bool enabled, Action<List<T>> edit)
        {
            var button = Ui.Button(text, "ghost", tip);
            button.IsEnabled = enabled;
            button.Opacity = enabled ? 1 : 0; // keeps its place, so the others stay in line
            button.Padding = new Thickness(9, 4);
            button.VerticalAlignment = VerticalAlignment.Center;
            button.Click += (_, _) => change(edit);
            Grid.SetColumn(button, column);
            row.Children.Add(button);
        }
        Tool(1, "\u2191", "Move up", index > 0, l => (l[index - 1], l[index]) = (l[index], l[index - 1]));
        Tool(2, "\u2193", "Move down", index < count - 1, l => (l[index + 1], l[index]) = (l[index], l[index + 1]));
        Tool(3, "\u2715", "Remove", true, l => l.RemoveAt(index));
    }

    /// <summary>The picked choices with buttons to move and remove them, and a dropdown to add more.</summary>
    private StackPanel Picks(ISettingOptions source, Func<IReadOnlyList<MenuPick>> get, Action<IReadOnlyList<MenuPick>> set)
    {
        var rows = new StackPanel { Spacing = 4, Name = "MenuPicks" };
        var add = new ComboBox
        {
            Name = "MenuPickAdd",
            PlaceholderText = "Add\u2026",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = new FuncDataTemplate<SettingOption>((option, _) => OptionView(option)),
        };
        IReadOnlyList<SettingOption> all = [];
        var filling = false;
        string Id(SettingOption option) => option.Values.GetValueOrDefault(source.Keys[0])?.ToString() ?? "";

        void Change(Action<List<MenuPick>> edit)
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
                AddTools<MenuPick>(row, index, items.Count, Change);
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
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Change(l => l.Add(new MenuPick(Id(option), option.Name, option.Color))));
        };
        Show();
        var account = AccountChoices(source, add, options => { all = options; Show(); });
        account.Children.Insert(0, rows);
        return account;
    }
}
