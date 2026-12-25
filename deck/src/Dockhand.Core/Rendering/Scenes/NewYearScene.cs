using SkiaSharp;

namespace Dockhand.Core.Rendering.Scenes;

/// <summary>Fireworks over a city by the water.</summary>
internal sealed class NewYearScene : HolidayScene
{
    public override SKColor Face => C("#141c44");
    public override SKColor Halo => C("#090e28");
    public override double Still => 3.2;

    private static readonly (double X, double Y, double Reach, string Color, string Second)[] Fireworks =
    [
        (72, 30, 46, "#ffd166", "#ff8fa3"), (322, 62, 58, "#8ecbff", "#ffffff"), (430, 34, 44, "#ffb3e6", "#ffd166"), (196, 26, 42, "#9df0c0", "#ffd166"), (392, 120, 40, "#ffd166", "#ffffff"),
    ];

    private sealed record Paper(double X, double Y, double Size, double Phase, string Color);

    private static readonly Paper[] Confetti = Papers();

    private static Paper[] Papers()
    {
        var dice = new SceneDice(11);
        string[] colors = ["#ffd166", "#ffe9b0", "#ff8fa3", "#8ecbff"];
        return [.. Enumerable.Range(0, 46).Select(_ => new Paper(dice.Next() * Width, dice.Next() * Height, 0.7 + dice.Next() * 0.8, dice.Next() * 7, colors[(int)(dice.Next() * 4)]))];
    }

    protected override void Back(ScenePen pen)
    {
        pen.Sky(0, Height, "#070b22", "#111a48", "#33306e", "#7b4a7c");
        var dice = new SceneDice(21);
        for (var i = 0; i < 50; i++)
            pen.Circle(dice.Next() * Width, dice.Next() * 140, 0.5 + dice.Next() * 0.9, C("#ffffff", 0.3 + dice.Next() * 0.5));
        Houses(pen, "#28285f", 226, 24, 22, 4, lit: false);
        Houses(pen, "#171b45", 246, 28, 26, 8, lit: true);
        pen.At(197, 264, 0.74, p =>
        {
            p.Box(-15, -104, 30, 104, C("#1f2352"));
            p.Box(4, -104, 11, 104, C("#161a40"));
            p.Shape("M-19 -104L0 -140L19 -104Z", C("#2b3070"));
            p.Shape("M5 -131L19 -104H6Z", C("#1b1f4c"));
            p.Line("M0 -140V-149", C("#ffd166"), 2);
            p.Circle(0, -86, 12, C("#ffe9b0"));
            p.Line("M0 -86V-95M0 -86L-2 -93", C("#1f2352"), 2);
        });
        pen.Sky(262, Height, "#1a1f52", "#0b1030");
        var water = new SceneDice(30);
        string[] colors = ["#ffd98a", "#8ecbff", "#ff8fa3"];
        for (var i = 0; i < 60; i++)
            pen.Box(water.Next() * Width, 265 + water.Next() * 42, 6 + water.Next() * 22, 1.6, C(colors[(int)(water.Next() * 3)], 0.16 + water.Next() * 0.35), 1);
    }

    private static void Houses(ScenePen pen, string color, double ground, double narrow, double more, int seed, bool lit)
    {
        var dice = new SceneDice(seed);
        for (double x = -6; x < Width;)
        {
            var w = narrow + dice.Next() * more;
            var top = ground - dice.Next() * 46;
            pen.Box(x, top, w, Height - top, C(color));
            if (dice.Next() > 0.6)
                pen.Shape($"M{x + w * .3} {top}L{x + w / 2} {top - 14}L{x + w * .7} {top}Z", C(color));
            for (var u = x + 5; lit && u < x + w - 6; u += 8)
                for (var v = top + 7; v < 258; v += 10)
                    if (dice.Next() > 0.52)
                        pen.Box(u, v, 3.6, 5, C(dice.Next() > 0.3 ? "#ffd98a" : "#9cc4ff"));
            x += w + 1;
        }
    }

    protected override void Move(ScenePen pen, double t, bool full)
    {
        for (var i = 0; i < Fireworks.Length; i++)
        {
            if (!full && i != 1)
                continue;
            var (x, y, reach, color, second) = Fireworks[i];
            var u = (t + i * 1.25 + 3) % (full ? 5.5 : 8);
            if (u < 0.8)
                Rocket(pen, x, y, u / 0.8, color);
            else if (u < 2.7)
                Burst(pen, x, y, (u - 0.8) / 1.9, reach, color, second);
            if (u is > 0.8 and < 2.2)
                pen.Box(x - reach * 0.6, 276, reach * 1.2, 3, C(color, 0.35 * (1 - (u - 0.8) / 1.4)), 2);
        }
        if (!full)
            return;
        foreach (var paper in Confetti)
        {
            var y = (paper.Y + t * 24 * paper.Size) % (Height + 10) - 5;
            var x = paper.X + Math.Sin(t * 1.4 + paper.Phase) * 8;
            if (!pen.Sees(x, y, 4))
                continue;
            pen.Canvas.Save();
            pen.Canvas.Translate((float)x, (float)y);
            pen.Canvas.RotateRadians((float)(paper.Phase + t * 1.5));
            pen.Canvas.Scale(1, (float)(0.25 + 0.75 * Math.Abs(Math.Cos(t * 3 + paper.Phase))));
            pen.Box(-2.5, -1.8, 5, 3.6, C(paper.Color));
            pen.Canvas.Restore();
        }
    }

    public override bool Passes(double t) => (t + 1.25 + 3) % 8 < 2.8;

    private static void Rocket(ScenePen pen, double x, double y, double p, string color)
    {
        var now = Height - 40 - (Height - 40 - y) * (1 - (1 - p) * (1 - p));
        pen.Line(x, now + 22, x, now + 4, C(color, 0.5), 2);
        pen.Circle(x, now, 2.4, C("#fff4cf"));
    }

    private static void Burst(ScenePen pen, double x, double y, double p, double reach, string color, string second, int rays = 16)
    {
        if (!pen.Sees(x, y, reach * 1.4))
            return;
        var out1 = 1 - Math.Pow(1 - p, 3);
        var alpha = p < 0.55 ? 1 : 1 - (p - 0.55) / 0.45;
        if (p < 0.5)
            pen.Glow(x, y, reach * 1.3, C(color, 0.3 * (1 - p * 2)));
        for (var i = 0; i < rays; i++)
        {
            foreach (var (share, tone) in new[] { (1.0, color), (0.6, second) })
            {
                var inner = share < 1;
                var angle = i * 2 * Math.PI / rays + (inner ? 0.2 : 0);
                var (far, fall) = (reach * out1 * share, 20 * p * p);
                var near = far * (0.55 + 0.4 * p);
                var (px, py) = (x + far * Math.Cos(angle), y + far * Math.Sin(angle) + fall);
                pen.Line(x + near * Math.Cos(angle), y + near * Math.Sin(angle) + fall * 0.6, px, py, C(tone, alpha * 0.75), inner ? 1.6 : 2.2);
                pen.Circle(px, py, inner ? 1.6 : 2.4, Mix(tone, "#ffffff", 0.45).WithAlpha((byte)(255 * alpha)));
            }
        }
    }

    protected override void Trim(ScenePen pen, int key, double t, bool full, double poke)
    {
        pen.Line("M-2 5Q72 25 146 5", C("#e8cf94"), 1.6);
        static double Rope(double x) => 5 + 10 * (1 - Math.Pow((x - 72) / 74, 2));
        string[] colors = ["#ffd166", "#e85d75", "#5aa9e6", "#fff1cf"];
        var n = 0;
        foreach (var x in new[] { 8, 37, 66, 95, 124 })
        {
            var (a, b, c) = (Rope(x), Rope(x + 20), Rope(x + 10));
            pen.Shape($"M{x} {a}L{x + 20} {b}L{x + 11} {c + 19}Z", C(colors[(n++ + key) % 4]));
            pen.Shape($"M{x + 11} {c}L{x + 20} {b}L{x + 11} {c + 19}Z", C("#0a0f2a", 0.22));
        }
    }

    protected override void Poke(ScenePen pen, int key, double p) => Burst(pen, 72, 66, p, 70, "#ffd166", "#ffffff", 20);
}
