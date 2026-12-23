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

    private void BuildMenu(string name, DeckMenu menu)
    {
        if (_openEntryOf != name)
            (_openEntryOf, _openEntry) = (name, -1);
        var kinds = _session.Catalog.MenuKinds;
        var kind = kinds.FirstOrDefault(k => k.Id == menu.Show);
        var back = Ui.Button("", "ghost", "Leave this menu");
        back.Name = "AllMenus";
        back.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { IconView("arrow-left", 15)!, new TextBlock { Text = "All menus" } } };
        back.Click += (_, _) => _session.CloseMenu();
        var delete = Ui.Button("Delete menu", "ghost", "Controls that open it get their normal press back");
        delete.Foreground = Ui.Error;
        delete.HorizontalAlignment = HorizontalAlignment.Right;
        delete.Name = "DeleteMenu";
        var readyMade = _session.Document.Profile.IsReadyMade(name);
        delete.IsVisible = !readyMade;
        var armed = false;
        delete.Click += (_, _) =>
        {
            if (armed)
                _session.DeleteMenu(name); // Undo brings it back
            armed = true;
            delete.Content = "Click again to delete";
        };
        Grid.SetColumn(delete, 1);
        _panel.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(-10, -8, -8, -6), Children = { back, delete } });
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
        var named = (StackPanel)Field("Menu name", box, null);
        named.Children.Add(error);
        card.Children.Add(named);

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

        var looks = kind?.Looks.Count > 1;
        if (!readyMade || looks)
            card = Section(readyMade ? "Look" : "Kind and look");
        if (!readyMade) // another kind would be as good as deleting it
            card.Children.Add(Dropdown("Shows", "MenuShow", kinds.Select(k => (k.Id, k.Name)), menu.Show,
            id => _session.ChangeMenu(name, m => m with { Show = id, Look = null }), kind?.Description));
        if (looks)
            card.Children.Add(Dropdown("Look", "MenuLook", kind!.Looks.Select(l => (l.Id, l.Name)), menu.Look ?? kind.Looks[0].Id,
                id => _session.ChangeMenu(name, m => m with { Look = id })));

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
            look.Children.Add(new TextBlock { Text = "Nothing opens this menu yet. Use the button below, or drag the menu from the shelf onto a key, button or knob.", Foreground = Ui.Amber, FontSize = 12, TextWrapping = TextWrapping.Wrap });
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
        var target = _session.Selected;
        if (!string.Equals(_session.SlotOf(target)?.Menu, name, StringComparison.OrdinalIgnoreCase))
        {
            var open = Ui.Button($"Open with {Heading(target).ToLowerInvariant()}", "ghost", $"A press of {Heading(target).ToLowerInvariant()} on {_session.Page} opens this menu");
            open.Name = "OpenWithSelected";
            open.HorizontalAlignment = HorizontalAlignment.Left;
            open.Click += (_, _) =>
            {
                _session.SetMenu(target, name);
                Rebuild();
            };
            look.Children.Add(open);
        }

        var appearance = Folded("menu-look", "Look of this menu", "What you leave empty follows the key that opens the menu, and then the look of all keys.");
        var style = new SettingsEditor(_session.Catalog.MenuStyleFields, EditorSession.StyleValues(menu.Style));
        foreach (var field in _session.Catalog.MenuStyleFields)
            appearance.Children.Add(FieldEditor(style, field, v =>
            {
                _session.ChangeMenu(name, m => m with { Style = EditorSession.ToStyle(v) }, "style");
                _refreshPreview?.Invoke();
            }));
    }

    private StackPanel? _entryRows;
    private Border? _entryHint;
    private Action<Action<List<Slot>>>? _changeEntries;
    private Action? _showEntries;

    /// <summary>
    /// The entries of a menu. Tiles are dragged in from the shelf, the grips sort, and a click opens
    /// an entry's name and settings below it.
    /// </summary>
    private void BuildEntries(string name)
    {
        var card = Section("Entries");
        var preview = new Image { MaxWidth = 290, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -8, 0, -14), Name = "MenuPreview" };
        var rows = new StackPanel { Spacing = 4, Name = "MenuEntries" };
        var hint = new Border
        {
            Name = "MenuEntryHint", Padding = new Thickness(12, 10), CornerRadius = new CornerRadius(10), BorderBrush = Ui.Line, BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = "Drag tiles from below into this list, or click one to add it at the end.", Foreground = Ui.Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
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
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
                var grip = Ui.Button("", "ghost", "Drag to sort. Or use the up and down arrow keys.");
                grip.Name = $"Grip_{index}";
                grip.Content = IconView("grip-vertical", 15);
                grip.Padding = new Thickness(4, 8);
                grip.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.SizeNorthSouth);
                grip.KeyDown += (_, e) =>
                {
                    var to = e.Key switch { Avalonia.Input.Key.Up => index - 1, Avalonia.Input.Key.Down => index + 1, _ => -1 };
                    if (to < 0 || to >= entries.Count)
                        return;
                    e.Handled = true;
                    Change(l => (l[index], l[to]) = (l[to], l[index]));
                    rows.Children.OfType<Grid>().ElementAt(to).Children[0].Focus();
                };
                _draggable(grip, new DragItem(DragKind.Entry, name, index));
                var head = Ui.Button("", "ghost", "Change this entry's name and settings");
                head.HorizontalAlignment = HorizontalAlignment.Stretch;
                head.HorizontalContentAlignment = HorizontalAlignment.Left;
                head.Padding = new Thickness(6, 5);
                head.Content = EntryView(entries[i]);
                head.Click += (_, _) =>
                {
                    _openEntry = _openEntry == index ? -1 : index;
                    Show();
                };
                var remove = Ui.Button("\u2715", "ghost", "Remove");
                remove.Padding = new Thickness(9, 4);
                remove.VerticalAlignment = VerticalAlignment.Center;
                remove.Click += (_, _) => Change(l => l.RemoveAt(index));
                Grid.SetColumn(head, 1);
                Grid.SetColumn(remove, 3);
                row.Children.Add(grip);
                row.Children.Add(head);
                row.Children.Add(remove);
                if (_session.Catalog.Registry.Get(entries[i].Action)?.AppId is { } id && _session.Catalog.ConnectedApps.FirstOrDefault(a => a.Id == id) is { } app)
                {
                    var badge = Shelf.Badge(app, 18);
                    badge.VerticalAlignment = VerticalAlignment.Center;
                    ToolTip.SetTip(badge, app.Name);
                    Grid.SetColumn(badge, 2);
                    row.Children.Add(badge);
                }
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
        _refreshPreview = ShowPreview;
        (_entryRows, _entryHint, _changeEntries, _showEntries) = (rows, hint, Change, Show);
        Show();
        card.Children.Add(rows);
        card.Children.Add(hint);
        card.Children.Add(preview);
    }

    /// <summary>Adds an entry to the open menu and opens its settings. False for actions that need a key.</summary>
    public bool AddEntry(int index, string actionId)
    {
        if (_session.FillingMenu is not { } menu || !_session.InsertEntry(menu, index, actionId))
            return false;
        _openEntry = Math.Min(index, _session.MenuOf(menu)!.Entries!.Count - 1);
        _showEntries?.Invoke();
        // Long menus: bring the new entry into view, once it is laid out.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _entryRows?.Children.OfType<Grid>().ElementAtOrDefault(_openEntry)?.BringIntoView(), Avalonia.Threading.DispatcherPriority.Background);
        return true;
    }

    /// <summary>Moves an entry of the open menu before the one at <paramref name="before"/>.</summary>
    public void MoveEntry(int from, int before)
    {
        if (before != from && before != from + 1)
            _changeEntries?.Invoke(l =>
            {
                var moved = l[from];
                l.RemoveAt(from);
                l.Insert(Math.Clamp(before > from ? before - 1 : before, 0, l.Count), moved);
            });
    }

    /// <summary>
    /// Where a tile held at <paramref name="at"/> would go into the list, and the line that shows it;
    /// null if it isn't over the sidebar. Anywhere in the sidebar counts.
    /// </summary>
    public (int Index, Rect? Line)? EntrySlotAt(Point at, Visual root)
    {
        Rect? AreaOf(Visual v) => v.TranslatePoint(default, root) is { } from && v.TranslatePoint(new Point(v.Bounds.Width, v.Bounds.Height), root) is { } to ? new Rect(from, to) : null;
        if (AreaOf(this) is not { } panel || !panel.Contains(at) || _entryRows is null || _entryHint is null)
            return null;
        var rows = _entryRows.Children.OfType<Grid>().Select(r => AreaOf(r)).OfType<Rect>().ToList();
        var index = rows.TakeWhile(r => r.Center.Y < at.Y).Count();
        var y = index < rows.Count ? rows[index].Y - 2 : (AreaOf(_entryHint)?.Y ?? 0) - 7;
        var list = AreaOf(_entryHint) ?? panel;
        return (index, y >= panel.Y && y <= panel.Bottom ? new Rect(list.X, y, list.Width, 0) : null);
    }

    /// <summary>Scrolls the form. Returns false at its end.</summary>
    public bool ScrollBy(double y)
    {
        var scroll = (ScrollViewer)Content!;
        var to = Math.Clamp(scroll.Offset.Y + y, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
        if (to == scroll.Offset.Y)
            return false;
        scroll.Offset = scroll.Offset.WithY(to);
        return true;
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
        foreach (var field in fields.OrderBy(f => f.IsLook ? 1 : f.Advanced ? 2 : 0)) // the same order as on a key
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
