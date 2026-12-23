using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Popups;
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
            BuildProjects(name, source);
        else if (kind is not null && _session.Catalog.Entries(kind, _session.Document.Profile) is { } fixedEntries)
            BuildArranged(name, fixedEntries);
        else if (menu.Show == "media")
            Section("Entries", "This menu has no list. A turn to the right plays the next song, to the left the previous one.");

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
    private Action<int, int>? _moveEntry;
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
                var grip = Grip(name, index, entries.Count, rows, to => Change(l => (l[index], l[to]) = (l[to], l[index])));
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
        (_entryRows, _entryHint, _showEntries) = (rows, hint, Show);
        _moveEntry = (from, to) => Change(l => Move(l, from, to));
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
            _moveEntry?.Invoke(from, before);
    }

    private static void Move<T>(List<T> list, int from, int before)
    {
        var moved = list[from];
        list.RemoveAt(from);
        list.Insert(Math.Clamp(before > from ? before - 1 : before, 0, list.Count), moved);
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

    /// <summary>The handle in front of a row: drag it, or move the row with the arrow keys.</summary>
    private Button Grip(string menu, int index, int count, StackPanel rows, Action<int> swap)
    {
        var grip = Ui.Button("", "ghost", "Drag to sort. Or use the up and down arrow keys.");
        grip.Name = $"Grip_{index}";
        grip.Content = IconView("grip-vertical", 15);
        grip.Padding = new Thickness(4, 8);
        grip.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.SizeNorthSouth);
        grip.KeyDown += (_, e) =>
        {
            var to = e.Key switch { Avalonia.Input.Key.Up => index - 1, Avalonia.Input.Key.Down => index + 1, _ => -1 };
            if (to < 0 || to >= count)
                return;
            e.Handled = true;
            swap(to);
            rows.Children.OfType<Grid>().ElementAt(to).Children[0].Focus();
        };
        _draggable(grip, new DragItem(DragKind.Entry, menu, index));
        return grip;
    }

    /// <summary>A row of a ready-made menu. <paramref name="Icon"/> makes its picture; only what isn't a fixed part of the menu can be removed.</summary>
    private sealed record PickRow(MenuPick Pick, Func<Avalonia.Controls.Control?> Icon, bool CanRemove, string? Note = null)
    {
        public string Original => Pick.Name;
        public string Shown => string.IsNullOrWhiteSpace(Pick.Label) ? Pick.Name : Pick.Label;
    }

    /// <summary>The rows of a ready-made menu: a grip sorts, a click on the name edits it in place, the eye hides. Returns what draws them again.</summary>
    private Action PickRows(string name, StackPanel rows, Border hint, Func<List<PickRow>> read, Action<List<MenuPick>, string?> save)
    {
        void Change(Action<List<MenuPick>> edit, string? field = null)
        {
            List<MenuPick> picks = [.. read().Select(r => r.Pick)];
            edit(picks);
            save(picks, field);
            if (field is null) // while typing, the row stays
                Show();
        }
        // The name becomes a text box where it stands. Leaving it only puts the name back: a rebuild
        // would take away the button that is being clicked.
        void Rename(Grid row, Button head, int index)
        {
            if (read().ElementAtOrDefault(index) is not { } item)
                return;
            var box = new TextBox { Name = "PickLabel", Text = item.Shown, PlaceholderText = item.Original, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0) };
            ToolTip.SetTip(box, "Enter to keep it, Esc to go back. Empty means the original name.");
            Grid.SetColumn(box, 1);
            void Set(string? label)
            {
                label = string.IsNullOrWhiteSpace(label) || label.Trim() == item.Original ? null : label.Trim();
                if (label != read().ElementAtOrDefault(index)?.Pick.Label)
                    Change(l => l[index] = l[index] with { Label = label }, $"pick {index}");
            }
            void Close()
            {
                if (!row.Children.Remove(box))
                    return;
                head.IsVisible = true;
                if (read().ElementAtOrDefault(index) is { } now)
                    head.Content = PickView(now);
            }
            box.TextChanged += (_, _) =>
            {
                if (row.Children.Contains(box))
                    Set(box.Text);
            };
            box.LostFocus += (_, _) => Close();
            box.KeyDown += (_, e) =>
            {
                if (e.Key is not (Avalonia.Input.Key.Enter or Avalonia.Input.Key.Escape))
                    return;
                e.Handled = true;
                Set(e.Key == Avalonia.Input.Key.Escape ? item.Pick.Label : box.Text);
                Close();
                head.Focus();
            };
            head.IsVisible = false;
            row.Children.Add(box);
            box.Focus();
            box.SelectAll();
        }
        void Show()
        {
            var building = _building;
            _building = true;
            rows.Children.Clear();
            var items = read();
            for (var i = 0; i < items.Count; i++)
            {
                var (index, item) = (i, items[i]);
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
                var head = Ui.Button("", "ghost", "Give it a name of your own");
                head.Name = $"Pick_{index}";
                head.HorizontalAlignment = HorizontalAlignment.Stretch;
                head.HorizontalContentAlignment = HorizontalAlignment.Left;
                head.Padding = new Thickness(6, 5);
                head.Content = PickView(item);
                head.Click += (_, _) => Rename(row, head, index);
                var hide = Ui.Button("", "ghost", item.Pick.Hidden ? "Show in the menu" : "Hide from the menu");
                hide.Name = $"Hide_{index}";
                hide.Content = IconView(item.Pick.Hidden ? "eye-off" : "eye", 16);
                hide.Padding = new Thickness(8, 6);
                hide.VerticalAlignment = VerticalAlignment.Center;
                hide.Click += (_, _) => Change(l => l[index] = l[index] with { Hidden = !l[index].Hidden });
                row.Children.Add(Grip(name, index, items.Count, rows, to => Change(l => (l[index], l[to]) = (l[to], l[index]))));
                Grid.SetColumn(head, 1);
                row.Children.Add(head);
                Grid.SetColumn(hide, 2);
                row.Children.Add(hide);
                if (item.CanRemove)
                {
                    var remove = Ui.Button("\u2715", "ghost", "Remove");
                    remove.Name = $"Remove_{index}";
                    remove.Padding = new Thickness(9, 4);
                    remove.VerticalAlignment = VerticalAlignment.Center;
                    remove.Click += (_, _) => Change(l => l.RemoveAt(index));
                    Grid.SetColumn(remove, 3);
                    row.Children.Add(remove);
                }
                rows.Children.Add(row);
            }
            _building = building;
        }
        (_entryRows, _entryHint, _showEntries) = (rows, hint, Show);
        _moveEntry = (from, to) => Change(l => Move(l, from, to));
        return Show;
    }

    private static StackPanel PickView(PickRow item)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Opacity = item.Pick.Hidden ? 0.45 : 1 };
        if (item.Icon() is { } icon)
        {
            icon.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(icon);
        }
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = item.Shown, Foreground = Ui.Text, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 190 });
        if ((item.Note ?? (item.Shown == item.Original ? null : item.Original)) is { } note)
            text.Children.Add(new TextBlock { Text = note, Foreground = Ui.Faint, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 190 });
        row.Children.Add(text);
        return row;
    }

    private static Border SortHint(string text) => new()
    {
        Name = "MenuEntryHint", Child = new TextBlock { Text = text, Foreground = Ui.Faint, FontSize = 12, TextWrapping = TextWrapping.Wrap },
    };

    /// <summary>The fixed entries of a ready-made menu.</summary>
    private void BuildArranged(string name, IReadOnlyList<MenuEntry> all)
    {
        var card = Section("Entries");
        var rows = new StackPanel { Spacing = 4, Name = "MenuPicks" };
        var hint = SortHint("Drag the grips to sort. Click a name to change it, or its eye to hide it.");
        var reset = Ui.Button("Back to the original list", "ghost", "Original order and names, nothing hidden");
        reset.Name = "ResetPicks";
        reset.HorizontalAlignment = HorizontalAlignment.Left;

        List<PickRow> Read()
        {
            var picks = _session.MenuOf(name)?.Items ?? [];
            // A workflow deleted in ShareNot stays in the list until it is removed here: it may come back.
            var rest = all.Where(e => picks.All(p => p.Id != e.Id)).Select(e => new MenuPick(e.Id, e.Name));
            return [.. picks.DistinctBy(p => p.Id).Concat(rest).Select(p => all.FirstOrDefault(e => e.Id == p.Id) is { } entry
                ? new PickRow(p with { Name = entry.Name }, () => Image(entry), false)
                : new PickRow(p, () => null, true, "Not available now"))];
        }
        Avalonia.Controls.Control Image(MenuEntry entry) => new Image
        {
            Source = new Bitmap(new MemoryStream(_session.Catalog.EntryIcon(new ActionFace(entry.Name, entry.Color, entry.Icon.Length == 0 ? null : ActionFaces.IconOf(entry.Icon, entry.Color))))),
            Width = 20, Height = 20,
        };
        void Save(List<MenuPick> picks, string? field)
        {
            var original = picks.Count == all.Count && picks.Zip(all).All(p => p.First.Id == p.Second.Id && p.First is { Hidden: false, Label: null });
            _session.ChangeMenu(name, m => m with { Items = original ? null : picks }, field);
            reset.IsVisible = _session.MenuOf(name)?.Items is not null;
        }
        var show = PickRows(name, rows, hint, Read, Save);
        reset.IsVisible = _session.MenuOf(name)?.Items is not null;
        reset.Click += (_, _) =>
        {
            _session.ChangeMenu(name, m => m with { Items = null });
            reset.IsVisible = false;
            show();
        };
        show();
        card.Children.Add(rows);
        card.Children.Add(hint);
        card.Children.Add(reset);
    }

    /// <summary>Picked projects of an account, with a dropdown to add more.</summary>
    private void BuildProjects(string name, ISettingOptions source)
    {
        var card = Section("Projects", "Without any here, the menu shows all, the ones used today first.");
        var rows = new StackPanel { Spacing = 4, Name = "MenuPicks" };
        var hint = SortHint("Drag the grips to sort. Click a name to change it, or its eye to hide it.");
        var others = new ToggleSwitch { Name = "PickOthers", OnContent = "Then all other projects", OffContent = "Only the projects above" };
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
        IReadOnlyList<MenuPick> Items() => _session.MenuOf(name)?.Items ?? [];

        // The account's current name and colour win over the saved ones.
        List<PickRow> Read() => [.. Items().Select(p =>
        {
            var pick = all.FirstOrDefault(o => Id(o) == p.Id) is { } known ? p with { Name = known.Name, Color = known.Color } : p;
            return new PickRow(pick, () => Color.TryParse(pick.Color, out var color) ? new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(color) } : null, true);
        })];
        void Save(List<MenuPick> picks, string? field)
        {
            _session.ChangeMenu(name, m => m with { Items = picks.Count == 0 ? null : picks, Others = picks.Count > 0 && m.Others }, field);
            Update();
        }
        void Update()
        {
            var items = Items();
            filling = true;
            rows.IsVisible = hint.IsVisible = others.IsVisible = items.Count > 0;
            others.IsChecked = _session.MenuOf(name)?.Others;
            add.ItemsSource = all.Where(o => items.All(i => i.Id != Id(o))).ToList();
            add.SelectedItem = null;
            filling = false;
        }
        var show = PickRows(name, rows, hint, Read, Save);
        add.SelectionChanged += (_, _) =>
        {
            if (_building || filling || add.SelectedItem is not SettingOption option)
                return;
            // Not from inside the selection event: it replaces the list that is being used.
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                Save([.. Items(), new MenuPick(Id(option), option.Name, option.Color)], null);
                show();
            });
        };
        others.IsCheckedChanged += (_, _) =>
        {
            if (!_building && !filling)
                _session.ChangeMenu(name, m => m with { Others = others.IsChecked == true });
        };
        show();
        Update();
        var account = AccountChoices(source, add, options => { all = options; show(); Update(); });
        account.Children.Insert(0, rows);
        account.Children.Insert(1, hint);
        account.Children.Insert(2, others);
        card.Children.Add(account);
    }
}
