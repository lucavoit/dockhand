using Dockhand.Core.Actions;
using Dockhand.Core.Popups;
using Dockhand.Core.Rendering;
using SkiaSharp;

namespace Dockhand.Actions.Popups;

/// <summary>A menu with choices one after the other, drawn as a list or a dial.</summary>
public abstract class ChoiceMenu : PopupMenu
{
    public const string List = "list", Dial = "dial";

    /// <summary>More circles than this would touch; the dial then turns to the next set.</summary>
    internal const int PerDial = 8;

    /// <summary>
    /// One choice. <paramref name="Note"/> is the small text beside it, <paramref name="Icon"/> draws at
    /// a centre and size, and <paramref name="Mark"/> replaces the initials on a dial.
    /// </summary>
    protected sealed record Choice(string Name, SKColor Color, Func<string> Note, Action<KeyCanvas, float, float, float>? Icon = null, string? Mark = null);

    /// <summary>The choices. Must stay the same once it isn't empty, so nothing moves under the user's hand.</summary>
    protected abstract IReadOnlyList<Choice> Choices { get; }

    /// <summary>Above a list.</summary>
    protected virtual string Heading => Title;

    /// <summary>Shown while there is nothing to choose.</summary>
    protected abstract string EmptyText { get; }

    protected int Index { get; set; }

    private bool _turned;

    public override bool Round => Look == Dial;
    public override SKSize Size => Round ? new(300, 300) : new(330, 286);

    internal string? Selected => Choices is { Count: > 0 } items ? items[Index].Name : null;

    public override void Turn(int delta)
    {
        if (Choices.Count is not (> 0 and var count))
            return;
        _turned = true;
        Index = ((Index + delta) % count + count) % count;
    }

    /// <summary>Running out of time without a turn only closes; a press takes what is highlighted.</summary>
    public override Func<Task>? Choose(bool pressed) => Choices.Count > 0 && (_turned || pressed) ? Take(Index) : null;

    /// <summary>The work for a choice, or null if there is nothing to do.</summary>
    protected abstract Func<Task>? Take(int index);

    public override void Draw(KeyCanvas canvas)
    {
        var items = Choices;
        if (items.Count == 0)
        {
            var y = Size.Height / 2;
            foreach (var line in canvas.Wrap(EmptyText, Size.Width - 90, 16, 3, FontWeight.SemiBold))
            {
                canvas.Text(line, Size.Width / 2, y, 16, Theme.Dim, FontWeight.SemiBold);
                y += 22;
            }
            return;
        }
        if (Round)
            DrawDial(canvas, items);
        else
            DrawList(canvas, items);
    }

    private static void Faded(KeyCanvas canvas, byte alpha, Action draw)
    {
        using var paint = new SKPaint { Color = SKColors.White.WithAlpha(alpha) };
        canvas.Canvas.SaveLayer(paint);
        draw();
        canvas.Canvas.Restore();
    }

    private void DrawList(KeyCanvas canvas, IReadOnlyList<Choice> items)
    {
        const float left = 12, row = 44, selected = 54;
        var width = Size.Width - 2 * left;
        canvas.Text(Heading, left + 8, 27, 13, Theme.Dim, align: SKTextAlign.Left);
        canvas.Text($"{Index + 1} of {items.Count}", Size.Width - left - 8, 27, 13, Theme.Dim, align: SKTextAlign.Right);

        // The choice stays in the middle and the list moves. Short lists don't repeat.
        var around = Math.Min(2, (items.Count - 1) / 2);
        var extra = items.Count is 2 or 4 ? 1 : 0;
        for (var offset = -around; offset <= around + extra && offset <= 2; offset++)
        {
            var item = items[((Index + offset) % items.Count + items.Count) % items.Count];
            var middle = 40 + 2 * row + selected / 2 + offset switch { 0 => 0, < 0 => offset * row - 5, _ => offset * row + 5 };
            var alpha = Math.Abs(offset) switch { 0 => (byte)255, 1 => (byte)225, _ => (byte)125 };
            if (offset == 0)
            {
                var cartoon = canvas.Preset == KeyStyle.Cartoon;
                var fill = canvas.Preset switch
                {
                    KeyStyle.Cartoon => KeyCanvas.Mix(item.Color, SKColors.White, 0.3f),
                    KeyStyle.Glass => SKColors.White.WithAlpha(44),
                    _ => item.Color.WithAlpha(70),
                };
                if (cartoon)
                    canvas.RoundRect(left + 3, middle - selected / 2 + 4, width - 1, selected, 15, KeyCanvas.Ink);
                canvas.RoundRect(left, middle - selected / 2, width, selected, cartoon ? 15 : 11, fill);
                canvas.RoundRectOutline(left + 1, middle - selected / 2 + 1, width - 2, selected - 2, cartoon ? 14 : 10, cartoon ? 3.5f : canvas.Preset == KeyStyle.Glass ? 1.5f : 2,
                    canvas.Preset switch { KeyStyle.Cartoon => KeyCanvas.Ink, KeyStyle.Glass => SKColors.White.WithAlpha(150), _ => item.Color });
            }
            if (item.Icon is null)
                Faded(canvas, alpha, () =>
                {
                    if (canvas.Preset == KeyStyle.Cartoon)
                        canvas.Circle(left + 19, middle, 10, KeyCanvas.Ink);
                    canvas.Circle(left + 19, middle, 7, item.Color);
                });
            else
                Faded(canvas, alpha, () => item.Icon(canvas, left + 20, middle, 20));
            var note = item.Note();
            var noteWidth = note.Length == 0 ? 0 : canvas.Measure(note, 13) + 12;
            var weight = offset == 0 ? FontWeight.SemiBold : FontWeight.Regular;
            canvas.Text(canvas.Fit(item.Name, width - 38 - 14 - noteWidth, 16, weight), left + 38, middle + 5.5f, 16,
                (offset == 0 ? Theme.Text : Theme.Dim).WithAlpha(alpha), weight, SKTextAlign.Left);
            if (note.Length > 0)
                canvas.Text(note, Size.Width - left - 14, middle + 4.5f, 13, Theme.Dim.WithAlpha(alpha), align: SKTextAlign.Right);
        }
    }

    private void DrawDial(KeyCanvas canvas, IReadOnlyList<Choice> items)
    {
        var middle = Size.Width / 2;
        var first = Index / PerDial * PerDial;
        var count = Math.Min(PerDial, items.Count - first);
        for (var i = 0; i < count; i++)
        {
            var item = items[first + i];
            var chosen = first + i == Index;
            var angle = (i / (float)count * 360 - 90) * MathF.PI / 180;
            var (x, y) = (middle + 112 * MathF.Cos(angle), middle + 112 * MathF.Sin(angle));
            var cartoon = canvas.Preset == KeyStyle.Cartoon;
            var color = chosen ? item.Color : cartoon ? KeyCanvas.Mix(item.Color, SKColors.White, 0.35f) : KeyCanvas.Mix(new SKColor(0x10, 0x14, 0x1D), item.Color, 0.6f);
            if (chosen && cartoon)
                canvas.Circle(x + 3, y + 4, 31, KeyCanvas.Ink);
            if (chosen || cartoon)
                canvas.Circle(x, y, chosen ? cartoon ? 31 : 30 : 26, cartoon ? KeyCanvas.Ink : SKColors.White);
            if (item.Icon is { } icon)
            {
                // Icons have their own colour, so they sit on a dark circle with a coloured ring.
                if (cartoon)
                    canvas.Circle(x, y, chosen ? 27 : 23, KeyCanvas.Mix(item.Color, SKColors.White, chosen ? 0.25f : 0.6f));
                else
                {
                    canvas.Circle(x, y, chosen ? 27 : 23, canvas.Preset == KeyStyle.Glass && chosen ? KeyCanvas.Mix(new SKColor(0x10, 0x14, 0x1D), item.Color, 0.7f) : canvas.Raised);
                    canvas.Arc(x, y, chosen ? 26 : 22, 0, 359.9f, 2, color);
                }
                Faded(canvas, chosen || cartoon ? (byte)255 : (byte)170, () => icon(canvas, x, y, chosen ? 28 : 23));
                continue;
            }
            canvas.Circle(x, y, chosen ? 27 : 23, color);
            var ink = color.Red * 0.3f + color.Green * 0.59f + color.Blue * 0.11f > (cartoon ? 125 : 165) ? new SKColor(0x10, 0x14, 0x1D) : SKColors.White;
            canvas.Text(item.Mark ?? Initials(item.Name), x, y + (chosen ? 6 : 5), chosen ? 17 : 15, ink, FontWeight.Bold, exactColor: true);
        }
        var current = items[Index];
        var lines = canvas.Wrap(current.Name, 144, 17, 2, FontWeight.SemiBold);
        var note = current.Note();
        if (note.Length == 0 && items.Count > PerDial)
            note = $"{Index + 1} of {items.Count}";
        var top = middle + 6 - (lines.Count - 1) * 11 - (note.Length > 0 ? 9 : 0);
        foreach (var line in lines)
        {
            canvas.Text(canvas.Fit(line, 150, 17, FontWeight.SemiBold), middle, top, 17, Theme.Text, FontWeight.SemiBold);
            top += 22;
        }
        if (note.Length > 0)
            canvas.Text(note, middle, top - 1, 13, Theme.Dim);
    }

    /// <summary>"Web Shop" → "WS", "Admin" → "A": two letters tell more projects apart.</summary>
    internal static string Initials(string name)
    {
        var words = name.Split([' ', '-', '_', '/', '.'], StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).ToList();
        return words.Count == 0 ? "?" : string.Concat(words.Take(2).Select(w => char.ToUpperInvariant(w[0])));
    }
}
