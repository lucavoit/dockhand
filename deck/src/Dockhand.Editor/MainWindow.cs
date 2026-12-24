using Dockhand.Core.Configuration;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Dockhand.Core.Actions;
using Avalonia.Controls.Shapes;
using Avalonia.LogicalTree;
using DeckControl = Dockhand.Device.Control;

namespace Dockhand.Editor;

/// <summary>
/// The editor: a virtual deck on the left (click to select, or to press in test mode) and the
/// selected control's action and settings on the right. Every change is saved to profile.json
/// within half a second, and the running deck applies it live.
/// </summary>
public sealed partial class MainWindow : Window
{
    internal static IBrush Accent => Ui.Amber;
    internal static IBrush Dim => Ui.Dim;
    internal static IBrush Faint => Ui.Faint;
    internal static IBrush Ok => Ui.Ok;
    internal static IBrush Warn => Ui.Error;

    private static readonly IBrush EmptyMark = Brush.Parse("#2E3748").ToImmutable();

    private readonly EditorSession _session;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _sceneTimer = new() { Interval = TimeSpan.FromMilliseconds(125) };
    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly StackPanel _pageTabs = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _deckButton = Ui.Button("", "tab", "Brightness, the look of all keys, and trying them out");
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5, Foreground = Ui.Dim };
    private readonly Button _saverTab = Ui.Button("", "tab", "What the deck shows when nobody uses it, or while Windows is locked");
    private readonly List<Control> _unused = [];
    private readonly Ellipse _statusDot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _startButton = Ui.Button("Start", "primary", "Start Dockhand in the background");
    private readonly TextBlock _saved = new() { Foreground = Ui.Faint, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _hint = new() { Foreground = Ui.Faint, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 10, 0, 0), MaxWidth = 560 };
    private IReadOnlyList<string> _shownTabs = [];
    private readonly List<(DeckControl Control, Border Frame)> _controls = [];
    private readonly Image[] _keyImages;
    private readonly TextBlock[] _emptyMarks;
    private readonly byte[]?[] _shownKeyImages;
    private readonly TextBlock[] _buttonLabels;
    private readonly TextBlock[] _knobLabels;
    private readonly Inspector _inspector;
    private readonly ContentControl _deviceHost = new();
    private Control? _ajazzDevice;
    private List<(DeckControl Control, Border Frame)> _ajazzControls = [];
    private TextBlock[] _padKeyLabels = [];
    private TextBlock[] _padKnobLabels = [];
    private string? _shownShape;
    private readonly Canvas _dragLayer = new() { IsHitTestVisible = false };
    private DeckControl? _pressed;
    private Point _pressedAt;
    private DeckControl? _dropTarget;
    private Control? _ghost;
    private readonly Button _undo = IconButton("undo-2", "Undo (Ctrl+Z)");
    private readonly Button _redo = IconButton("redo-2", "Redo (Ctrl+Y)");
    private readonly Shelf _shelf;
    private bool _byKeyboard;
    private int _pollCount;

    public MainWindow(EditorSession session)
    {
        _session = session;
        Title = "Dockhand";
        Width = 1180;
        Height = 860;
        MinWidth = 980;
        MinHeight = 620;
        Background = Ui.Bg;
        _startButton.IsVisible = false;
        _startButton.Padding = new Thickness(10, 3);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (typeof(MainWindow).Assembly.GetManifestResourceStream("dockhand.png") is { } icon)
            Icon = new WindowIcon(icon);

        _keyImages = new Image[session.Keys];
        _emptyMarks = new TextBlock[session.Keys];
        _shownKeyImages = new byte[]?[session.Keys];
        _buttonLabels = new TextBlock[session.Buttons];
        _knobLabels = new TextBlock[session.Knobs];
        _inspector = new Inspector(session, MakeDraggable);
        _shelf = new Shelf(session, MakeDraggable, Pick) { Name = "Shelf" };
        _edgeScroll.Tick += (_, _) => ScrollAtEdge();

        // The sidebar runs down the whole window: a key's settings need the height more than the shelf needs the width.
        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("*,400"), RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        var header = BuildHeader();
        Grid.SetColumnSpan(header, 2);
        root.Children.Add(header);
        var deck = BuildDeck();
        Grid.SetRow(deck, 1);
        root.Children.Add(deck);
        Grid.SetRow(_shelf, 2);
        root.Children.Add(_shelf);
        var inspectorHost = new Border { Background = Ui.Surface, Child = _inspector, BorderBrush = Ui.LineSoft, BorderThickness = new Thickness(1, 0, 0, 0) };
        Grid.SetColumn(inspectorHost, 1);
        Grid.SetRow(inspectorHost, 1);
        Grid.SetRowSpan(inspectorHost, 2);
        root.Children.Add(inspectorHost);
        SizeChanged += (_, e) => _shelf.SetRows(e.NewSize.Height < 760 ? 1 : 2);
        _root = root;
        _layers = new Panel { Children = { root, _dragLayer, _notice } };
        Content = _layers;
        KeyDown += OnShortcut;

        session.Changed += OnSessionChanged;
        session.Notice += ShowNotice;
        _noticeTimer.Tick += (_, _) => HideNotice();
        session.Saved += () => _saved.Text = $"Saved {DateTime.Now:HH:mm:ss}";
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            try
            {
                _session.SaveIfDirty();
            }
            catch (Exception ex)
            {
                _saved.Text = "Not saved: " + ex.Message;
            }
        };
        _sceneTimer.Tick += (_, _) => DrawScene();
        _pollTimer.Tick += async (_, _) =>
        {
            if (++_pollCount % 4 == 0)
                _session.ReloadIfChangedOnDisk();
            await _session.PollAsync();
            if (_pollCount % 8 == 1)
                await _session.RefreshAppsAsync();
        };

        Refresh();
        _inspector.Rebuild();
        Opened += (_, _) =>
        {
            _pollTimer.Start();
            if (_session.IsFirstRun)
                ShowWizard();
        };
        Closing += (_, _) =>
        {
            _pollTimer.Stop();
            _sceneTimer.Stop();
            _edgeScroll.Stop();
            _noticeTimer.Stop();
            _session.SaveIfDirty();
            if (_wizard is not null)
                _session.EndFirstRun(); // shown is shown
        };
    }

    private readonly Grid _root;
    private readonly Panel _layers;
    private Wizard? _wizard;

    /// <summary>Opens the getting-started wizard over the editor, which waits underneath.</summary>
    internal void ShowWizard()
    {
        if (_wizard is not null)
            return;
        var wizard = _wizard = new Wizard(_session, _session.IsFirstRun, StartDockhand);
        wizard.Closed += () =>
        {
            _layers.Children.Remove(wizard);
            _wizard = null;
            _root.IsEnabled = true;
            _session.EndFirstRun();
            if (wizard.ResultPage is { } page)
                _session.SelectPage(page);
            _inspector.Rebuild();
        };
        _root.IsEnabled = false;
        _layers.Children.Add(wizard);
    }

    internal Border FrameOf(DeckControl control) => _controls.First(c => c.Control == control).Frame;

    internal bool TestMode => _session.TryKeys;

    private void OnSessionChanged()
    {
        if (_session.Document.Dirty)
        {
            _saveTimer.Stop();
            _saveTimer.Start();
            _saved.Text = "Saving…";
        }
        if (_noticeEdit != _session.Document.Edits)
            HideNotice(); // its Undo would take back something else now
        Refresh();
        _inspector.RebuildIfSelectionChanged();
    }

    // ---- a short message at the bottom, with Undo ----

    private readonly Border _notice = new()
    {
        Name = "Notice", IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 22),
        Background = Ui.Raised, BorderBrush = Brush.Parse("#3A465F"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 7, 8, 7),
        BoxShadow = BoxShadows.Parse("0 10 30 0 #A0000000"),
    };
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(7) };
    private int _noticeEdit;

    private void ShowNotice(string text, bool undo)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, MinHeight = 30, Children = { new TextBlock { Name = "NoticeText", Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, undo ? 0 : 8, 0) } } };
        if (undo)
        {
            var back = Ui.Link("Undo", "NoticeUndo");
            back.Click += (_, _) => _session.Undo();
            row.Children.Add(back);
        }
        _notice.Child = row;
        _notice.IsVisible = true;
        _noticeEdit = _session.Document.Edits;
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    private void HideNotice()
    {
        _noticeTimer.Stop();
        _notice.IsVisible = false;
    }

    // ---- header ----

    private Control BuildHeader()
    {
        Control title;
        if (typeof(MainWindow).Assembly.GetManifestResourceStream("dockhand-logo.png") is { } logo)
            title = new Image { Source = new Bitmap(logo), Height = 24, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        else
            title = new TextBlock { Text = "Dockhand", FontSize = 18, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };

        var add = Ui.Button("+", "ghost", "Add a page");
        add.Padding = new Thickness(10, 4);
        add.Click += (_, _) => _session.AddPage();
        var addPad = Ui.Button("+ Pad", "ghost", "Add a pad: another keyboard, macro pad or set of knobs, with a grid of its own");
        addPad.Name = "AddPad";
        addPad.Padding = new Thickness(10, 4);
        addPad.Click += (_, _) => _session.AddPad();
        var tabs = new Border
        {
            Background = Ui.Surface, BorderBrush = Ui.LineSoft, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(4),
            Child = _pageTabs, VerticalAlignment = VerticalAlignment.Center,
        };
        var pageBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(28, 0, 0, 0) };
        var scroll = new ScrollViewer { Content = tabs, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, MaxWidth = 420 };
        pageBar.Children.Add(scroll);
        pageBar.Children.Add(add);
        pageBar.Children.Add(addPad);
        _saverTab.Name = "SaverTab";
        _saverTab.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { FormPanel.IconView("moon", 14)!, new TextBlock { Text = "Screensaver", VerticalAlignment = VerticalAlignment.Center } } };
        _saverTab.Padding = new Thickness(12, 5);
        _saverTab.VerticalAlignment = VerticalAlignment.Center;
        _saverTab.Click += (_, _) => _session.SelectSaver();
        pageBar.Children.Add(new Border { Width = 1, Height = 20, Background = Ui.Line, Margin = new Thickness(4, 0), VerticalAlignment = VerticalAlignment.Center });
        pageBar.Children.Add(_saverTab);
        _undo.Click += (_, _) => _session.Undo();
        _redo.Click += (_, _) => _session.Redo();
        pageBar.Children.Add(_undo);
        pageBar.Children.Add(_redo);

        _startButton.Click += (_, _) => StartDockhand();
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        statusRow.Children.Add(_statusDot);
        statusRow.Children.Add(_status);
        statusRow.Children.Add(_startButton);
        var status = new Border
        {
            Background = Ui.Surface, BorderBrush = Ui.LineSoft, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(999), Padding = new Thickness(12, 5), Child = statusRow, VerticalAlignment = VerticalAlignment.Center,
        };

        _deckButton.Name = "DeckButton";
        _deckButton.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { FormPanel.IconView("sliders-horizontal", 15)!, new TextBlock { Text = "Deck", VerticalAlignment = VerticalAlignment.Center } } };
        _deckButton.Click += (_, _) =>
        {
            if (_session.EditingDeckStyle)
                _session.CloseDeckStyle();
            else
                _session.EditDeckStyle();
        };

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(status);
        var settings = IconButton("settings", "Settings: on-screen deck, phone remote, backups");
        settings.Click += async (_, _) =>
        {
            await new SettingsWindow(_session).ShowDialog(this);
            _inspector.Rebuild();
        };
        var help = IconButton("circle-question-mark", "Getting started");
        help.Name = "HelpButton";
        help.Click += (_, _) => ShowWizard();
        right.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _deckButton, settings, help } });

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), Margin = new Thickness(22, 12, 18, 12) };
        grid.Children.Add(title);
        Grid.SetColumn(pageBar, 1);
        grid.Children.Add(pageBar);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        // The tabs get the room that is left, and scroll in it, so that nothing is pushed out of the window.
        grid.LayoutUpdated += (_, _) =>
        {
            var others = title.DesiredSize.Width + pageBar.DesiredSize.Width - scroll.DesiredSize.Width + right.DesiredSize.Width + 12;
            var room = Math.Max(140, Math.Floor(grid.Bounds.Width - others));
            if (grid.Bounds.Width > 0 && Math.Abs(scroll.MaxWidth - room) >= 1)
                scroll.MaxWidth = room;
        };
        return new Border { Child = grid, Background = Ui.Surface, BorderBrush = Ui.LineSoft, BorderThickness = new Thickness(0, 0, 0, 1) };
    }

    private static Button IconButton(string icon, string tip)
    {
        var button = Ui.Button("", "ghost", tip);
        button.Content = FormPanel.IconView(icon, 16);
        button.Padding = new Thickness(8, 6);
        return button;
    }

    internal static Button SmallButton(string text, string? tip = null) => Ui.Button(text, "ghost", tip);

    private void RefreshTabs()
    {
        var pages = _session.Document.Pages;
        Core.Configuration.Page? PageOf(string page) => _session.Document.Profile.Pages.GetValueOrDefault(page);
        var shown = pages.Select(p => $"{p}\u0001{PageOf(p)?.Icon}\u0001{PageOf(p)?.Color}").ToList();
        if (!_shownTabs.SequenceEqual(shown))
        {
            _shownTabs = shown;
            _pageTabs.Children.Clear();
            foreach (var page in pages)
            {
                var home = new ContentControl { Content = FormPanel.IconView("house", 13), Tag = "home", VerticalAlignment = VerticalAlignment.Center };
                var tab = Ui.Button("", "tab", "Right-click for what you can do with this page");
                var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { home } };
                if (PageOf(page) is { Pad: null } look && (look.Icon ?? look.Color) is { Length: > 0 })
                {
                    var color = Color.TryParse(look.Color, out var own) ? new SolidColorBrush(own) : null;
                    label.Children.Add(new ContentControl
                    {
                        Name = "PageIcon", VerticalAlignment = VerticalAlignment.Center,
                        Content = look.Icon is { Length: > 0 } icon ? FormPanel.IconView(icon, 14, color)
                            : new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = color },
                    });
                }
                label.Children.Add(new TextBlock { Text = (PageOf(page)?.Pad is null ? "" : "\u2328 ") + page, VerticalAlignment = VerticalAlignment.Center });
                tab.Content = label;
                tab.Padding = new Thickness(12, 5);
                tab.Tag = page;
                Avalonia.Automation.AutomationProperties.SetName(tab, page);
                var more = Ui.Button("", "tab", "Rename, icon and color, home page, apps, delete");
                more.Name = "PageMenu";
                more.Content = FormPanel.IconView("chevron-down", 14);
                more.Padding = new Thickness(6, 5);
                more.VerticalAlignment = VerticalAlignment.Stretch;
                Avalonia.Automation.AutomationProperties.SetName(more, $"What you can do with {page}");
                more.Click += (_, _) => PageMenu(tab).ShowAt(tab);
                tab.Click += (_, _) => _session.SelectPage(page);
                tab.ContextRequested += (_, e) =>
                {
                    e.Handled = true;
                    _session.SelectPage(page); // what the menu does happens to the page in view
                    PageMenu(tab).ShowAt(tab, showAtPointer: true);
                };
                _pageTabs.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { tab, more } });
            }
        }
        _saverTab.Classes.Set("selected", _session.OnSaver);
        foreach (var pair in _pageTabs.Children.OfType<StackPanel>())
        {
            var (tab, more) = ((Button)pair.Children[0], (Button)pair.Children[1]);
            var selected = !_session.OnSaver && string.Equals((string?)tab.Tag, _session.Page, StringComparison.OrdinalIgnoreCase);
            if (selected && !tab.Classes.Contains("selected"))
                Dispatcher.UIThread.Post(() => pair.BringIntoView());
            tab.Classes.Set("selected", selected);
            more.Classes.Set("selected", selected);
            more.IsVisible = selected;
            // One shape for the two while the arrow is there.
            (tab.CornerRadius, more.CornerRadius) = (selected ? new CornerRadius(8, 0, 0, 8) : new CornerRadius(8), new CornerRadius(0, 8, 8, 0));
            ((StackPanel)tab.Content!).Children[0].IsVisible = pages.Count > 1 && string.Equals((string?)tab.Tag, _session.HomePage, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>What can be done with a page; opens on a right-click on its tab.</summary>
    internal MenuFlyout PageMenu(Button tab)
    {
        MenuItem Item(string text, bool enabled, Action run)
        {
            var item = new MenuItem { Header = text, IsEnabled = enabled };
            item.Click += (_, _) => run();
            return item;
        }
        // The menu has to be closed before something else can open in its place.
        void Then(Func<Flyout> flyout) => Dispatcher.UIThread.Post(() => flyout().ShowAt(tab));
        var isHome = string.Equals(_session.Page, _session.HomePage, StringComparison.OrdinalIgnoreCase);
        var pad = _session.OnPad;
        var delete = Item(pad ? "Delete pad" : "Delete page", _session.Document.Pages.Count > 1, _session.DeletePage); // Undo brings it back
        delete.Foreground = Ui.Error;
        var menu = new MenuFlyout();
        menu.Items.Add(Item("Rename\u2026", true, () => Then(RenameFlyout)));
        if (pad)
        {
            menu.Items.Add(Item("Shape\u2026", true, () => Then(PadShapeFlyout)));
        }
        else
        {
            menu.Items.Add(Item("Icon and color\u2026", true, () => Then(PageLookFlyout)));
            menu.Items.Add(Item(isHome ? "This is the home page" : "Make this the home page", !isHome, _session.SetHomePage));
            menu.Items.Add(Item("Show for apps\u2026", true, () => Then(PageAppsFlyout)));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(delete);
        return menu;
    }

    /// <summary>Rows, columns and knobs of the pad in view.</summary>
    internal Flyout PadShapeFlyout()
    {
        var shape = _session.PadShape ?? new PadShape();
        NumericUpDown Box(string name, int value, int max, int min) => new() { Name = name, Value = value, Minimum = min, Maximum = max, Increment = 1, FormatString = "0", Width = 120 };
        var rows = Box("PadRows", shape.Rows, PadShape.MaxSide, 1);
        var columns = Box("PadColumns", shape.Columns, PadShape.MaxSide, 1);
        var knobs = Box("PadKnobs", shape.Knobs, PadShape.MaxKnobs, 0);
        void Apply() => _session.SetPadShape((int)(rows.Value ?? 1), (int)(columns.Value ?? 1), (int)(knobs.Value ?? 0));
        foreach (var box in new[] { rows, columns, knobs })
            box.ValueChanged += (_, _) => Apply();
        return new Flyout
        {
            Content = new StackPanel
            {
                Spacing = 10, Margin = new Thickness(4),
                Children =
                {
                    Ui.Label("Rows"), rows, Ui.Label("Keys per row"), columns, Ui.Label("Knobs"), knobs,
                    new TextBlock { Text = "Keys that no longer fit are dropped. Undo brings them back.", Foreground = Ui.Faint, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 220 },
                },
            },
        };
    }

    internal Flyout RenameFlyout()
    {
        var box = new TextBox { Width = 220, Text = _session.Page, Name = "PageName" };
        var rename = Ui.Button("Rename", "primary");
        var error = new TextBlock { Foreground = Ui.Error, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 220, IsVisible = false };
        var flyout = new Flyout { Content = new StackPanel { Spacing = 10, Margin = new Thickness(4), Children = { Ui.Label("Page name"), box, error, rename } } };
        void Apply()
        {
            try
            {
                _session.RenamePage(box.Text ?? "");
                flyout.Hide();
            }
            catch (InvalidOperationException ex)
            {
                error.Text = ex.Message;
                error.IsVisible = true;
            }
        }
        rename.Click += (_, _) => Apply();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Apply(); };
        flyout.Opened += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        return flyout;
    }

    /// <summary>The icon and color of the page in view.</summary>
    internal Flyout PageLookFlyout() => new() { Content = new PageLookPanel(_session, _session.Page) };

    /// <summary>The programs that bring the page up when they come to the front.</summary>
    internal Flyout PageAppsFlyout()
    {
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(4) };
        panel.Children.Add(Ui.Label("Show while in front"));
        var apps = new WrapPanel { MaxWidth = 240 };
        var pick = new ComboBox { Width = 220, PlaceholderText = "Add an open app…", Name = "PageAppPicker" };
        var typed = new TextBox { Width = 220, PlaceholderText = "or type it: Code.exe", Name = "PageAppName" };
        panel.Children.Add(apps);
        panel.Children.Add(pick);
        panel.Children.Add(typed);
        panel.Children.Add(new TextBlock
        {
            Text = "The deck switches to this page when one of these apps comes to the front, and back when you leave it.",
            Foreground = Ui.Faint, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 220,
        });
        void ShowApps()
        {
            apps.Children.Clear();
            foreach (var app in _session.PageApps)
            {
                var chip = Ui.Button(app + "  ✕", "ghost", "Remove");
                chip.Margin = new Thickness(0, 0, 6, 6);
                chip.Click += (_, _) =>
                {
                    _session.SetPageApps(_session.PageApps.Where(a => a != app));
                    ShowApps();
                };
                apps.Children.Add(chip);
            }
            apps.IsVisible = apps.Children.Count > 0;
            pick.ItemsSource = EditorSession.OpenPrograms().Except(_session.PageApps, StringComparer.OrdinalIgnoreCase).ToList();
            pick.SelectedItem = null;
        }
        void AddApp(string? app)
        {
            if (string.IsNullOrWhiteSpace(app))
                return;
            _session.SetPageApps(_session.PageApps.Append(app));
            ShowApps();
        }
        pick.SelectionChanged += (_, _) => AddApp(pick.SelectedItem as string);
        typed.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            AddApp(typed.Text);
            typed.Text = "";
        };
        ShowApps();
        return new Flyout { Content = panel };
    }

    private static void StartDockhand()
    {
        if (Environment.ProcessPath is { } exe)
            Process.Start(new ProcessStartInfo(exe, "start") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
    }

    // ---- deck ----

    private Control BuildDeck()
    {
        const double key = 112, gap = 16;
        var keys = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(string.Join(',', Enumerable.Repeat("Auto", 3))),
            RowDefinitions = new RowDefinitions(string.Join(',', Enumerable.Repeat("Auto", (_session.Keys + 2) / 3))),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        for (var i = 0; i < _session.Keys; i++)
        {
            var image = new Image { Width = key, Height = key, Stretch = Stretch.UniformToFill };
            _keyImages[i] = image;
            var plus = new TextBlock { Text = "+", FontSize = 30, FontWeight = FontWeight.Light, Foreground = EmptyMark, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            _emptyMarks[i] = plus;
            var layers = new Grid();
            layers.Children.Add(image);
            layers.Children.Add(plus);
            layers.PointerEntered += (_, _) => RefreshMarks();
            layers.PointerExited += (_, _) => RefreshMarks();
            var clip = new Border { CornerRadius = new CornerRadius(12), ClipToBounds = true, Child = layers };
            var frame = Selectable(DeckControl.Key(i), clip, new CornerRadius(16), new Thickness(gap / 2));
            Grid.SetColumn(frame, i % 3);
            Grid.SetRow(frame, i / 3);
            keys.Children.Add(frame);
        }

        var buttons = new UniformGrid { Columns = 3, Margin = new Thickness(0, 14, 0, 0), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Width = 3 * (key + gap) };
        for (var i = 0; i < _session.Buttons; i++)
        {
            var label = new TextBlock { FontSize = 12, FontWeight = FontWeight.Medium, Foreground = Ui.Dim, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 100 };
            _buttonLabels[i] = label;
            var cap = new Border
            {
                Width = 48, Height = 48, CornerRadius = new CornerRadius(24),
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Color.Parse("#151A26"), 0), new GradientStop(Color.Parse("#0C0F17"), 1) },
                },
                BorderBrush = Brush.Parse("#232B3B"), BorderThickness = new Thickness(1),
            };
            var buttonFrame = Selectable(DeckControl.Button(i), cap, new CornerRadius(29), new Thickness(0));
            buttonFrame.HorizontalAlignment = HorizontalAlignment.Center;
            buttons.Children.Add(new StackPanel { Spacing = 6, Children = { buttonFrame, label } });
        }

        // Like the real AKP03: a big knob beside the keys, two small ones level with the buttons.
        var smallKnobs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(14, 14, 0, 0) };
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        for (var i = 0; i < _session.Knobs; i++)
        {
            var knob = DeckControl.Knob(i);
            var place = DeckLayout.Knob(i);
            var size = place.Wide ? 150 : 60;
            var dial = new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size / 2.0),
                Background = new RadialGradientBrush
                {
                    Center = new RelativePoint(0.5, 0.3, RelativeUnit.Relative),
                    GradientOrigin = new RelativePoint(0.5, 0.3, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Color.Parse("#2C3446"), 0), new GradientStop(Color.Parse("#161B27"), 1) },
                },
                BorderBrush = Brush.Parse("#2A3345"), BorderThickness = new Thickness(1.5),
                BoxShadow = BoxShadows.Parse("0 6 14 0 #80000000"),
                // Pointer notch, like the brand mark's knob.
                Child = new Border
                {
                    Width = 4, Height = 14, CornerRadius = new CornerRadius(2), Background = Brush.Parse("#5B6579"),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 9, 0, 0),
                },
            };
            var label = new TextBlock { FontSize = 12, FontWeight = FontWeight.Medium, Foreground = Ui.Dim, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = place.Wide ? 180 : 88 };
            _knobLabels[i] = label;
            var left = TurnButton("⟲", knob, -1);
            var right = TurnButton("⟳", knob, +1);
            var turns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            turns.Children.Add(left);
            turns.Children.Add(right);
            var column = new StackPanel { Spacing = 6, Width = place.Wide ? 192 : 96, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var dialFrame = Selectable(knob, dial, new CornerRadius(size / 2.0 + 5), new Thickness(0));
            dialFrame.HorizontalAlignment = HorizontalAlignment.Center;
            column.Children.Add(dialFrame);
            column.Children.Add(label);
            column.Children.Add(turns);
            if (place.Wide)
            {
                column.Margin = new Thickness(14, 0, 0, 0);
                Grid.SetColumn(column, 1);
                body.Children.Add(column);
                _unused.Add(column);
            }
            else
            {
                smallKnobs.Children.Add(column);
            }
        }

        _unused.Add(buttons);
        _unused.Add(smallKnobs);
        Grid.SetRow(buttons, 1);
        Grid.SetRow(smallKnobs, 1);
        Grid.SetColumn(smallKnobs, 1);
        body.Children.Add(keys);
        body.Children.Add(buttons);
        body.Children.Add(smallKnobs);

        var device = new Border
        {
            Background = Ui.DeckBody,
            BorderBrush = Brush.Parse("#262E40"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(32),
            Padding = new Thickness(20, 22, 20, 18),
            Child = body,
            HorizontalAlignment = HorizontalAlignment.Center,
            BoxShadow = BoxShadows.Parse("0 30 60 -10 #CC000000"),
        };
        // Shrinks to fit a small window instead of scrolling: tiles are dropped on it.
        var column2 = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto"), Margin = new Thickness(16, 14, 16, 8) };
        _ajazzDevice = device;
        _ajazzControls = [.. _controls];
        _deviceHost.Content = device;
        column2.Children.Add(new Viewbox { Child = _deviceHost, StretchDirection = StretchDirection.DownOnly });
        Grid.SetRow(_hint, 1);
        column2.Children.Add(_hint);
        _saved.HorizontalAlignment = HorizontalAlignment.Center;
        _saved.Margin = new Thickness(0, 3, 0, 0);
        _saved.Height = 16;
        Grid.SetRow(_saved, 2);
        column2.Children.Add(_saved);
        // A faint amber glow behind the deck.
        return new Border
        {
            Background = new RadialGradientBrush
            {
                Center = new RelativePoint(0.5, 0.42, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.5, 0.42, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.6, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.6, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#14F59E0B"), 0), new GradientStop(Color.Parse("#00F59E0B"), 1) },
            },
            Child = column2,
        };
    }

    private Button TurnButton(string glyph, DeckControl knob, int delta)
    {
        var b = new Button { Content = glyph, FontSize = 14, Padding = new Thickness(10, 2), MinWidth = 0 };
        b.Classes.Add("ghost");
        ToolTip.SetTip(b, delta < 0 ? "Turn left" : "Turn right");
        b.Click += async (_, _) => await _session.TurnAsync(knob, delta);
        b.Classes.Add("turn");
        return b;
    }

    private Border Selectable(DeckControl control, Control child, CornerRadius radius, Thickness margin)
    {
        var frame = new Border
        {
            Child = child,
            Padding = new Thickness(3),
            CornerRadius = radius,
            BorderThickness = new Thickness(2),
            BorderBrush = Brushes.Transparent,
            Background = Ui.Bezel,
            Margin = margin,
            Cursor = new Cursor(StandardCursorType.Hand),
            Focusable = true, // takes the focus away from text boxes, so the shortcuts mean this control
            FocusAdorner = null, // the selection says where the focus is
        };
        frame.GotFocus += (_, e) =>
        {
            _byKeyboard = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
            RefreshSelection();
        };
        frame.LostFocus += (_, _) =>
        {
            _byKeyboard = false;
            RefreshSelection();
        };
        frame.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(this);
            frame.Focus();
            if (TestMode)
            {
                if (point.Properties.IsLeftButtonPressed)
                    Touch(control, frame);
                return;
            }
            if (point.Properties.IsLeftButtonPressed)
                (_pressed, _pressedAt) = (control, point.Position);
            else if (point.Properties.IsRightButtonPressed)
                _session.Select(control);
        };
        frame.PointerMoved += (_, e) => DragTo(e.GetPosition(this));
        frame.PointerCaptureLost += (_, _) =>
        {
            LetGo();
            EndDrag(drop: false);
        };
        frame.ContextRequested += (_, e) =>
        {
            e.Handled = true;
            if (!TestMode)
                ControlMenu(control).ShowAt(frame, showAtPointer: true);
        };
        frame.PointerReleased += (_, e) =>
        {
            LetGo();
            if (EndDrag(drop: true))
                return;
            if (e.InitialPressMouseButton != MouseButton.Left)
                return;
            if (!TestMode)
                _session.Select(control);
        };
        _controls.Add((control, frame));
        return frame;
    }

    private DeckControl? _touched;

    /// <summary>While trying the keys, the mouse button is the finger: down, held and up, as on the deck.</summary>
    private void Touch(DeckControl control, Border frame)
    {
        LetGo();
        _touched = control;
        Flash(frame);
        _ = _session.TouchAsync(control, down: true);
    }

    private void LetGo()
    {
        if (_touched is not { } control)
            return;
        _touched = null;
        _ = _session.TouchAsync(control, down: false);
    }

    // ---- drag and drop ----

    private void DragTo(Point at)
    {
        if (_pressed is not { } from)
            return;
        if (_ghost is null)
        {
            var moved = at - _pressedAt;
            if (Math.Abs(moved.X) + Math.Abs(moved.Y) < 8 || !_session.IsUsed(from))
                return;
            _ghost = Ghost(from);
            _dragLayer.Children.Add(_ghost);
        }
        Canvas.SetLeft(_ghost, at.X - _ghost.Width / 2);
        Canvas.SetTop(_ghost, at.Y - _ghost.Height / 2);
        var over = _controls.Where(c => c.Frame.TranslatePoint(default, this) is { } start
            && c.Frame.TranslatePoint(new Point(c.Frame.Bounds.Width, c.Frame.Bounds.Height), this) is { } end
            && new Rect(start, end).Contains(at)).Select(c => (DeckControl?)c.Control).FirstOrDefault();
        _dropTarget = over is { } to && _session.CanMove(from, to) ? to : null;
        RefreshSelection();
    }

    /// <summary>Ends a press or drag. Returns true if it was a drag, so it must not also count as a click.</summary>
    private bool EndDrag(bool drop)
    {
        var (from, to, dragged) = (_pressed, _dropTarget, _ghost is not null);
        (_pressed, _dropTarget, _ghost) = (null, null, null);
        _dragLayer.Children.Clear();
        if (!dragged)
            return false;
        if (drop && from is { } f && to is { } t)
            _session.Move(f, t);
        RefreshSelection();
        return true;
    }

    private Control Ghost(DeckControl control) => control.Type == Dockhand.Device.ControlType.Key
        ? new Border
        {
            Width = 92, Height = 92, CornerRadius = new CornerRadius(12), ClipToBounds = true, Opacity = 0.85,
            Child = new Image { Source = _keyImages[control.Index].Source, Stretch = Stretch.UniformToFill },
        }
        : new Border
        {
            Width = 120, Height = 32, CornerRadius = new CornerRadius(10), Background = Ui.Amber, Opacity = 0.9,
            Child = new TextBlock
            {
                Text = Describe(control), FontSize = 12, Foreground = Brushes.Black, TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };

    // ---- copy and paste ----

    private MenuFlyout ControlMenu(DeckControl control)
    {
        var used = _session.IsUsed(control);
        MenuItem Item(string text, Key key, KeyModifiers modifiers, bool enabled, Action run)
        {
            var item = new MenuItem { Header = text, InputGesture = new KeyGesture(key, modifiers), IsEnabled = enabled };
            item.Click += (_, _) => run();
            return item;
        }
        return new MenuFlyout
        {
            Items =
            {
                Item("Cut", Key.X, KeyModifiers.Control, used, () => _session.Cut(control)),
                Item("Copy", Key.C, KeyModifiers.Control, used, () => _session.Copy(control)),
                Item("Paste", Key.V, KeyModifiers.Control, _session.CanPaste(control), () => _session.Paste(control)),
                Item("Clear", Key.Delete, KeyModifiers.None, used, () => _session.Clear(control)),
            },
        };
    }

    /// <summary>
    /// Undo and redo work everywhere except in a text box, which has its own. Ctrl+C, Ctrl+X, Ctrl+V
    /// and Delete act on the selected control, but only while the focus is on the deck.
    /// </summary>
    private void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (_wizard is not null)
            return;
        if (e.Key == Key.Escape && _itemMoved)
        {
            EndItemDrag(drop: false);
            e.Handled = true;
            return;
        }
        if (FocusManager?.GetFocusedElement() is not TextBox)
        {
            switch (e.Key, e.KeyModifiers)
            {
                case (Key.Z, KeyModifiers.Control):
                    _session.Undo();
                    e.Handled = true;
                    return;
                case (Key.Y, KeyModifiers.Control) or (Key.Z, KeyModifiers.Control | KeyModifiers.Shift):
                    _session.Redo();
                    e.Handled = true;
                    return;
            }
        }
        if (_controls.FirstOrDefault(c => c.Frame.IsFocused) is not { Frame: { } focused } at)
            return;
        if (Neighbour(at.Control, e) is { } next)
        {
            e.Handled = true;
            if (!TestMode)
                _session.Select(next);
            FrameOf(next).Focus(NavigationMethod.Directional);
            return;
        }
        if (TestMode && e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            Flash(focused);
            _ = _session.PressAsync(at.Control);
            return;
        }
        if (TestMode || _session.EditingDeckStyle || _session.EditingMenu is not null)
            return;
        var control = _session.Selected;
        switch (e.Key, e.KeyModifiers)
        {
            case (Key.C, KeyModifiers.Control): _session.Copy(control); break;
            case (Key.X, KeyModifiers.Control): _session.Cut(control); break;
            case (Key.V, KeyModifiers.Control): _session.Paste(control); break;
            case (Key.Delete, KeyModifiers.None): _session.Clear(control); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>The control an arrow key leads to from this one, by where they are on the deck; null for other keys and at the edge.</summary>
    private DeckControl? Neighbour(DeckControl from, KeyEventArgs e)
    {
        var way = (e.Key, e.KeyModifiers) switch
        {
            (Key.Left, KeyModifiers.None) => new Vector(-1, 0),
            (Key.Right, KeyModifiers.None) => new Vector(1, 0),
            (Key.Up, KeyModifiers.None) => new Vector(0, -1),
            (Key.Down, KeyModifiers.None) => new Vector(0, 1),
            _ => default,
        };
        if (way == default || AreaOf(FrameOf(from)) is not { } start)
            return null;
        (DeckControl Control, double Distance)? best = null;
        foreach (var (control, frame) in _controls)
        {
            if (control == from || (_session.OnSaver && !_session.HasScreen(control)) || AreaOf(frame) is not { } area)
                continue;
            var gap = area.Center - start.Center;
            var ahead = gap.X * way.X + gap.Y * way.Y;
            var aside = Math.Abs(gap.X * way.Y) + Math.Abs(gap.Y * way.X);
            var distance = ahead + 2 * aside;
            if (ahead > 8 && aside < 2.5 * ahead && (best is not { } b || distance < b.Distance))
                best = (control, distance);
        }
        return best?.Control;
    }

    private static async void Flash(Border frame)
    {
        frame.BorderBrush = Ok;
        await Task.Delay(180);
        frame.BorderBrush = Brushes.Transparent;
    }

    // ---- refresh ----

    private void Refresh()
    {
        RefreshTabs();
        SyncDevice();
        _deckButton.Classes.Set("selected", _session.EditingDeckStyle);

        if (_session.Live)
        {
            _statusDot.Fill = _session.Device is null ? Warn : Ok;
            _status.Text = _session.Device is { } d ? Shorten(d) : "Running · no deck";
            _startButton.IsVisible = false;
        }
        else
        {
            _statusDot.Fill = Faint;
            _status.Text = "Not running";
            _startButton.IsVisible = true;
        }
        foreach (var (button, enabled) in new[] { (_undo, _session.Document.CanUndo), (_redo, _session.Document.CanRedo) })
        {
            button.IsEnabled = enabled;
            button.Opacity = enabled ? 1 : 0.35;
        }
        foreach (var part in _unused)
            (part.IsEnabled, part.Opacity) = (!_session.OnSaver, _session.OnSaver ? 0.38 : 1);
        _hint.Text = _session.OnPad ? "A pad has no screen. Drag a tile onto a key for what it does; its shortcut is on the right."
            : _session.OnSaver ? "Nothing here can be pressed. Any press only ends the screensaver."
            : TestMode
            ? "You are trying the keys: a click presses, and the arrows under a knob turn it. Close Deck to go back."
            : _session.Live
                ? "Drag a tile onto a key: top for its display, bottom for its press, middle for both."
                : "Drag a tile onto a key: top for its display, bottom for its press, middle for both. Dockhand isn't running, so live values are missing.";

        if (_session.OnPad)
        {
            for (var i = 0; i < _padKeyLabels.Length; i++)
                _padKeyLabels[i].Text = PadLabel(DeckControl.Key(i));
            for (var i = 0; i < _padKnobLabels.Length; i++)
                _padKnobLabels[i].Text = PadLabel(DeckControl.Knob(i));
            RefreshSelection();
            _shelf.Refresh();
            return;
        }
        SyncScene();
        for (var i = 0; i < _keyImages.Length; i++)
        {
            if (_sceneTimer.IsEnabled && _session.SceneImage(i) is not null)
                continue; // the timer draws it
            var png = _session.KeyImage(i);
            if (ReferenceEquals(png, _shownKeyImages[i]) || (_shownKeyImages[i] is { } old && old.AsSpan().SequenceEqual(png)))
                continue;
            _shownKeyImages[i] = png;
            _keyImages[i].Source = new Bitmap(new MemoryStream(png));
        }
        for (var i = 0; i < _buttonLabels.Length; i++)
            ShowLabel(_buttonLabels[i], DeckControl.Button(i));
        for (var i = 0; i < _knobLabels.Length; i++)
            ShowLabel(_knobLabels[i], DeckControl.Knob(i));
        RefreshMarks();
        RefreshSelection();
        _shelf.Refresh();
        foreach (var turn in this.GetLogicalDescendants().OfType<Button>().Where(b => b.Classes.Contains("turn")))
            turn.IsVisible = TestMode;
    }

    /// <summary>Keeps a holiday theme moving while a screen about themes is open.</summary>
    private void SyncScene()
    {
        if (_session.SceneMoves == _sceneTimer.IsEnabled)
            return;
        if (_sceneTimer.IsEnabled)
            _sceneTimer.Stop();
        else
            _sceneTimer.Start();
    }

    private void DrawScene()
    {
        if (WindowState == WindowState.Minimized || !_session.SceneMoves)
            return;
        for (var i = 0; i < _keyImages.Length; i++)
        {
            if (_session.SceneImage(i) is not { } png)
                continue;
            _shownKeyImages[i] = png;
            _keyImages[i].Source = new Bitmap(new MemoryStream(png));
        }
    }

    /// <summary>What a control without a screen does, and the marks for its other presses.</summary>
    private void ShowLabel(TextBlock label, DeckControl control)
    {
        var text = Describe(control);
        if (_session.SlotOf(control) is not { } slot || !slot.Extras.Any())
        {
            label.Text = text;
            return;
        }
        label.Inlines = [new Avalonia.Controls.Documents.Run(text + "  "), new Avalonia.Controls.Documents.InlineUIContainer(Inspector.Marks(slot.Double is not null, slot.Long is not null)) { BaselineAlignment = BaselineAlignment.Center }];
    }

    /// <summary>A pad key's tile: what it does and the shortcut it answers to.</summary>
    private string PadLabel(DeckControl control)
    {
        var slot = _session.SlotOf(control);
        var what = Describe(control);
        var chord = slot?.Chord;
        return what.Length > 0 && chord is not null ? what + "\n" + chord : what.Length > 0 ? what : chord ?? "";
    }

    /// <summary>Shows the deck for a normal page and a grid of the pad's own shape for a pad's page.</summary>
    private void SyncDevice()
    {
        var shape = _session.PadShape;
        var key = shape is null ? null : $"{_session.Page}|{shape.Rows}|{shape.Columns}|{shape.Knobs}";
        if (key == _shownShape)
            return;
        _shownShape = key;
        _controls.Clear();
        if (shape is null)
        {
            _controls.AddRange(_ajazzControls);
            _deviceHost.Content = _ajazzDevice;
            _padKeyLabels = [];
            _padKnobLabels = [];
            return;
        }
        _deviceHost.Content = BuildPadDevice(shape);
    }

    private Control BuildPadDevice(PadShape shape)
    {
        const double tile = 96, gap = 12;
        var rows = Math.Clamp(shape.Rows, 1, PadShape.MaxSide);
        var columns = Math.Clamp(shape.Columns, 1, PadShape.MaxSide);
        _padKeyLabels = new TextBlock[rows * columns];
        _padKnobLabels = new TextBlock[Math.Clamp(shape.Knobs, 0, PadShape.MaxKnobs)];
        var keys = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(string.Join(',', Enumerable.Repeat("Auto", columns))),
            RowDefinitions = new RowDefinitions(string.Join(',', Enumerable.Repeat("Auto", rows))),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        for (var i = 0; i < _padKeyLabels.Length; i++)
        {
            var label = new TextBlock
            {
                FontSize = 11.5, Foreground = Ui.Dim, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6), MaxWidth = tile - 8,
            };
            _padKeyLabels[i] = label;
            var cap = new Border
            {
                Width = tile, Height = tile, CornerRadius = new CornerRadius(12), Child = label, Name = $"PadKey{i}",
                Background = Brush.Parse("#10141E"), BorderBrush = Brush.Parse("#232B3B"), BorderThickness = new Thickness(1),
            };
            var frame = Selectable(DeckControl.Key(i), cap, new CornerRadius(16), new Thickness(gap / 2));
            Grid.SetColumn(frame, i % columns);
            Grid.SetRow(frame, i / columns);
            keys.Children.Add(frame);
        }
        var body = new StackPanel { Spacing = 14 };
        body.Children.Add(keys);
        if (_padKnobLabels.Length > 0)
        {
            var knobs = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = columns * (tile + gap) };
            for (var i = 0; i < _padKnobLabels.Length; i++)
            {
                var dial = new Border
                {
                    Width = 56, Height = 56, CornerRadius = new CornerRadius(28), Name = $"PadKnob{i}",
                    Background = new RadialGradientBrush
                    {
                        Center = new RelativePoint(0.5, 0.3, RelativeUnit.Relative),
                        GradientOrigin = new RelativePoint(0.5, 0.3, RelativeUnit.Relative),
                        GradientStops = { new GradientStop(Color.Parse("#2C3446"), 0), new GradientStop(Color.Parse("#161B27"), 1) },
                    },
                    BorderBrush = Brush.Parse("#2A3345"), BorderThickness = new Thickness(1.5),
                    Child = new Border { Width = 4, Height = 12, CornerRadius = new CornerRadius(2), Background = Brush.Parse("#5B6579"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 7, 0, 0) },
                };
                var label = new TextBlock { FontSize = 11.5, Foreground = Ui.Dim, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 90, HorizontalAlignment = HorizontalAlignment.Center };
                _padKnobLabels[i] = label;
                var frame = Selectable(DeckControl.Knob(i), dial, new CornerRadius(33), new Thickness(0));
                frame.HorizontalAlignment = HorizontalAlignment.Center;
                knobs.Children.Add(new StackPanel { Spacing = 4, Width = 100, Margin = new Thickness(4, 0), Children = { frame, label } });
            }
            body.Children.Add(knobs);
        }
        return new Border
        {
            Background = Ui.DeckBody, BorderBrush = Brush.Parse("#262E40"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(24), Padding = new Thickness(18), Child = body,
            HorizontalAlignment = HorizontalAlignment.Center, BoxShadow = BoxShadows.Parse("0 30 60 -10 #CC000000"),
        };
    }

    /// <summary>The plus on empty keys. On the screensaver, only where it helps: it would spoil the picture.</summary>
    private void RefreshMarks()
    {
        for (var i = 0; i < _emptyMarks.Length && !_session.OnPad; i++)
        {
            var key = DeckControl.Key(i);
            _emptyMarks[i].IsVisible = !_session.IsUsed(key) && (!_session.OnSaver
                || (key == _session.Selected && !_session.EditingDeckStyle) || ((Control)_emptyMarks[i].Parent!).IsPointerOver);
            _emptyMarks[i].Foreground = _session.OnSaver ? Brushes.White : EmptyMark;
        }
    }

    private void RefreshSelection()
    {
        foreach (var (control, frame) in _controls)
        {
            if (control == _dropTarget || control == _itemTarget?.Control)
            {
                frame.BorderBrush = Ok;
                frame.BoxShadow = default;
                continue;
            }
            var selected = !TestMode && !_session.EditingDeckStyle && _session.EditingMenu is null && control == _session.Selected;
            // With the keyboard, the ring is white: the arrow keys move it.
            var focused = _byKeyboard && frame.IsFocused;
            frame.BorderBrush = focused ? Ui.Text : selected ? Ui.Amber : Brushes.Transparent;
            // Tab reaches the deck once, at the selected control.
            KeyboardNavigation.SetIsTabStop(frame, control == _session.Selected);
            frame.BoxShadow = selected ? BoxShadows.Parse("0 0 22 0 #59F59E0B") : default;
        }
    }

    private static string Shorten(string device) => device.Split(" (")[0].Replace("Ajazz ", "");

    private string Describe(DeckControl control) => Summary(_session, control);

    /// <summary>Short text for a control without a screen: its title, label, media key or action name.</summary>
    internal static string Summary(EditorSession session, DeckControl control)
    {
        var slot = session.SlotOf(control);
        if (slot is null)
            return "Empty";
        string? Setting(string key) =>
            slot.Settings is { ValueKind: System.Text.Json.JsonValueKind.Object } s && s.TryGetProperty(key, out var v)
                && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
        if ((slot.Title ?? Setting("label")) is { Length: > 0 } label)
            return label;
        if (slot.Action == "media.key")
        {
            return (Setting("key") ?? "playPause") switch
            {
                "playPause" => "Play / pause",
                "next" => "Next track",
                "previous" => "Previous track",
                "volumeUp" => "Volume up",
                "volumeDown" => "Volume down",
                var k => char.ToUpperInvariant(k[0]) + k[1..],
            };
        }
        if (slot.Action == "deck.page")
        {
            return (Setting("page") ?? "next") switch
            {
                "next" => "Next page",
                "previous" => "Previous page",
                "home" => "Home",
                "back" => "Back",
                var page => page,
            };
        }
        if (slot.Action == "system.screenshot" && Setting("capture") is "gif" or "mp4")
            return $"Record {Setting("capture")!.ToUpperInvariant()}";
        if (slot is { Action.Length: 0, Menu: { } menu })
            return menu;
        return session.Catalog.Registry.Get(slot.Action)?.DisplayName ?? slot.Action;
    }
}
