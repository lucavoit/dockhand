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
    internal static IBrush Accent => Ui.Amber;
    internal static IBrush Dim => Ui.Dim;
    internal static IBrush Faint => Ui.Faint;
    internal static IBrush Ok => Ui.Ok;
    internal static IBrush Warn => Ui.Error;

    private readonly EditorSession _session;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly StackPanel _pageTabs = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
    private readonly ToggleSwitch _testMode = new() { OnContent = null, OffContent = null, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _brightness = new() { Minimum = 0, Maximum = 100, Width = 96, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5, Foreground = Ui.Dim };
    private readonly Ellipse _statusDot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _startButton = Ui.Button("Start", "primary", "Start Dockhand in the background");
    private readonly TextBlock _saved = new() { Foreground = Ui.Faint, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _hint = new() { Foreground = Ui.Faint, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 22, 0, 0), MaxWidth = 460 };
    private IReadOnlyList<string> _shownTabs = [];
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
        _inspector = new Inspector(session, this);

        var root = new DockPanel();
        var header = BuildHeader();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,440") };
        var deck = BuildDeck();
        body.Children.Add(deck);
        var inspectorHost = new Border { Background = Ui.Surface, Child = _inspector, BorderBrush = Ui.LineSoft, BorderThickness = new Thickness(1, 0, 0, 0) };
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
        Control title;
        if (typeof(MainWindow).Assembly.GetManifestResourceStream("dockhand-logo.png") is { } logo)
            title = new Image { Source = new Bitmap(logo), Height = 24, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        else
            title = new TextBlock { Text = "Dockhand", FontSize = 18, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };

        var add = Ui.Button("+", "ghost", "Add a page");
        add.Padding = new Thickness(10, 4);
        add.Click += (_, _) => _session.AddPage();
        var more = Ui.Button("⋯", "ghost", "Rename or delete this page");
        more.Padding = new Thickness(10, 4);
        more.Flyout = PageFlyout();
        var tabs = new Border
        {
            Background = Ui.Surface, BorderBrush = Ui.LineSoft, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(4),
            Child = _pageTabs, VerticalAlignment = VerticalAlignment.Center,
        };
        var pageBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(28, 0, 0, 0) };
        pageBar.Children.Add(new ScrollViewer { Content = tabs, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, MaxWidth = 420 });
        pageBar.Children.Add(add);
        pageBar.Children.Add(more);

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

        _brightness.Value = _session.Document.Profile.Brightness;
        _brightness.ValueChanged += (_, e) =>
        {
            if (!_updatingHeader && (int)Math.Round(e.NewValue) != _session.Document.Profile.Brightness)
            {
                _session.SetBrightness((int)Math.Round(e.NewValue));
                OnSessionChanged();
            }
        };
        ToolTip.SetTip(_brightness, "Screen brightness");
        var brightness = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        brightness.Children.Add(new TextBlock { Text = "☀", Foreground = Ui.Faint, VerticalAlignment = VerticalAlignment.Center, FontSize = 14 });
        brightness.Children.Add(_brightness);

        _testMode.IsCheckedChanged += (_, _) => Refresh();
        var test = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        test.Children.Add(new TextBlock { Text = "Test", Foreground = Ui.Dim, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        test.Children.Add(_testMode);
        ToolTip.SetTip(test, "Clicks press the control on the running deck instead of selecting it");

        var deckStyle = Ui.Button("Deck style", "ghost", "Font, text colour and size, and background for all keys");
        deckStyle.Click += (_, _) => _session.EditDeckStyle();

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(status);
        right.Children.Add(brightness);
        right.Children.Add(deckStyle);
        right.Children.Add(test);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), Margin = new Thickness(22, 12, 18, 12) };
        grid.Children.Add(title);
        Grid.SetColumn(pageBar, 1);
        grid.Children.Add(pageBar);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        return new Border { Child = grid, Background = Ui.Surface, BorderBrush = Ui.LineSoft, BorderThickness = new Thickness(0, 0, 0, 1) };
    }

    internal static Button SmallButton(string text, string? tip = null) => Ui.Button(text, "ghost", tip);

    private void RefreshTabs()
    {
        var pages = _session.Document.Pages;
        if (!_shownTabs.SequenceEqual(pages))
        {
            _shownTabs = pages.ToList();
            _pageTabs.Children.Clear();
            foreach (var page in pages)
            {
                var tab = Ui.Button(page, "tab");
                tab.Padding = new Thickness(14, 5);
                tab.Tag = page;
                tab.Click += (_, _) => _session.SelectPage(page);
                _pageTabs.Children.Add(tab);
            }
        }
        foreach (var tab in _pageTabs.Children.OfType<Button>())
            tab.Classes.Set("selected", string.Equals((string?)tab.Tag, _session.Page, StringComparison.OrdinalIgnoreCase));
    }

    private Flyout PageFlyout()
    {
        var box = new TextBox { Width = 220 };
        var rename = Ui.Button("Rename", "primary");
        var delete = Ui.Button("Delete page", "ghost");
        delete.Foreground = Ui.Error;
        var error = new TextBlock { Foreground = Ui.Error, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 220 };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(rename);
        row.Children.Add(delete);
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(4) };
        panel.Children.Add(Ui.Label("Page name"));
        panel.Children.Add(box);
        panel.Children.Add(error);
        panel.Children.Add(row);
        var flyout = new Flyout { Content = panel };
        flyout.Opened += (_, _) =>
        {
            box.Text = _session.Page;
            error.Text = "";
            delete.IsEnabled = _session.Document.Pages.Count > 1;
            ToolTip.SetTip(delete, delete.IsEnabled ? "Delete this page and everything on it" : "The last page cannot be deleted");
            box.Focus();
            box.SelectAll();
        };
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
        rename.Click += (_, _) => Apply();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Apply(); };
        var armed = false;
        delete.Click += (_, _) =>
        {
            if (!armed)
            {
                armed = true;
                delete.Content = "Click again to delete";
                return;
            }
            armed = false;
            delete.Content = "Delete page";
            _session.DeletePage();
            flyout.Hide();
        };
        flyout.Closed += (_, _) => { armed = false; delete.Content = "Delete page"; };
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
            var plus = new TextBlock { Text = "+", FontSize = 30, FontWeight = FontWeight.Light, Foreground = Brush.Parse("#2E3748"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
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
            var label = new TextBlock { FontSize = 12, FontWeight = FontWeight.Medium, Foreground = Ui.Dim, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 100 };
            _buttonLabels[i] = label;
            var pill = new Border
            {
                Width = 108, Height = 38, CornerRadius = new CornerRadius(11), Child = label,
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Color.Parse("#151A26"), 0), new GradientStop(Color.Parse("#0C0F17"), 1) },
                },
                BorderBrush = Brush.Parse("#232B3B"), BorderThickness = new Thickness(1),
            };
            var buttonFrame = Selectable(DeckControl.Button(i), pill, new CornerRadius(14), new Thickness(gap / 2, 6));
            buttonFrame.Background = Brushes.Transparent;
            buttonFrame.Padding = new Thickness(1);
            buttons.Children.Add(buttonFrame);
        }

        var knobs = new UniformGrid { Columns = 3, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Width = 3 * (key + gap) };
        for (var i = 0; i < _session.Knobs; i++)
        {
            var knob = DeckControl.Knob(i);
            var dial = new Border
            {
                Width = 78, Height = 78, CornerRadius = new CornerRadius(39),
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
            var label = new TextBlock { FontSize = 12, FontWeight = FontWeight.Medium, Foreground = Ui.Dim, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 120 };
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
            Background = Ui.DeckBody,
            BorderBrush = Brush.Parse("#262E40"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(32),
            Padding = new Thickness(24, 26, 24, 22),
            Child = body,
            HorizontalAlignment = HorizontalAlignment.Center,
            BoxShadow = BoxShadows.Parse("0 30 60 -10 #CC000000"),
        };
        var column2 = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24) };
        column2.Children.Add(device);
        column2.Children.Add(_hint);
        _saved.HorizontalAlignment = HorizontalAlignment.Center;
        _saved.Margin = new Thickness(0, 6, 0, 0);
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
            Child = new ScrollViewer { Content = column2 },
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
            RefreshTabs();
            _brightness.Value = _session.Document.Profile.Brightness;
        }
        finally
        {
            _updatingHeader = false;
        }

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
        {
            var selected = !TestMode && !_session.EditingDeckStyle && control == _session.Selected;
            frame.BorderBrush = selected ? Ui.Amber : Brushes.Transparent;
            frame.BoxShadow = selected ? BoxShadows.Parse("0 0 22 0 #59F59E0B") : default;
        }
        foreach (var turn in this.GetLogicalDescendants().OfType<Button>().Where(b => b.Classes.Contains("turn")))
            turn.IsVisible = TestMode;
    }

    private static string Shorten(string device) => device.Split(" (")[0].Replace("Ajazz ", "");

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
