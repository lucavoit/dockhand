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
public sealed class MainWindow : Window
{
    internal static readonly IBrush Bg = Brush.Parse("#0f1115");
    internal static readonly IBrush Panel = Brush.Parse("#171a20");
    internal static readonly IBrush DeckBody = Brush.Parse("#1d2027");
    internal static readonly IBrush Bezel = Brush.Parse("#0a0b0d");
    internal static readonly IBrush Accent = Brush.Parse("#38bdf8");
    internal static readonly IBrush Dim = Brush.Parse("#9ca3af");
    internal static readonly IBrush Faint = Brush.Parse("#6b7280");
    internal static readonly IBrush Ok = Brush.Parse("#34d399");
    internal static readonly IBrush Warn = Brush.Parse("#f59e0b");

    private readonly EditorSession _session;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly ComboBox _pages = new() { MinWidth = 160 };
    private readonly ToggleButton _testMode = new() { Content = "Test mode" };
    private readonly Slider _brightness = new() { Minimum = 0, Maximum = 100, Width = 110, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
    private readonly Ellipse _statusDot = new() { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _startButton = new() { Content = "Start Dockhand", IsVisible = false, Padding = new Thickness(10, 3) };
    private readonly TextBlock _saved = new() { Foreground = Faint, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _hint = new() { Foreground = Faint, FontSize = 12, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
    private readonly List<(DeckControl Control, Border Frame)> _controls = [];
    private readonly Image[] _keyImages;
    private readonly TextBlock[] _emptyMarks;
    private readonly byte[]?[] _shownKeyImages;
    private readonly TextBlock[] _buttonLabels;
    private readonly TextBlock[] _knobLabels;
    private readonly Inspector _inspector;
    private bool _updatingHeader;
    private int _pollCount;

    public MainWindow(EditorSession session)
    {
        _session = session;
        Title = "Dockhand";
        Width = 1120;
        Height = 740;
        MinWidth = 900;
        MinHeight = 620;
        Background = Bg;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (typeof(MainWindow).Assembly.GetManifestResourceStream("dockhand.png") is { } icon)
            Icon = new WindowIcon(icon);

        _keyImages = new Image[session.Keys];
        _emptyMarks = new TextBlock[session.Keys];
        _shownKeyImages = new byte[]?[session.Keys];
        _buttonLabels = new TextBlock[session.Buttons];
        _knobLabels = new TextBlock[session.Knobs];
        _inspector = new Inspector(session, this);

        var root = new DockPanel();
        var header = BuildHeader();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,430") };
        var deck = BuildDeck();
        body.Children.Add(deck);
        var inspectorHost = new Border { Background = Panel, Child = _inspector, BorderBrush = Brush.Parse("#23262d"), BorderThickness = new Thickness(1, 0, 0, 0) };
        Grid.SetColumn(inspectorHost, 1);
        body.Children.Add(inspectorHost);
        root.Children.Add(body);
        Content = root;

        session.Changed += OnSessionChanged;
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
        _pollTimer.Tick += async (_, _) =>
        {
            if (++_pollCount % 4 == 0)
                _session.ReloadIfChangedOnDisk();
            await _session.PollAsync();
        };

        Refresh();
        _inspector.Rebuild();
        Opened += (_, _) => _pollTimer.Start();
        Closing += (_, _) =>
        {
            _pollTimer.Stop();
            _session.SaveIfDirty();
        };
    }

    internal bool TestMode => _testMode.IsChecked == true;

    private void OnSessionChanged()
    {
        if (_session.Document.Dirty)
        {
            _saveTimer.Stop();
            _saveTimer.Start();
            _saved.Text = "Saving…";
        }
        Refresh();
        _inspector.RebuildIfSelectionChanged();
    }

    // ---- header ----

    private Control BuildHeader()
    {
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        if (typeof(MainWindow).Assembly.GetManifestResourceStream("dockhand.png") is { } logo)
            title.Children.Add(new Image { Source = new Avalonia.Media.Imaging.Bitmap(logo), Width = 26, Height = 26, VerticalAlignment = VerticalAlignment.Center });
        title.Children.Add(new TextBlock { Text = "Dockhand", FontSize = 18, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });

        _pages.SelectionChanged += (_, _) =>
        {
            if (!_updatingHeader && _pages.SelectedItem is string page)
                _session.SelectPage(page);
        };
        var add = SmallButton("+ Page", "Add a page");
        add.Click += (_, _) => _session.AddPage();
        var rename = SmallButton("Rename", "Rename this page");
        rename.Flyout = RenameFlyout();
        var delete = SmallButton("Delete", "Delete this page");
        delete.Flyout = DeleteFlyout();

        var pageBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        pageBar.Children.Add(new TextBlock { Text = "Page", Foreground = Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 4, 0) });
        pageBar.Children.Add(_pages);
        pageBar.Children.Add(add);
        pageBar.Children.Add(rename);
        pageBar.Children.Add(delete);

        _startButton.Click += (_, _) => StartDockhand();
        var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        status.Children.Add(_statusDot);
        status.Children.Add(_status);
        status.Children.Add(_startButton);

        _brightness.Value = _session.Document.Profile.Brightness;
        _brightness.ValueChanged += (_, e) =>
        {
            if (!_updatingHeader && (int)Math.Round(e.NewValue) != _session.Document.Profile.Brightness)
            {
                _session.SetBrightness((int)Math.Round(e.NewValue));
                OnSessionChanged();
            }
        };
        var brightness = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        brightness.Children.Add(new TextBlock { Text = "☀", Foreground = Dim, VerticalAlignment = VerticalAlignment.Center, FontSize = 15 });
        brightness.Children.Add(_brightness);

        _testMode.IsCheckedChanged += (_, _) => Refresh();
        ToolTip.SetTip(_testMode, "Clicks press the control on the running deck instead of selecting it");

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(status);
        var deckStyle = SmallButton("Deck style", "Font, text colour and size, and background for all keys");
        deckStyle.Click += (_, _) => _session.EditDeckStyle();
        right.Children.Add(brightness);
        right.Children.Add(deckStyle);
        right.Children.Add(_testMode);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), Margin = new Thickness(20, 12) };
        grid.Children.Add(title);
        Grid.SetColumn(pageBar, 1);
        grid.Children.Add(pageBar);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        return new Border { Child = grid, BorderBrush = Brush.Parse("#23262d"), BorderThickness = new Thickness(0, 0, 0, 1) };
    }

    internal static Button SmallButton(string text, string? tip = null)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 4), FontSize = 13 };
        if (tip is not null)
            ToolTip.SetTip(b, tip);
        return b;
    }

    private Flyout RenameFlyout()
    {
        var box = new TextBox { Width = 200 };
        var ok = new Button { Content = "Rename" };
        var error = new TextBlock { Foreground = Warn, FontSize = 12 };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = "New name" });
        panel.Children.Add(box);
        panel.Children.Add(error);
        panel.Children.Add(ok);
        var flyout = new Flyout { Content = panel };
        flyout.Opened += (_, _) => { box.Text = _session.Page; error.Text = ""; box.Focus(); box.SelectAll(); };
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
            }
        }
        ok.Click += (_, _) => Apply();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Apply(); };
        return flyout;
    }

    private Flyout DeleteFlyout()
    {
        var text = new TextBlock();
        var ok = new Button { Content = "Delete page" };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(text);
        panel.Children.Add(ok);
        var flyout = new Flyout { Content = panel };
        flyout.Opened += (_, _) =>
        {
            var last = _session.Document.Pages.Count <= 1;
            text.Text = last ? "The last page cannot be deleted." : $"Delete the page \"{_session.Page}\" and everything on it?";
            ok.IsVisible = !last;
        };
        ok.Click += (_, _) =>
        {
            _session.DeletePage();
            flyout.Hide();
        };
        return flyout;
    }

    private static void StartDockhand()
    {
        if (Environment.ProcessPath is { } exe)
            Process.Start(new ProcessStartInfo(exe, "start") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
    }

    // ---- deck ----

    private Control BuildDeck()
    {
        const double key = 128, gap = 18;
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
            var plus = new TextBlock { Text = "+", FontSize = 34, Foreground = Brush.Parse("#3a3f4a"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            _emptyMarks[i] = plus;
            var layers = new Grid();
            layers.Children.Add(image);
            layers.Children.Add(plus);
            var clip = new Border { CornerRadius = new CornerRadius(12), ClipToBounds = true, Child = layers };
            var frame = Selectable(DeckControl.Key(i), clip, new CornerRadius(16), new Thickness(gap / 2));
            Grid.SetColumn(frame, i % 3);
            Grid.SetRow(frame, i / 3);
            keys.Children.Add(frame);
        }

        var buttons = new UniformGrid { Columns = 3, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Width = 3 * (key + gap) };
        for (var i = 0; i < _session.Buttons; i++)
        {
            var label = new TextBlock { FontSize = 12, Foreground = Dim, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 100 };
            _buttonLabels[i] = label;
            var pill = new Border { Width = 104, Height = 40, CornerRadius = new CornerRadius(12), Background = Bezel, Child = label };
            buttons.Children.Add(Selectable(DeckControl.Button(i), pill, new CornerRadius(15), new Thickness(gap / 2, 6)));
        }

        var knobs = new UniformGrid { Columns = 3, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Width = 3 * (key + gap) };
        for (var i = 0; i < _session.Knobs; i++)
        {
            var knob = DeckControl.Knob(i);
            var dial = new Border
            {
                Width = 84, Height = 84, CornerRadius = new CornerRadius(42),
                Background = new RadialGradientBrush
                {
                    GradientStops = { new GradientStop(Color.Parse("#3a3e47"), 0), new GradientStop(Color.Parse("#23262d"), 1) },
                },
                BorderBrush = Brush.Parse("#454a55"), BorderThickness = new Thickness(3),
            };
            var label = new TextBlock { FontSize = 12, Foreground = Dim, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 120 };
            _knobLabels[i] = label;
            var left = TurnButton("⟲", knob, -1);
            var right = TurnButton("⟳", knob, +1);
            var turns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            turns.Children.Add(left);
            turns.Children.Add(right);
            var column = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            column.Children.Add(Selectable(knob, dial, new CornerRadius(46), new Thickness(0)));
            column.Children.Add(label);
            column.Children.Add(turns);
            knobs.Children.Add(column);
        }

        var body = new StackPanel { Spacing = 0 };
        body.Children.Add(keys);
        body.Children.Add(buttons);
        body.Children.Add(knobs);

        var device = new Border
        {
            Background = DeckBody,
            CornerRadius = new CornerRadius(30),
            Padding = new Thickness(22, 24),
            Child = body,
            HorizontalAlignment = HorizontalAlignment.Center,
            BoxShadow = BoxShadows.Parse("0 18 40 0 #80000000"),
        };
        var column2 = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24) };
        column2.Children.Add(device);
        column2.Children.Add(_hint);
        _saved.HorizontalAlignment = HorizontalAlignment.Center;
        _saved.Margin = new Thickness(0, 6, 0, 0);
        column2.Children.Add(_saved);
        return new ScrollViewer { Content = column2 };
    }

    private Button TurnButton(string glyph, DeckControl knob, int delta)
    {
        var b = new Button { Content = glyph, FontSize = 15, Padding = new Thickness(10, 2), MinWidth = 0 };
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
            BorderThickness = new Thickness(3),
            BorderBrush = Brushes.Transparent,
            Background = Bezel,
            Margin = margin,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        frame.PointerReleased += async (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left)
                return;
            if (TestMode)
            {
                Flash(frame);
                await _session.PressAsync(control);
            }
            else
            {
                _session.Select(control);
            }
        };
        _controls.Add((control, frame));
        return frame;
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
        _updatingHeader = true;
        try
        {
            var pages = _session.Document.Pages;
            if (_pages.ItemsSource is not IReadOnlyList<string> shown || !shown.SequenceEqual(pages))
                _pages.ItemsSource = pages.ToList();
            _pages.SelectedItem = pages.FirstOrDefault(p => string.Equals(p, _session.Page, StringComparison.OrdinalIgnoreCase));
            _brightness.Value = _session.Document.Profile.Brightness;
        }
        finally
        {
            _updatingHeader = false;
        }

        if (_session.Live)
        {
            _statusDot.Fill = _session.Device is null ? Warn : Ok;
            _status.Text = _session.Device is { } d ? Shorten(d) : "Running · no deck plugged in";
            _startButton.IsVisible = false;
        }
        else
        {
            _statusDot.Fill = Faint;
            _status.Text = "Dockhand isn't running";
            _startButton.IsVisible = true;
        }
        _testMode.IsEnabled = _session.Live;
        if (!_session.Live && _testMode.IsChecked == true)
            _testMode.IsChecked = false;
        _hint.Text = TestMode
            ? "Test mode: clicks press the control on the running deck. Knob arrows turn it."
            : _session.Live
                ? "Click a key, button or knob to edit it. Changes save automatically and show up on the deck right away."
                : "Click a key, button or knob to edit it. Previews are drawn locally until Dockhand runs.";

        for (var i = 0; i < _keyImages.Length; i++)
        {
            _emptyMarks[i].IsVisible = _session.SlotOf(DeckControl.Key(i)) is null;
            var png = _session.KeyImage(i);
            if (ReferenceEquals(png, _shownKeyImages[i]) || (_shownKeyImages[i] is { } old && old.AsSpan().SequenceEqual(png)))
                continue;
            _shownKeyImages[i] = png;
            _keyImages[i].Source = new Bitmap(new MemoryStream(png));
        }
        for (var i = 0; i < _buttonLabels.Length; i++)
            _buttonLabels[i].Text = Describe(DeckControl.Button(i));
        for (var i = 0; i < _knobLabels.Length; i++)
            _knobLabels[i].Text = Describe(DeckControl.Knob(i));
        foreach (var (control, frame) in _controls)
            frame.BorderBrush = !TestMode && control == _session.Selected ? Accent : Brushes.Transparent;
        foreach (var turn in this.GetLogicalDescendants().OfType<Button>().Where(b => b.Classes.Contains("turn")))
            turn.IsVisible = TestMode;
    }

    private static string Shorten(string device) => device.Split(" (")[0] + " connected";

    private string Describe(DeckControl control) => Summary(_session, control);

    /// <summary>Short text for a control without a screen: its title, label, media key or action name.</summary>
    internal static string Summary(EditorSession session, DeckControl control)
    {
        var slot = session.SlotOf(control);
        if (slot is null)
            return "empty";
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
        return session.Catalog.Registry.Get(slot.Action)?.DisplayName ?? slot.Action;
    }
}
