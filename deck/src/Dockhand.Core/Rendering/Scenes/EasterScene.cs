using SkiaSharp;

namespace Dockhand.Core.Rendering.Scenes;

/// <summary>A spring meadow with painted eggs, butterflies and a bunny.</summary>
internal sealed class EasterScene : HolidayScene
{
    public override SKColor Face => C("#bfe3ea");
    public override SKColor Halo => C("#f3fbef");

    protected override void Back(ScenePen pen)
    {
        pen.Sky(0, Height, "#8fd0ea", "#c4e8f0", "#fdf3d4");
        pen.Glow(320, 64, 110, C("#fff3b8", 0.9));
        pen.Circle(320, 64, 24, C("#ffe27a"));
        pen.Circle(317, 61, 21, C("#ffee9f"));
        pen.Hills(C("#a9d58e"), (0, 214), (100, 186), (210, 216), (330, 190), (Width, 218));
        pen.Hills(C("#8cc46d"), (0, 250), (110, 232), (220, 254), (340, 230), (Width, 250));
        pen.At(392, 240, 1, p => Tree(p, "#fbd3de", "#f7b3c8"));
        pen.At(54, 236, 0.8, p => Tree(p, "#fbe3ea", "#ffffff"));
        pen.Hills(C("#6fae4c"), (0, 284), (120, 270), (240, 288), (360, 268), (Width, 284));
    }

    private static void Tree(ScenePen pen, string light, string pink)
    {
        pen.Box(-3, -26, 6, 28, C("#7a563d"));
        pen.Circle(-14, -34, 15, C(light));
        pen.Circle(13, -36, 16, C(pink));
        pen.Circle(0, -50, 17, C(light));
        pen.Circle(-4, -34, 14, C(pink));
    }

    protected override void Move(ScenePen pen, double t, bool full)
    {
        foreach (var (start, y, w, speed) in new[] { (40.0, 58.0, 60.0, 5.0), (260, 30, 74, 3.5), (420, 96, 54, 6) })
        {
            var x = full ? (start + t * speed) % (Width + 120) - 60 : start;
            pen.Box(x - w / 2, y, w, 13, SKColors.White, 7);
            pen.Circle(x - w * 0.15, y, 11, SKColors.White);
            pen.Circle(x + w * 0.14, y - 3, 14, SKColors.White);
        }
        if (Bunnies(t, full) is >= 0 and var b)
        {
            var x = -40 + b * (Width + 80);
            if (pen.Sees(x, 270, 50))
                Bunny(pen, x, 292, b * Math.PI * 9);
        }
        foreach (var (x, y, size, turn, color, second, kind) in new[]
        {
            (16, 292, 0.8, -0.25, "#ff9fb6", "#fff3f6", 0), (44, 298, 0.62, 0.2, "#ffd35c", "#e9688a", 1), (140, 294, 0.62, 0.15, "#8fc7f2", "#ffffff", 2), (188, 296, 0.72, -0.2, "#c7a6ee", "#ffe27a", 1),
            (302, 294, 0.7, 0.15, "#ffb26b", "#fff3dc", 2), (346, 296, 0.66, -0.15, "#8fd9b2", "#ffffff", 0), (462, 292, 0.84, 0.2, "#ff9fb6", "#ffe27a", 2),
        })
        {
            if (pen.Sees(x, y, 26 * size))
                Egg(pen, x, y, size, turn, color, second, kind);
        }
        var dice = new SceneDice(14);
        for (var x = 0; x < Width; x += 5)
        {
            var (length, green, lean) = (8 + dice.Next() * 13, dice.Next() > 0.5 ? "#4e9436" : "#62a944", dice.Next() * 4 - 2);
            if (pen.Sees(x, 300, 16))
                pen.Line($"M{x} 312Q{x} {312 - length * .6} {x + (full ? Math.Sin(t * 1.6 + x * .05) * 3 : 0) + lean} {312 - length}", C(green), 2.6);
        }
        if (!full)
            return;
        foreach (var (offset, color, y, size) in new[] { (0, "#ff8a5c", 50, 1.0), (9, "#7a6be0", 216, 0.8) })
        {
            var x = (t * 22 + offset * 30) % (Width + 80) - 40;
            var high = y + 18 * Math.Sin(t * 1.3 + offset);
            if (pen.Sees(x, high, 18))
                pen.At(x, high, size, p => Butterfly(p, t * 8 + offset, color));
        }
    }

    private static double Bunnies(double t, bool full) => full ? Pass(t, 12, 8, 4) : Pass(t, 16, 8, 6);

    public override bool Passes(double t) => Bunnies(t, false) >= 0;

    private static void Egg(ScenePen pen, double x, double y, double size, double turn, string color, string second, int kind) => pen.At(x, y, size, p =>
    {
        p.Canvas.RotateRadians((float)turn);
        p.Canvas.Save();
        using (var shell = SKPath.ParseSvgPathData("M0 -21C11 -21 17 -4 17 4C17 14 10 20 0 20C-10 20 -17 14 -17 4C-17 -4 -11 -21 0 -21Z"))
            p.Canvas.ClipPath(shell, antialias: true);
        p.Box(-20, -24, 40, 48, C(color));
        switch (kind)
        {
            case 0:
                p.Box(-20, -6, 40, 5, C(second));
                p.Box(-20, 6, 40, 5, C(second));
                p.Line("M-20 3L-14 0L-8 3L-2 0L4 3L10 0L16 3L22 0", SKColors.White, 2);
                break;
            case 1:
                foreach (var (dx, dy) in new[] { (-9, -8), (3, -13), (9, -2), (-3, 2), (-12, 8), (6, 11) })
                    p.Circle(dx, dy, 3.4, C(second));
                break;
            default:
                p.Line("M-20 -8Q-14 -14 -8 -8T4 -8T16 -8T28 -8M-20 6Q-14 0 -8 6T4 6T16 6T28 6", C(second), 4);
                break;
        }
        p.Oval(15, 4, 12, 30, C("#1d3a2a", 0.16), 0.2);
        p.Canvas.Restore();
        p.Oval(-7, -9, 2.6, 5, C("#ffffff", 0.7), 0.4);
    });

    private static void Bunny(ScenePen pen, double x, double y, double hop) => pen.At(x, y - Math.Abs(Math.Sin(hop)) * 13, 0.86, p =>
    {
        var r = Math.Cos(hop) * 0.12;
        p.Canvas.RotateRadians((float)-r);
        var (fur, shade) = (C("#fffaf2"), C("#dfd0c0"));
        p.Shape("M8 -34C8 -48 12 -58 17 -56C21 -54 18 -42 14 -32Z", shade);
        p.Shape("M2 -34C-1 -48 2 -59 7 -58C12 -56 11 -43 9 -32Z", fur);
        p.Shape("M4 -37C3 -46 4 -53 6.5 -53C9 -52 8 -43 7 -36Z", C("#f5b6bd"));
        p.Circle(-22, -10, 6.5, fur);
        p.Shape("M-20 -4C-22 -20 -8 -27 4 -22C14 -18 16 0 8 0H-14C-18 0 -20 -1 -20 -4Z", shade);
        p.Shape("M-21 -7C-20 -22 -6 -27 4 -22C10 -17 8 -6 0 -4H-16C-19 -4 -21 -5 -21 -7Z", fur);
        p.Circle(10, -27, 11, fur);
        p.Circle(14, -29, 1.7, C("#2a2320"));
        p.Circle(20.5, -26, 1.8, C("#e98b95"));
        p.Line(-8, -2, -14 - 48 * r, 0, fur, 5);
        p.Line(8, -5, 13 + 48 * r, 0, fur, 5);
    });

    private static void Butterfly(ScenePen pen, double wings, string color)
    {
        var open = 0.35 + 0.65 * Math.Abs(Math.Cos(wings));
        foreach (var side in new[] { 1, -1 })
        {
            pen.At(0, 0, 1, p =>
            {
                p.Shape("M0 0C3 -11 15 -13 15 -5C15 1 7 3 0 1Z M0 1C7 2 11 6 9 10C6 13 1 8 0 1Z", C(color));
                p.Circle(10, -6, 2, C("#fff6da"));
            }, side * open);
        }
        pen.Line(0, -4, 0, 6, C("#3a2a2a"), 2);
    }

    protected override void Trim(ScenePen pen, int key, double t, bool full, double poke) => pen.At(key % 2 == 1 ? KeyCanvas.Size : 0, 0, 1, p =>
    {
        p.Line("M-4 6C14 12 30 8 50 13C62 16 70 11 82 14", C("#6d4a35"), 4);
        p.Line("M26 10C31 17 33 20 40 24M50 13C56 8 62 5 68 4", C("#6d4a35"), 2.4);
        p.Shape("M40 24C47 20 53 23 55 30C47 32 42 30 40 24Z M82 14C88 8 95 9 99 14C93 20 87 19 82 14Z", C("#6fae45"));
        var n = 0;
        foreach (var (x, y, r) in new[] { (10, 8, 5), (26, 11, 4), (66, 6, 4.5), (52, 16, 5.5), (39, 8, 3.6) })
        {
            var petal = C(n++ % 2 == 1 ? "#fff3f6" : "#f9b9cb");
            for (var i = 0; i < 5; i++)
                p.Circle(x + r * Math.Cos(i * 1.257 - 1.57), y + r * Math.Sin(i * 1.257 - 1.57), r * 0.72, petal);
            p.Circle(x, y, r * 0.55, C("#e9688a"));
        }
    }, key % 2 == 1 ? -1 : 1);

    /// <summary>A chick hatches.</summary>
    protected override void Poke(ScenePen pen, int key, double p)
    {
        var up = Math.Sin(Math.Min(1, p * 1.05) * Math.PI);
        pen.At(72, 178 - 88 * up, 2.1, c =>
        {
            c.Shape("M-17 5C-24 2 -25 10 -18 13Z M17 5C24 2 25 10 18 13Z", C("#eab92f"));
            c.Circle(0, 4, 17, C("#ffd84d"));
            c.Circle(-3, 1, 14, C("#ffe680"));
            c.Circle(-5, -1, 2.2, C("#2a2320"));
            c.Circle(6, -1, 2.2, C("#2a2320"));
            c.Shape("M-3 4L.5 9L4 4Z", C("#f08a24"));
            c.Line("M0 -13C-2 -18 1 -20 3 -19", C("#ffd84d"), 3);
        });
        Egg(pen, 72, 222 - 32 * up, 3, 0, "#8fc7f2", "#ffffff", 0);
    }
}
