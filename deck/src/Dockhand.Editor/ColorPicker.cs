using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Dockhand.Editor;

/// <summary>Picks a color by eye or by its #rrggbb. Small, so the editor needs no extra package for it.</summary>
internal sealed class ColorPicker : StackPanel
{
    private const double Side = 216, Field = 132, Bar = 14;
    private readonly Border _field = new() { Width = Side, Height = Field, CornerRadius = new CornerRadius(8), ClipToBounds = true, Cursor = new Cursor(StandardCursorType.Cross), Name = "PickerField", Focusable = true };
    private readonly Border _dot = Dot(16);
    private readonly Border _hueDot = Dot(18);
    private readonly Border _hue;
    private readonly TextBox _hex = new() { Name = "PickerHex", Width = 104, PlaceholderText = "#rrggbb" };
    private double _h, _s, _v;
    private bool _showing;

    public event Action<string>? Picked;

    public ColorPicker(string color, string name)
    {
        Spacing = 10;
        Margin = new Thickness(4);
        var spots = new Canvas { Width = Side, Height = Field, Children = { _dot } };
        _field.Child = new Panel
        {
            Children =
            {
                new Border { Background = Across(Colors.White, Color.FromArgb(0, 255, 255, 255)) },
                new Border { Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative), GradientStops = { new GradientStop(Color.FromArgb(0, 0, 0, 0), 0), new GradientStop(Colors.Black, 1) } } },
                spots,
            },
        };
        _hue = new Border
        {
            Width = Side, Height = Bar, CornerRadius = new CornerRadius(Bar / 2), Name = "PickerHue", Focusable = true, Cursor = new Cursor(StandardCursorType.Hand),
            Background = Across([.. Enumerable.Range(0, 7).Select(i => new HsvColor(1, i * 60 % 360, 1, 1).ToRgb())]),
            Child = new Canvas { Children = { _hueDot } },
        };
        Drag(_field, p => (_s, _v) = (Math.Clamp(p.X / Side, 0, 1), 1 - Math.Clamp(p.Y / Field, 0, 1)));
        Drag(_hue, p => _h = Math.Clamp(p.X / Side, 0, 1) * 359.9);
        // The arrow keys do the same without a mouse.
        _field.KeyDown += (_, e) => Nudge(e, (x, y) => (_s, _v) = (Math.Clamp(_s + x * 0.02, 0, 1), Math.Clamp(_v + y * 0.02, 0, 1)));
        _hue.KeyDown += (_, e) => Nudge(e, (x, y) => _h = Math.Clamp(_h + (x + y) * 4, 0, 359.9));
        Avalonia.Automation.AutomationProperties.SetName(_field, name + ", light and strong");
        Avalonia.Automation.AutomationProperties.SetName(_hue, name + ", hue");
        Avalonia.Automation.AutomationProperties.SetName(_hex, name + " as #rrggbb");
        _hex.TextChanged += (_, _) =>
        {
            var text = (_hex.Text ?? "").Trim();
            if (_showing || text.TrimStart('#').Length != 6 || !Color.TryParse("#" + text.TrimStart('#'), out var typed))
                return;
            Take(typed);
            Show(typing: true);
            Picked?.Invoke(Hex);
        };
        Children.Add(_field);
        Children.Add(_hue);
        Children.Add(_hex);
        if (Color.TryParse(color, out var start))
            Take(start);
        Show();
    }

    private string Hex
    {
        get
        {
            var c = new HsvColor(1, _h, _s, _v).ToRgb();
            return $"#{c.R:x2}{c.G:x2}{c.B:x2}";
        }
    }

    private void Take(Color color)
    {
        var hsv = color.ToHsv();
        if (hsv.S > 0 && hsv.V > 0)
            _h = hsv.H; // gray has no hue: keep the last one
        (_s, _v) = (hsv.S, hsv.V);
    }

    private void Show(bool typing = false)
    {
        _showing = true;
        _field.Background = new SolidColorBrush(new HsvColor(1, _h, 1, 1).ToRgb());
        Canvas.SetLeft(_dot, _s * Side - 8);
        Canvas.SetTop(_dot, (1 - _v) * Field - 8);
        Canvas.SetLeft(_hueDot, Math.Clamp(_h / 360 * Side - 9, -2, Side - 16));
        Canvas.SetTop(_hueDot, Bar / 2 - 9);
        if (!typing)
            _hex.Text = Hex;
        _showing = false;
    }

    private void Changed()
    {
        Show();
        Picked?.Invoke(Hex);
    }

    private void Drag(Border area, Action<Point> move)
    {
        area.PointerPressed += (_, e) =>
        {
            e.Pointer.Capture(area);
            area.Focus();
            move(e.GetPosition(area));
            Changed();
        };
        area.PointerMoved += (_, e) =>
        {
            if (!ReferenceEquals(e.Pointer.Captured, area))
                return;
            move(e.GetPosition(area));
            Changed();
        };
        area.PointerReleased += (_, e) => e.Pointer.Capture(null);
    }

    private void Nudge(KeyEventArgs e, Action<int, int> move)
    {
        var (x, y) = e.Key switch { Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, 1), Key.Down => (0, -1), _ => (0, 0) };
        if ((x, y) == (0, 0))
            return;
        e.Handled = true;
        move(x, y);
        Changed();
    }

    private static Border Dot(double size) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), BorderBrush = Brushes.White, BorderThickness = new Thickness(2.5),
        BoxShadow = BoxShadows.Parse("0 0 3 0 #C0000000"), IsHitTestVisible = false,
    };

    private static LinearGradientBrush Across(params Color[] colors)
    {
        var brush = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative) };
        for (var i = 0; i < colors.Length; i++)
            brush.GradientStops.Add(new GradientStop(colors[i], i / (double)(colors.Length - 1)));
        return brush;
    }
}
