using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Dockhand.Core.Configuration;
using Dockhand.Core.Remote;
using Dockhand.Core.Runtime;

namespace Dockhand.Editor;

/// <summary>
/// The on-screen deck: a small always-on-top window with the current page's keys, buttons and
/// knobs, for when the hardware is unplugged or out of reach. Click a key to press it. Esc,
/// clicking elsewhere, or the shortcut again closes it. Talks to the running deck over the
/// control pipe, like the editor's test mode.
/// </summary>
public sealed class PopupWindow : Window
{
    private const double KeySize = 88;
    private readonly DeckClient _client;
    private readonly bool _closeAfterPress;
    private readonly DispatcherTimer _poll;
    private readonly StackPanel _pages = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly UniformGrid _keys = new() { Columns = 3 };
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Grid _knobs = new() { ColumnDefinitions = new ColumnDefinitions("Auto,Auto"), RowDefinitions = new RowDefinitions("*,*"), Margin = new Thickness(10, 0, 0, 0) };
    private readonly TextBlock _status = new() { Foreground = Ui.Dim, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly List<Image> _keyImages = [];
    private DeckSnapshot? _snapshot;
    private Dictionary<int, byte[]?> _frames = [];
    private string _shape = "";
    private bool _busy;

    public PopupWindow(DeckClient? client = null, bool closeAfterPress = false)
    {
        _client = client ?? new DeckClient();
        _closeAfterPress = closeAfterPress;
        Title = "Dockhand";
        WindowDecorations = Avalonia.Controls.WindowDecorations.BorderOnly;
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Background = Ui.Bg;
        FontFamily = Ui.Font;
        WindowStartupLocation = WindowStartupLocation.Manual;

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var mark = new Border
        {
            Width = 18, Height = 18, CornerRadius = new CornerRadius(9), BorderBrush = Ui.Amber, BorderThickness = new Thickness(3),
            Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(mark, Dock.Left);
        DockPanel.SetDock(_status, Dock.Right);
        header.Children.Add(mark);
        header.Children.Add(_status);
        header.Children.Add(new ScrollViewer
        {
            Content = _pages, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 0, 10, 0),
        });

        Content = new Border
        {
            Padding = new Thickness(14),
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    header,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children = { new StackPanel { Spacing = 10, Children = { _keys, _buttons } }, _knobs },
                    },
                },
            },
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Close();
        };
        Deactivated += (_, _) => Close();
        Opened += (_, _) => PlaceNearTray();
        _poll = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, async (_, _) => await PollAsync());
        _poll.Start();
        Closed += (_, _) =>
        {
            _poll.Stop();
            _client.Dispose();
        };
        _ = PollAsync();
    }

    /// <summary>Bottom right of the screen, above the taskbar, where the tray icon is.</summary>
    private void PlaceNearTray()
    {
        if (Screens.Primary is not { } screen)
            return;
        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        var size = new PixelSize((int)(Bounds.Width * scale), (int)(Bounds.Height * scale));
        Position = new PixelPoint(area.Right - size.Width - (int)(12 * scale), area.Bottom - size.Height - (int)(12 * scale));
        Activate();
    }

    private async Task PollAsync()
    {
        if (_busy)
            return;
        _busy = true;
        try
        {
            var reply = await _client.SendAsync(new DeckRequest("snapshot", Since: _snapshot?.Version ?? -1));
            if (reply?.Snapshot is not { } s)
            {
                _status.Text = "Dockhand isn't running";
                return;
            }
            if (s.Frames is { } frames)
                _frames = new Dictionary<int, byte[]?>(frames);
            _snapshot = s;
            Apply(s);
        }
        finally
        {
            _busy = false;
        }
    }

    private void Apply(DeckSnapshot s)
    {
        _status.Text = s.Device is null ? "on-screen" : "";
        var shape = $"{s.Keys}/{s.Buttons}/{s.Knobs}";
        if (shape != _shape)
        {
            _shape = shape;
            Build(s);
        }
        _pages.Children.Clear();
        foreach (var name in s.Pages)
        {
            var tab = Ui.Button(name, "tab");
            tab.Padding = new Thickness(10, 3);
            if (string.Equals(name, s.Page, StringComparison.OrdinalIgnoreCase))
                tab.Classes.Add("selected");
            var page = name;
            tab.Click += async (_, _) => await _client.SendAsync(new DeckRequest("page", Name: page));
            _pages.Children.Add(tab);
        }
        for (var i = 0; i < _keyImages.Count; i++)
        {
            var png = _frames.GetValueOrDefault(i);
            _keyImages[i].Source = png is null ? null : new Bitmap(new MemoryStream(png));
        }
    }

    private void Build(DeckSnapshot s)
    {
        _keys.Columns = s.Keys <= 6 ? 3 : 5;
        _keys.Children.Clear();
        _keyImages.Clear();
        for (var i = 0; i < s.Keys; i++)
        {
            var image = new Image { Width = KeySize, Height = KeySize, Stretch = Stretch.UniformToFill };
            var key = new Button
            {
                Padding = new Thickness(0), Margin = new Thickness(4), Background = Brushes.Black, CornerRadius = new CornerRadius(14),
                ClipToBounds = true, Content = image, Width = KeySize, Height = KeySize,
            };
            var index = i;
            key.Click += async (_, _) => await PressAsync("key", index);
            _keyImages.Add(image);
            _keys.Children.Add(key);
        }

        _buttons.Children.Clear();
        for (var i = 0; i < s.Buttons; i++)
        {
            var b = Ui.Button($"{i + 1}", "ghost", "Button below the keys");
            b.Width = KeySize;
            var index = i;
            b.Click += async (_, _) => await PressAsync("button", index);
            _buttons.Children.Add(b);
        }

        _knobs.Children.Clear();
        for (var i = 0; i < s.Knobs; i++)
        {
            var index = i;
            var left = Ui.Button("‹", "ghost", "Turn left");
            var press = Ui.Button($"{i + 1}", "ghost", "Press the knob");
            var right = Ui.Button("›", "ghost", "Turn right");
            left.Click += async (_, _) => await _client.SendAsync(new DeckRequest("input", Control: "knob", Index: index, Kind: "turn", Delta: -1));
            right.Click += async (_, _) => await _client.SendAsync(new DeckRequest("input", Control: "knob", Index: index, Kind: "turn", Delta: 1));
            press.Click += async (_, _) => await PressAsync("knob", index);
            var place = DeckLayout.Knob(i);
            var knob = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(4),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Children = { left, press, right },
            };
            Grid.SetRow(knob, place.Row);
            Grid.SetColumn(knob, place.Column);
            Grid.SetColumnSpan(knob, place.Wide ? 2 : 1);
            _knobs.Children.Add(knob);
        }
    }

    private async Task PressAsync(string control, int index)
    {
        await _client.SendAsync(new DeckRequest("input", Control: control, Index: index, Kind: "press"));
        if (_closeAfterPress)
            Close();
        else
            await PollAsync();
    }

    /// <summary>The popup's own settings from profile.json (read once when it opens).</summary>
    public static PopupSettings ReadSettings(DeckPaths paths)
    {
        try
        {
            return ProfileJson.Parse(File.ReadAllText(paths.ProfilePath)).Popup ?? new PopupSettings();
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
        {
            return new PopupSettings();
        }
    }
}
