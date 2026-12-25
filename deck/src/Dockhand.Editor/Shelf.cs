using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Connect;
using Control = Avalonia.Controls.Control;

namespace Dockhand.Editor;

internal enum DragKind
{
    /// <summary>An action; <see cref="DragItem.Id"/> is its id.</summary>
    Action,

    /// <summary>A menu, by name.</summary>
    Menu,

    /// <summary>A connected app's list that has no menu yet, as <c>app/list</c>.</summary>
    AppList,

    /// <summary>A menu that is made when it is dropped or clicked.</summary>
    NewMenu,

    /// <summary>An entry of the open menu, by its index.</summary>
    Entry,

    /// <summary>Something the screensaver can show; <see cref="DragItem.Id"/> is one of <see cref="SaverTile.Kinds"/>.</summary>
    Saver,
}

/// <summary>What is being dragged, or was clicked in the shelf.</summary>
internal sealed record DragItem(DragKind Kind, string Id, int Index = -1);

/// <summary>
/// The shelf under the deck: every action and menu as a tile that looks like the finished key. Tiles
/// are dragged onto the deck or into an open menu; a click uses one on what is selected.
/// </summary>
internal sealed class Shelf : UserControl
{
    private const double TileHeight = 96, TitleHeight = 20, Picture = 56;

    private readonly EditorSession _session;
    private readonly Action<Control, DragItem> _draggable;
    private readonly Action<DragItem> _picked;

    private readonly Button _actionsTab = Ui.Button("Actions", "tab", "What keys can show and do");
    private readonly Button _menusTab = Ui.Button("Menus", "tab", "Small windows on your screen: a press opens one, a knob turns and chooses");
    private readonly TextBlock _title = new() { FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Ui.Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
    private readonly TextBlock _note = new() { Name = "ShelfNote", FontSize = 12, Foreground = Ui.Amber, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = 2, Name = "ShelfGroups" };
    private readonly ScrollViewer _groups;
    private readonly TextBox _search = new() { Name = "ShelfSearch", PlaceholderText = "Search actions", HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _tiles = new() { Name = "ShelfTiles", Orientation = Orientation.Horizontal, Spacing = 14 };
    private readonly ScrollViewer _scroll;
    private readonly ContentControl _app = new() { VerticalAlignment = VerticalAlignment.Top };

    private readonly Dictionary<string, (object? Source, Bitmap Image)> _pictures = [];
    private string? _pictureStyle;
    private int _rows = 2;

    /// <summary>Also shows the tiles that don't fit the selected control.</summary>
    private bool _all;
    private string? _fits;
    private bool _menus;
    private string _group = "";
    private string? _shown;
    private string? _wasEditing;

    public Shelf(EditorSession session, Action<Control, DragItem> draggable, Action<DragItem> picked)
    {
        (_session, _draggable, _picked) = (session, draggable, picked);
        _actionsTab.Name = "ShelfActions";
        _menusTab.Name = "ShelfMenus";
        _actionsTab.Click += (_, _) => Show(menus: false);
        _menusTab.Click += (_, _) => Show(menus: true);
        _search.TextChanged += (_, _) => Refresh();

        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = 12, Margin = new Thickness(16, 10, 16, 4) };
        Grid.SetColumn(_note, 1);
        Grid.SetColumn(_search, 2);
        head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _actionsTab, _menusTab, _title } });
        head.Children.Add(_note);
        head.Children.Add(_search);
        _groups = new ScrollViewer
        {
            Content = _chips, Margin = new Thickness(16, 0, 16, 4),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        _scroll = new ScrollViewer
        {
            Content = _tiles,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        // Tab reaches the tiles once; the arrow keys go from one to the next.
        KeyboardNavigation.SetTabNavigation(_tiles, KeyboardNavigationMode.Once);
        XYFocus.SetNavigationModes(_tiles, XYFocusNavigationModes.Keyboard);
        // The wheel goes sideways, like the tiles.
        _scroll.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            _scroll.Offset = _scroll.Offset.WithX(Math.Clamp(_scroll.Offset.X - (e.Delta.X + e.Delta.Y) * 90, 0, Math.Max(0, _scroll.Extent.Width - _scroll.Viewport.Width)));
            e.Handled = true;
        }, RoutingStrategies.Tunnel);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(14, 0, 14, 4) };
        Grid.SetColumn(_scroll, 1);
        body.Children.Add(_app);
        body.Children.Add(_scroll);
        Content = new Border
        {
            Background = Ui.Surface, BorderBrush = Ui.LineSoft, BorderThickness = new Thickness(0, 1, 0, 0),
            Child = new StackPanel { Children = { head, _groups, body } },
        };
        SetRows(2);
    }

    /// <summary>Two rows of tiles, or one in a low window, so that the deck keeps its size.</summary>
    public void SetRows(int rows)
    {
        _rows = rows;
        _scroll.Height = TitleHeight + rows * TileHeight + 14;
        foreach (var wrap in _tiles.Children.OfType<StackPanel>().SelectMany(s => s.Children.OfType<WrapPanel>()))
            wrap.Height = rows * TileHeight;
        if (_app.Content is Border card)
            card.Height = TitleHeight + rows * TileHeight - 6;
    }

    private IEnumerable<Button> Tiles => _tiles.Children.OfType<StackPanel>().SelectMany(s => s.Children.OfType<WrapPanel>()).SelectMany(w => w.Children.OfType<Button>());

    /// <summary>Adds tiles under a small title.</summary>
    private void AddSection(string title, IEnumerable<Control> tiles)
    {
        var wrap = new WrapPanel { Orientation = Orientation.Vertical, Height = _rows * TileHeight };
        wrap.Children.AddRange(tiles);
        if (wrap.Children.Count == 0)
            return;
        _tiles.Children.Add(new StackPanel
        {
            Children = { new TextBlock { Text = title, Height = TitleHeight, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Ui.Dim, Margin = new Thickness(8, 0, 0, 0) }, wrap },
        });
    }

    /// <summary>Shows actions or menus. Leaves the menu that is being filled, if any.</summary>
    public void Show(bool menus)
    {
        _menus = menus;
        (_group, _note.Text) = ("", "");
        _scroll.Offset = default;
        if (_session.FillingMenu is not null)
            _session.CloseMenu();
        Refresh();
    }

    /// <summary>Shows one app's or group's tiles: "app:id", a group's name, or "" for all.</summary>
    public void ShowGroup(string group)
    {
        _group = group;
        _scroll.Offset = default;
        Refresh();
    }

    /// <summary>Says something about the last click, e.g. why a tile can't be used.</summary>
    public void Note(string text) => _note.Text = text;

    /// <summary>The names and explanations of <see cref="SaverTile.Kinds"/>.</summary>
    internal static (string Name, string About) SaverText(string? kind) => kind switch
    {
        SaverTile.Clock => ("Clock", "The time."),
        SaverTile.Date => ("Date", "Weekday, day and month."),
        SaverTile.Text => ("Text", "Your own words, with an icon if you like."),
        SaverTile.Picture => ("Picture or GIF", "Fills one key."),
        _ => ("Only the background", "Dockhand doesn't show this on the screensaver."),
    };

    /// <summary>On the screensaver page, only what it can show; no actions, no menus, no search.</summary>
    private void RefreshSaver()
    {
        _actionsTab.IsVisible = _menusTab.IsVisible = _groups.IsVisible = _search.IsVisible = false;
        _title.IsVisible = true;
        _title.Text = "What a key can show";
        if (_shown != "saver")
        {
            (_shown, _note.Text) = ("saver", "");
            FillApp(null);
            _tiles.Children.Clear();
            AddSection("Only these, because anyone can see the deck while the PC is locked.", SaverTile.Kinds.Select(kind =>
                Tile(new DragItem(DragKind.Saver, kind), SaverText(kind).Name, null, SaverText(kind).About, new Bitmap(new MemoryStream(EditorSession.SaverTilePicture(kind))), false, null)));
        }
        Mark();
    }

    public void Refresh()
    {
        if (_session.OnSaver)
        {
            RefreshSaver();
            return;
        }
        _search.IsVisible = true;
        var editing = _session.EditingMenu;
        var filling = _session.FillingMenu;
        if (editing != _wasEditing)
        {
            if (editing is not null)
                _menus = true; // where "back" leads
            (_wasEditing, _group, _note.Text) = (editing, "", "");
        }
        var menus = _menus && filling is null;
        var style = _session.LookKey;
        if (style != _pictureStyle)
        {
            _pictureStyle = style;
            _pictures.Clear();
        }

        _actionsTab.IsVisible = _menusTab.IsVisible = filling is null;
        _actionsTab.Classes.Set("selected", !menus);
        _menusTab.Classes.Set("selected", menus);
        _groups.IsVisible = !menus;
        _search.PlaceholderText = menus ? "Search menus" : "Search actions";
        var extra = _session.OnExtra;
        _title.IsVisible = filling is not null || extra;
        _title.Text = filling is not null ? $"Drag into \u201C{filling}\u201D" : $"for {Inspector.NameOf(_session.Selected)}, {(_session.Row == ControlRow.Double ? "double" : "long")} press";

        var actions = (filling is null ? _session.Catalog.Registry.All : _session.Catalog.ForMenus).ToList();
        var apps = _session.Catalog.ConnectedApps;
        if (_group.StartsWith("app:", StringComparison.Ordinal) && apps.All(a => "app:" + a.Id != _group))
            _group = ""; // removed meanwhile
        var search = (_search.Text ?? "").Trim();
        // What the selected control can't use stays out of the way, until it is asked for.
        var (control, part) = (_session.Selected, _session.ActivePart);
        var fits = menus || filling is not null || _session.EditingMenu is not null || _session.EditingDeckStyle ? "" : extra ? "extra" : $"{control.Type}|{part}";
        if (fits != _fits)
            (_fits, _all) = (fits, false);
        bool Fits(DeckActionRegistration a) => fits.Length == 0 || (extra ? _session.WhyNotExtra(a.Id) is null : _session.WhyNot(a.Id, control, part) is null && (part != KeyPart.Press || !_session.HasScreen(control) || a.CanPress));
        var key = string.Join('\n',
        [
            $"{menus}|{filling}|{_group}|{search}|{style}|{_session.Live}|{fits}|{_all}|{(menus ? "" : string.Join(',', _session.Recent))}",
            .. actions.Select(a => $"{a.Id}|{a.DisplayName}|{a.Group}|{a.Placement}|{a.External?.Icon}|{a.External?.Display}"),
            .. apps.Select(a => $"{a.Id}|{a.Name}|{a.Icon}|{a.Actions.Count}|{_session.IsAppOnline(a.Id)}|{string.Join(',', a.Lists.Select(l => $"{l.Key}:{l.Value.Count}"))}"),
            .. menus ? _session.Menus.Select(m => $"{m}|{DeckMenu.KeyOf(_session.MenuOf(m)!)}") : [],
        ]);
        if (key != _shown)
        {
            _shown = key;
            // Someone using the keyboard stays on the tile they were on.
            var focused = Tiles.FirstOrDefault(t => t.IsFocused)?.Name;
            FillChips(menus, actions, apps);
            FillApp(filling is null && !menus ? apps.FirstOrDefault(a => "app:" + a.Id == _group) : null);
            _tiles.Children.Clear();
            if (menus)
                FillMenus(search, apps);
            else
                FillActions(actions, search, apps, Fits);
            if (focused is not null)
                Tiles.LastOrDefault(t => t.Name == focused)?.Focus();
        }
        Mark();
    }

    private void FillChips(bool menus, List<DeckActionRegistration> actions, IReadOnlyList<ConnectAppFile> apps)
    {
        _chips.Children.Clear();
        if (menus)
            return;
        void Chip(string id, string text, ConnectAppFile? app = null)
        {
            var chip = Ui.Button(text, "tab");
            chip.Name = "Group_" + id;
            chip.Padding = new Thickness(10, 5);
            chip.FontSize = 12.5;
            if (app is not null)
                chip.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Badge(app, 16), new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } } };
            chip.Classes.Set("selected", _group == id);
            chip.Click += (_, _) => ShowGroup(id);
            _chips.Children.Add(chip);
        }
        Chip("", "All");
        foreach (var group in actions.Where(a => a.AppId is null).Select(a => a.Group).OfType<string>().Distinct())
            Chip(group, group);
        var used = apps.Where(a => actions.Any(r => r.AppId == a.Id)).ToList();
        if (used.Count > 0)
            _chips.Children.Add(new Border { Width = 1, Background = Ui.Line, Margin = new Thickness(6) });
        foreach (var app in used)
            Chip("app:" + app.Id, app.Name, app);
    }

    private void FillActions(List<DeckActionRegistration> actions, string search, IReadOnlyList<ConnectAppFile> apps, Func<DeckActionRegistration, bool> fits)
    {
        var names = apps.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
        string GroupOf(DeckActionRegistration a) => a.AppId is { } id ? names.GetValueOrDefault(id)?.Name ?? id : a.Group ?? "Other";
        bool Matches(DeckActionRegistration a) => search.Length > 0
            // A search looks everywhere, whatever group is picked.
            ? new[] { a.DisplayName, a.Description, GroupOf(a) }.Any(t => t?.Contains(search, StringComparison.OrdinalIgnoreCase) == true)
            : _group.Length == 0 || _group == (a.AppId is null ? a.Group : "app:" + a.AppId);
        Button ActionTile(DeckActionRegistration action, bool recent = false)
        {
            var tip = action.Description ?? "";
            if (action.Placement == ActionPlacement.Knob)
                tip += (tip.Length > 0 ? "\n" : "") + "Turning it needs a knob.";
            var tile = Tile(new DragItem(DragKind.Action, action.Id), action.DisplayName, null, tip,
                PictureOf(action.Id, action, () => _session.Catalog.Preview(new Slot { Action = action.Id }, _session.DeckStyle?.WithScene(null))),
                round: action.Placement == ActionPlacement.Knob, action.AppId is { } id ? names.GetValueOrDefault(id) : null);
            if (recent)
                tile.Name = "Recent_" + action.Id;
            return tile;
        }

        var matching = actions.Where(Matches).ToList();
        var shown = matching.Where(a => _all || fits(a)).ToList();
        if (search.Length > 0)
            AddSection("Results", shown.Select(a => ActionTile(a)));
        else
        {
            if (_group.Length == 0)
                AddSection("Recently used", _session.Recent.Select(id => shown.FirstOrDefault(a => a.Id == id)).OfType<DeckActionRegistration>().Select(a => ActionTile(a, recent: true)));
            foreach (var group in shown.GroupBy(GroupOf))
                AddSection(group.Key, group.Select(a => ActionTile(a)));
        }
        if (matching.Count == 0)
            _tiles.Children.Add(new TextBlock { Text = "Nothing matches. Try another word.", Foreground = Ui.Dim, Margin = new Thickness(10, 30) });

        var hidden = matching.Count(a => !fits(a));
        if (hidden == 0)
            return;
        var more = Ui.Button(_all ? "Hide what doesn't fit" : $"Show {hidden} more", "ghost", "Actions that don't fit what is selected. You can still drag them to where they do.");
        more.Name = "ShelfMore";
        more.Foreground = Ui.Amber;
        more.VerticalAlignment = VerticalAlignment.Center;
        more.Click += (_, _) =>
        {
            _all = !_all;
            Refresh();
        };
        _tiles.Children.Add(more);
    }

    private void FillMenus(string search, IReadOnlyList<ConnectAppFile> apps)
    {
        var profile = _session.Document.Profile;
        var tiles = new List<Control>();
        bool Matches(string name) => search.Length == 0 || name.Contains(search, StringComparison.OrdinalIgnoreCase);
        foreach (var name in _session.Menus.Where(Matches))
        {
            var menu = _session.MenuOf(name)!;
            var app = menu.Show == "app" ? apps.FirstOrDefault(a => menu.Source?.StartsWith(a.Id + "/", StringComparison.OrdinalIgnoreCase) == true) : null;
            var count = menu.Entries?.Count ?? 0;
            var about = menu.Show == DeckMenu.Own ? count == 1 ? "1 entry" : $"{count} entries"
                : app is not null ? $"from {app.Name}"
                : _session.Catalog.MenuKinds.FirstOrDefault(k => k.Id == menu.Show)?.Name ?? menu.Show;
            tiles.Add(Tile(new DragItem(DragKind.Menu, name), name, about + "\nEdit", "Click to edit this menu. Drag it onto a key, button or knob: a press then opens it.",
                PictureOf("menu " + name, DeckMenu.KeyOf(menu), () => _session.Catalog.Preview(new Slot { Menu = name }, _session.DeckStyle?.WithScene(null), profile)), false, app));
        }
        foreach (var (source, name, app) in _session.UnusedAppLists.Where(l => Matches(l.Name)))
        {
            var menu = new DeckMenu { Show = "app", Source = source };
            var stand = new Profile { Menus = new(StringComparer.OrdinalIgnoreCase) { [name] = menu } };
            tiles.Add(Tile(new DragItem(DragKind.AppList, source), name, $"from {app.Name}\nReady to use", $"A list that {app.Name} fills. Drag it onto a key, button or knob, or click to set it up.",
                PictureOf("list " + source, name, () => _session.Catalog.Preview(new Slot { Menu = name }, _session.DeckStyle?.WithScene(null), stand)), false, app));
        }
        var plus = new Border
        {
            Width = Picture, Height = Picture, CornerRadius = new CornerRadius(10), Background = Ui.Raised,
            Child = new TextBlock { Text = "+", FontSize = 26, FontWeight = FontWeight.Light, Foreground = Ui.Dim, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        tiles.Add(Tile(new DragItem(DragKind.NewMenu, ""), "New menu", null, "Click to make one, or drag this onto the key, button or knob that should open it.", plus, null));
        AddSection("Click one to edit it, or drag it onto what should open it", tiles);
    }

    private Button Tile(DragItem item, string name, string? about, string tip, Bitmap picture, bool round, ConnectAppFile? app)
    {
        var image = new Border
        {
            Width = Picture, Height = Picture, CornerRadius = new CornerRadius(round ? Picture / 2 : 10), ClipToBounds = true,
            Child = new Image { Source = picture, Stretch = Stretch.UniformToFill },
        };
        return Tile(item, name, about, tip, image, app);
    }

    private Button Tile(DragItem item, string name, string? about, string tip, Control picture, ConnectAppFile? app)
    {
        var online = app is null || _session.IsAppOnline(app.Id);
        if (app is not null && !online)
            tip += (tip.Length > 0 ? "\n" : "") + (app.Launch is { Length: > 0 } ? $"{app.Name} isn't running. It starts when you press one of its keys." : $"{app.Name} isn't running.");
        picture.Opacity = online ? 1 : 0.35;
        var stack = new Panel { Width = Picture + 10, Height = Picture + 6, HorizontalAlignment = HorizontalAlignment.Center };
        var ring = new Border
        {
            Width = Picture + 6, Height = Picture + 6, BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent,
            CornerRadius = new CornerRadius(picture is Border { CornerRadius.TopLeft: > 20 } ? Picture : 13), Name = "Ring", Child = picture,
        };
        stack.Children.Add(ring);
        if (app is not null)
        {
            var badge = Badge(app, 20);
            (badge.HorizontalAlignment, badge.VerticalAlignment) = (HorizontalAlignment.Right, VerticalAlignment.Bottom);
            stack.Children.Add(badge);
        }
        if (!online)
        {
            stack.Children.Add(new Border
            {
                Name = "Offline", Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = Ui.Raised, BorderBrush = Ui.Line, BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Child = FormPanel.IconView("unplug", 11),
            });
        }
        var lines = (about ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var text = new StackPanel { Spacing = 0 };
        text.Children.Add(new TextBlock
        {
            Text = name, FontSize = 11.5, LineHeight = 14, TextAlignment = TextAlignment.Center, Foreground = Ui.Dim, MaxLines = lines.Length == 0 ? 2 : 1,
            TextWrapping = lines.Length == 0 ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (lines.Length > 0)
            text.Children.Add(new TextBlock { Text = string.Join(" \u00B7 ", lines), FontSize = 11, LineHeight = 13, TextAlignment = TextAlignment.Center, Foreground = Ui.Faint, TextTrimming = TextTrimming.CharacterEllipsis });
        var tile = Ui.Button("", "ghost", tip.Length > 0 ? tip : null);
        tile.Content = new StackPanel { Spacing = 2, Children = { stack, text } };
        tile.Name = $"Tile_{item.Kind}_{item.Id}";
        tile.Tag = item;
        tile.Width = lines.Length > 0 || item.Kind == DragKind.NewMenu ? 124 : 88;
        tile.Height = TileHeight;
        tile.Padding = new Thickness(3, 2, 3, 0);
        tile.VerticalContentAlignment = VerticalAlignment.Top;
        tile.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Avalonia.Automation.AutomationProperties.SetName(tile, name);
        tile.Click += (_, _) =>
        {
            _note.Text = "";
            _picked(item);
        };
        _draggable(tile, item);
        return tile;
    }

    /// <summary>Rings the tiles the selected control uses, and fades those that don't fit it.</summary>
    private void Mark()
    {
        var slot = _session.EditingMenu is null && !_session.EditingDeckStyle ? _session.SelectedSlot : null;
        var control = _session.Selected;
        var (part, apart) = (_session.ActivePart, slot is not null && !_session.IsLinked(control));
        var shown = apart && part == KeyPart.Picture ? _session.Catalog.Registry.DisplayOf(slot!)?.Action ?? slot!.Action : null;
        var extra = _session.OnExtra;
        if (extra)
            slot = _session.ExtraOf(control, _session.Row) is { } press ? new Slot { Action = press.Action, Menu = press.Menu } : null;
        if (extra)
            shown = null;
        var pressed = slot?.Menu is not null && _session.HasScreen(control) ? null : slot?.Action;
        foreach (var tile in Tiles)
        {
            var item = (DragItem)tile.Tag!;
            var on = item.Kind switch
            {
                DragKind.Action => item.Id == (shown ?? pressed),
                DragKind.Menu => shown is null && string.Equals(slot?.Menu, item.Id, StringComparison.OrdinalIgnoreCase),
                DragKind.Saver => !_session.EditingDeckStyle && _session.TileOf(control)?.Show == item.Id,
                _ => false,
            };
            tile.Classes.Set("current", on);
            var ring = ((Panel)((StackPanel)tile.Content!).Children[0]).Children.OfType<Border>().First();
            ring.BorderBrush = on ? Ui.Amber : Brushes.Transparent;
            tile.Opacity = item.Kind == DragKind.Action && _session.FillingMenu is null && (extra ? _session.WhyNotExtra(item.Id) : _session.WhyNot(item.Id, control, part)) is not null ? 0.45 : 1;
        }
    }

    private void FillApp(ConnectAppFile? app)
    {
        _app.Content = null;
        if (app is null)
            return;
        var online = _session.IsAppOnline(app.Id);
        var running = _session.AppsOnline is not null;
        var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        status.Children.Add(new Avalonia.Controls.Shapes.Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center, Fill = running && online ? Ui.Ok : Ui.Faint });
        status.Children.Add(new TextBlock { Name = "AppStatus", Text = !running ? "Dockhand isn't running" : online ? "Connected" : "Not running", Foreground = Ui.Dim, FontSize = 12 });
        var remove = Ui.Button("Remove app", "ghost", running ? "Takes its permission away. Its keys stay where they are and show \u201CRemoved\u201D." : "Start Dockhand to remove an app");
        remove.Name = "RemoveApp";
        remove.Foreground = Ui.Error;
        remove.IsEnabled = running;
        remove.Padding = new Thickness(8, 4);
        remove.Margin = new Thickness(-8, 0, 0, 0);
        var armed = false;
        remove.Click += async (_, _) =>
        {
            if (!armed)
            {
                armed = true; // a second click confirms
                remove.Content = "Click again to remove";
                return;
            }
            remove.IsEnabled = false;
            if (await _session.RevokeAppAsync(app.Id))
                await Task.Delay(1100); // the list of apps is read at most once a second
            else
                Note($"{app.Name} could not be removed.");
            await _session.RefreshAppsAsync();
            Refresh();
        };
        _app.Content = new Border
        {
            Width = 172, Height = TitleHeight + _rows * TileHeight - 6, Margin = new Thickness(0, 2, 12, 0), Padding = new Thickness(14, 10), CornerRadius = new CornerRadius(12),
            Background = Ui.Card, BorderBrush = Ui.LineSoft, BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    Badge(app, 36),
                    new TextBlock { Text = app.Name, FontWeight = FontWeight.SemiBold, Foreground = Ui.Text, TextTrimming = TextTrimming.CharacterEllipsis },
                    status,
                    new TextBlock { Text = app.Actions.Count == 1 ? "1 action" : $"{app.Actions.Count} actions", Foreground = Ui.Faint, FontSize = 12 },
                    remove,
                },
            },
        };
    }

    /// <summary>An app's icon in a small square, or its initials.</summary>
    internal static Border Badge(ConnectAppFile app, double size)
    {
        var icon = app.Icon is { Length: > 0 } name ? FormPanel.IconView(name, size * 0.62) : null;
        var words = app.Name.Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries);
        var initials = string.Concat(words.Take(2).Select(w => char.ToUpperInvariant(w[0])));
        return new Border
        {
            Name = "AppBadge", Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.3), HorizontalAlignment = HorizontalAlignment.Left,
            Background = Ui.Raised, BorderBrush = Brush.Parse("#3A465E"), BorderThickness = new Thickness(1),
            Child = icon ?? new TextBlock { Text = initials.Length > 0 ? initials : "?", FontSize = size * 0.42, FontWeight = FontWeight.Bold, Foreground = Ui.Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
    }

    private Bitmap PictureOf(string id, object source, Func<byte[]> draw)
    {
        if (_pictures.TryGetValue(id, out var known) && (ReferenceEquals(known.Source, source) || (source is string && source.Equals(known.Source))))
            return known.Image;
        var image = new Bitmap(new MemoryStream(draw()));
        _pictures[id] = (source, image);
        return image;
    }
}
