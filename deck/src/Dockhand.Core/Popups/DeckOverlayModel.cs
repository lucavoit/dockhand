using Dockhand.Core.Runtime;
using Dockhand.Device;
using SkiaSharp;

namespace Dockhand.Core.Popups;

/// <summary>Opens and closes the on-screen deck (a window on Windows, nothing elsewhere).</summary>
public interface IDeckOverlay
{
    void Toggle();
    void Close();
}

public sealed class NoDeckOverlay : IDeckOverlay
{
    public void Toggle() { }
    public void Close() { }
}

/// <summary>What a key press or click on the on-screen deck asks for.</summary>
public abstract record OverlayCommand
{
    public sealed record PressControl(Control Control) : OverlayCommand;
    public sealed record TurnKnob(int Index, int Delta) : OverlayCommand;
    public sealed record GoToPage(string Name) : OverlayCommand;
    public sealed record Close : OverlayCommand;
}

public enum OverlayKey { Left, Right, Up, Down, Enter, Escape, NextPage, PreviousPage, TurnLeft, TurnRight }

/// <summary>
/// The on-screen deck: which keys, round buttons and knobs it shows, which one is selected, how
/// keyboard and mouse act on it, and how it is drawn. Pure (no window), so the Windows window only
/// has to show the picture and pass input in. Keys are numbered 1-9 on the keyboard, then the
/// round buttons; the arrows move the selection.
/// </summary>
public sealed class DeckOverlayModel
{
    private const float KeySize = 84, Gap = 8, Pad = 14, Header = 30, Footer = 22, RowGap = 10, Radius = 14;
    public const float Margin = 24;

    private static readonly SKColor Back = new(0x15, 0x1A, 0x25), Edge = new(0x37, 0x41, 0x5A), Amber = new(0xF5, 0x9E, 0x0B);
    private static readonly SKColor Dim = new(0x97, 0xA1, 0xB3), Text = new(0xE7, 0xEA, 0xF0), Cell = new(0x1B, 0x21, 0x30);

    private IReadOnlyList<string> _pages = [];
    private string _page = "";
    private int _keys = 6, _buttons = 3, _knobs = 3;
    private Dictionary<int, SKBitmap?> _images = [];
    private Dictionary<int, byte[]?> _png = [];
    private (int Row, int Col) _at;

    public long Version { get; private set; } = -1;
    public string? Device { get; private set; }

    /// <summary>The cell the keyboard acts on.</summary>
    public Control? Selected => At(_at.Row, _at.Col);

    private int KeyColumns => _keys <= 6 ? 3 : 5;
    private int KeyRows => (_keys + KeyColumns - 1) / KeyColumns;
    private int Rows => KeyRows + (_buttons > 0 ? 1 : 0) + (_knobs > 0 ? 1 : 0);

    private int ColumnsOf(int row) => row < KeyRows ? Math.Min(KeyColumns, _keys - row * KeyColumns) : row == KeyRows && _buttons > 0 ? _buttons : _knobs;

    private Control? At(int row, int col)
    {
        if (row < 0 || row >= Rows || col < 0 || col >= ColumnsOf(row))
            return null;
        if (row < KeyRows)
            return Control.Key(row * KeyColumns + col);
        return row == KeyRows && _buttons > 0 ? Control.Button(col) : Control.Knob(col);
    }

    /// <summary>Takes what the deck shows now. Frames are null when nothing changed.</summary>
    public void Update(DeckSnapshot s)
    {
        var shape = (_keys, _buttons, _knobs);
        (_pages, _page, _keys, _buttons, _knobs, Device) = (s.Pages, s.Page, s.Keys, s.Buttons, s.Knobs, s.Device);
        if (shape != (_keys, _buttons, _knobs))
            _at = (0, 0);
        _at = (Math.Clamp(_at.Row, 0, Math.Max(Rows - 1, 0)), _at.Col);
        _at.Col = Math.Clamp(_at.Col, 0, Math.Max(ColumnsOf(_at.Row) - 1, 0));
        if (s.Frames is { } frames && s.Version != Version)
        {
            var next = new Dictionary<int, SKBitmap?>();
            var png = new Dictionary<int, byte[]?>();
            foreach (var (key, bytes) in frames)
            {
                png[key] = bytes;
                // Pictures that did not change keep their decoded bitmap.
                next[key] = bytes is null ? null : _png.GetValueOrDefault(key) is { } old && old.AsSpan().SequenceEqual(bytes) ? _images.GetValueOrDefault(key) : SKBitmap.Decode(bytes);
            }
            foreach (var (key, bitmap) in _images)
                if (!ReferenceEquals(bitmap, next.GetValueOrDefault(key)))
                    bitmap?.Dispose();
            (_images, _png) = (next, png);
        }
        Version = s.Version;
    }

    // ---- size and hit testing ----

    private SKSize Panel => new(Pad * 2 + Math.Max(KeyColumns * KeySize + (KeyColumns - 1) * Gap, 3 * KeySize + 2 * Gap),
        Pad * 2 + Header + KeyRows * KeySize + (KeyRows - 1) * Gap + (_buttons > 0 ? RowGap + 32 : 0) + (_knobs > 0 ? RowGap + 40 : 0) + RowGap + Footer);

    /// <summary>Logical size of the picture, shadow margin included.</summary>
    public SKSize Size => new(Panel.Width + 2 * Margin, Panel.Height + 2 * Margin);

    private SKRect CellRect(int row, int col)
    {
        var left = Margin + Pad;
        var top = Margin + Pad + Header;
        if (row < KeyRows)
        {
            var inRow = ColumnsOf(row);
            var rowWidth = KeyColumns * KeySize + (KeyColumns - 1) * Gap;
            var x = left + (Panel.Width - 2 * Pad - rowWidth) / 2 + col * (KeySize + Gap);
            return SKRect.Create(x, top + row * (KeySize + Gap), KeySize, KeySize);
        }
        top += KeyRows * KeySize + (KeyRows - 1) * Gap + RowGap;
        var buttons = row == KeyRows && _buttons > 0;
        var count = buttons ? _buttons : _knobs;
        var height = buttons ? 32f : 40f;
        if (!buttons && _buttons > 0)
            top += 32 + RowGap;
        var total = Panel.Width - 2 * Pad;
        var width = (total - (count - 1) * Gap) / count;
        return SKRect.Create(left + col * (width + Gap), top, width, height);
    }

    /// <summary>What is under a point (logical pixels of the picture): a cell, with a knob's third (-1 left, 0 press, 1 right), or a page arrow.</summary>
    public OverlayCommand? Click(float x, float y)
    {
        var panelLeft = Margin + Pad;
        if (y >= Margin + Pad && y < Margin + Pad + Header && _pages.Count > 1)
        {
            if (x < panelLeft + 40)
                return Page(-1);
            if (x > Margin + Panel.Width - Pad - 40)
                return Page(1);
        }
        for (var row = 0; row < Rows; row++)
            for (var col = 0; col < ColumnsOf(row); col++)
            {
                var r = CellRect(row, col);
                if (!r.Contains(x, y))
                    continue;
                _at = (row, col);
                if (At(row, col) is not { } control)
                    return null;
                if (control.Type == ControlType.Knob)
                {
                    var third = (x - r.Left) / r.Width;
                    return third < 0.3f ? new OverlayCommand.TurnKnob(control.Index, -1) : third > 0.7f ? new OverlayCommand.TurnKnob(control.Index, 1) : new OverlayCommand.PressControl(control);
                }
                return new OverlayCommand.PressControl(control);
            }
        return null;
    }

    /// <summary>Moves the selection under the mouse. True if it changed.</summary>
    public bool Hover(float x, float y)
    {
        for (var row = 0; row < Rows; row++)
            for (var col = 0; col < ColumnsOf(row); col++)
                if (CellRect(row, col).Contains(x, y) && _at != (row, col))
                {
                    _at = (row, col);
                    return true;
                }
        return false;
    }

    /// <summary>The knob under a point, for the mouse wheel.</summary>
    public int? KnobAt(float x, float y)
    {
        for (var col = 0; col < _knobs; col++)
            if (CellRect(Rows - 1, col) is var r && _knobs > 0 && At(Rows - 1, col) is { Type: ControlType.Knob } && r.Contains(x, y))
                return col;
        return null;
    }

    // ---- keyboard ----

    private OverlayCommand? Page(int step)
    {
        if (_pages.Count < 2)
            return null;
        var at = Math.Max(0, _pages.ToList().FindIndex(p => string.Equals(p, _page, StringComparison.OrdinalIgnoreCase)));
        return new OverlayCommand.GoToPage(_pages[(at + step + _pages.Count) % _pages.Count]);
    }

    /// <summary>The digit 1 to 9 presses that key, then the round buttons count on (as printed on the picture).</summary>
    public OverlayCommand? Digit(int digit)
    {
        if (digit < 1)
            return null;
        var n = digit - 1;
        if (n < _keys)
            return new OverlayCommand.PressControl(Control.Key(n));
        n -= _keys;
        return n < _buttons ? new OverlayCommand.PressControl(Control.Button(n)) : null;
    }

    public OverlayCommand? Handle(OverlayKey key)
    {
        switch (key)
        {
            case OverlayKey.Escape:
                return new OverlayCommand.Close();
            case OverlayKey.NextPage:
                return Page(1);
            case OverlayKey.PreviousPage:
                return Page(-1);
            case OverlayKey.Enter:
                return Selected is { } c ? new OverlayCommand.PressControl(c) : null;
            case OverlayKey.TurnLeft or OverlayKey.TurnRight:
                return Selected is { Type: ControlType.Knob } k ? new OverlayCommand.TurnKnob(k.Index, key == OverlayKey.TurnLeft ? -1 : 1) : null;
            case OverlayKey.Left:
                _at.Col = Math.Max(0, _at.Col - 1);
                break;
            case OverlayKey.Right:
                _at.Col = Math.Min(ColumnsOf(_at.Row) - 1, _at.Col + 1);
                break;
            case OverlayKey.Up:
                _at.Row = Math.Max(0, _at.Row - 1);
                break;
            case OverlayKey.Down:
                _at.Row = Math.Min(Rows - 1, _at.Row + 1);
                break;
        }
        _at.Col = Math.Clamp(_at.Col, 0, Math.Max(ColumnsOf(_at.Row) - 1, 0));
        return null;
    }

    // ---- drawing ----

    public void Paint(SKCanvas canvas, float scale)
    {
        canvas.Clear(SKColors.Transparent);
        canvas.Save();
        canvas.Scale(scale);
        var panel = Panel;
        using var shape = new SKRoundRect(SKRect.Create(Margin, Margin, panel.Width, panel.Height), 18);
        using (var shadow = new SKPaint { IsAntialias = true, Color = SKColors.Black.WithAlpha(150) })
        using (var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 10))
        {
            shadow.MaskFilter = blur;
            canvas.Save();
            canvas.Translate(0, 6);
            canvas.DrawRoundRect(shape, shadow);
            canvas.Restore();
        }
        using (var fill = new SKPaint { IsAntialias = true, Color = Back })
            canvas.DrawRoundRect(shape, fill);
        using (var edge = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1, Color = Edge })
            canvas.DrawRoundRect(shape, edge);

        using var face = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default;
        using var bold = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? face;
        using var font = new SKFont(face, 12);
        using var title = new SKFont(bold, 14);
        using var paint = new SKPaint { IsAntialias = true };

        // header: the brand ring, the page name and the page arrows
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = 3;
        paint.Color = Amber;
        canvas.DrawCircle(Margin + Pad + 8, Margin + Pad + 12, 6.5f, paint);
        paint.Style = SKPaintStyle.Fill;
        paint.Color = Text;
        var index = _pages.ToList().FindIndex(p => string.Equals(p, _page, StringComparison.OrdinalIgnoreCase));
        var heading = _pages.Count > 1 ? $"{_page}  {index + 1}/{_pages.Count}" : _page;
        canvas.DrawText(heading, Margin + Pad + 24, Margin + Pad + 17, SKTextAlign.Left, title, paint);
        if (_pages.Count > 1)
        {
            paint.Color = Dim;
            canvas.DrawText("\u2039", Margin + panel.Width - Pad - 38, Margin + Pad + 19, SKTextAlign.Center, title, paint);
            canvas.DrawText("\u203A", Margin + panel.Width - Pad - 14, Margin + Pad + 19, SKTextAlign.Center, title, paint);
        }
        if (Device is null)
        {
            paint.Color = Dim;
            canvas.DrawText("no deck", Margin + panel.Width - Pad - 56, Margin + Pad + 17, SKTextAlign.Right, font, paint);
        }

        for (var row = 0; row < Rows; row++)
            for (var col = 0; col < ColumnsOf(row); col++)
                if (At(row, col) is { } control)
                    PaintCell(canvas, CellRect(row, col), control, (row, col) == _at, font, paint);

        paint.Color = Dim;
        canvas.DrawText("1\u20139 \u00B7 arrows \u00B7 Enter \u00B7 Tab pages \u00B7 \u2212/+ knob \u00B7 Esc",
            Margin + panel.Width / 2, Margin + panel.Height - Pad + 2, SKTextAlign.Center, new SKFont(face, 10), paint);
        canvas.Restore();
    }

    private void PaintCell(SKCanvas canvas, SKRect r, Control control, bool selected, SKFont font, SKPaint paint)
    {
        using var round = new SKRoundRect(r, control.Type == ControlType.Key ? Radius : r.Height / 2);
        if (control.Type == ControlType.Key)
        {
            paint.Style = SKPaintStyle.Fill;
            paint.Color = SKColors.Black;
            canvas.DrawRoundRect(round, paint);
            if (_images.GetValueOrDefault(control.Index) is { } bitmap)
            {
                canvas.Save();
                canvas.ClipRoundRect(round, antialias: true);
                using var image = SKImage.FromBitmap(bitmap);
                canvas.DrawImage(image, r, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
                canvas.Restore();
            }
            paint.Color = SKColors.White.WithAlpha(150);
            canvas.DrawText((control.Index + 1).ToString(), r.Left + 8, r.Top + 15, SKTextAlign.Left, new SKFont(font.Typeface, 11), paint);
        }
        else
        {
            paint.Style = SKPaintStyle.Fill;
            paint.Color = Cell;
            canvas.DrawRoundRect(round, paint);
            paint.Color = Text;
            var label = control.Type == ControlType.Button ? $"{_keys + control.Index + 1}  Button" : $"\u2039     Knob {control.Index + 1}     \u203A";
            canvas.DrawText(label, r.MidX, r.MidY + 4.5f, SKTextAlign.Center, font, paint);
        }
        if (selected)
        {
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = 2.5f;
            paint.Color = Amber;
            using var ring = new SKRoundRect(SKRect.Inflate(r, 2, 2), control.Type == ControlType.Key ? Radius + 2 : r.Height / 2 + 2);
            canvas.DrawRoundRect(ring, paint);
            paint.Style = SKPaintStyle.Fill;
        }
    }
}
