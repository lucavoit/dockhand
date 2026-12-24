using SkiaSharp;

namespace Dockhand.Core.Rendering.Scenes;

/// <summary>A snowy village at night, with lights along every key and a sleigh that passes the moon.</summary>
internal sealed class ChristmasScene : HolidayScene
{
    public override SKColor Face => C("#16305a");
    public override SKColor Halo => C("#0a1a3a");

    private static readonly string[] Bulbs = ["#ffd35c", "#7fd4ff", "#ff6b57", "#8be28f"];

    private sealed record Flake(double X, double Y, int Depth, double Phase, double Size);

    private static readonly Flake[] Snow = Flakes();

    private static Flake[] Flakes()
    {
        var dice = new SceneDice(5);
        return [.. Enumerable.Range(0, 74).Select(i => new Flake(dice.Next() * Width, dice.Next() * Height, i % 3, dice.Next() * 7, 0.8 + dice.Next() * 0.5))];
    }

    protected override void Back(ScenePen pen)
    {
        pen.Sky(0, Height, "#081533", "#12305f", "#2a5688", "#5f8fb5");
        var dice = new SceneDice(9);
        for (var i = 0; i < 60; i++)
            pen.Circle(dice.Next() * Width, dice.Next() * 150, 0.6 + dice.Next() * 1.1, C("#ffffff", 0.35 + dice.Next() * 0.6));

        pen.Glow(156, 40, 90, C("#fff3cf", 0.32));
        pen.Circle(156, 40, 34, C("#fff6dc"));
        pen.Canvas.Save();
        using (var moon = new SKPath())
        {
            moon.AddCircle(156, 40, 34);
            pen.Canvas.ClipPath(moon, antialias: true);
        }
        pen.Circle(166, 48, 34, C("#f1e2b8"));
        pen.Circle(153, 37, 33, C("#fff9e8"));
        pen.Circle(146, 28, 5, C("#efe3c2"));
        pen.Circle(166, 50, 6, C("#efe3c2"));
        pen.Canvas.Restore();

        pen.Hills(C("#3c6795"), (0, 196), (80, 168), (160, 190), (260, 158), (370, 192), (Width, 160));
        pen.Shape("M44 176C58 168 74 166 84 168C96 172 104 178 112 182C100 180 92 176 82 178C70 180 60 178 44 176Z M226 166C240 158 256 156 266 158C284 162 296 172 306 176C290 174 280 170 266 170C250 170 240 170 226 166Z", C("#dcecff", 0.55));
        pen.Hills(C("#2b4f7d"), (0, 238), (110, 214), (210, 240), (330, 216), (Width, 236));
        foreach (var (x, y, size) in new[] { (196, 240, 0.42), (222, 244, 0.5), (118, 226, 0.4), (96, 226, 0.5), (300, 232, 0.42), (474, 236, 0.5) })
            pen.At(x, y, size, p => Fir(p, snow: false));
        pen.Hills(C("#7fa6cf"), (0, 268), (90, 252), (200, 276), (300, 256), (400, 270), (Width, 254));
        pen.Hills(C("#dcecfb"), (0, 284), (100, 274), (210, 292), (320, 276), (Width, 284));
        pen.Hills(C("#b7d1ec"), (0, 300), (140, 292), (260, 304), (380, 294), (Width, 300));
        pen.At(28, 272, 0.86, p => Cottage(p, "#c97b4a"));
        pen.At(292, 276, 0.72, p => Cottage(p, "#8f4a4a"));
        pen.At(146, 300, 0.62, p => Fir(p));
        pen.At(438, 300, 1.12, p => Fir(p));
        pen.At(184, 302, 0.5, p => Fir(p));
    }

    private static void Fir(ScenePen pen, bool snow = true)
    {
        pen.Box(-4, -8, 8, 10, C("#3a2418"));
        var layers = new[] { (0, 34, 44, "#0f3a35"), (-22, 28, 38, "#13463d"), (-44, 21, 33, "#175246"), (-64, 14, 26, "#1b5e4f") };
        foreach (var (up, w, h, color) in layers)
        {
            double b = up - 6;
            pen.Shape($"M0 {b - h}C{w * .3} {b - h * .45} {w * .6} {b - 8} {w} {b}C{w * .6} {b + 6} {-w * .6} {b + 6} {-w} {b}C{-w * .6} {b - 8} {-w * .3} {b - h * .45} 0 {b - h}Z", C(color));
            if (snow)
                pen.Shape($"M0 {b - h}C{w * .3} {b - h * .45} {w * .55} {b - 9} {w * .96} {b - 1}C{w * .6} {b - 5} {w * .45} {b - 12} {w * .2} {b - h * .42}C{w * .05} {b - h * .3} {-w * .12} {b - h * .5} 0 {b - h}Z", C("#e8f3ff", 0.92));
        }
    }

    private static readonly (double X, double Y, string Color)[] TreeLights =
        [(-20, -10, "#ffd35c"), (4, -8, "#ff6b57"), (22, -9, "#7fd4ff"), (-11, -29, "#ffd35c"), (13, -30, "#8be28f"), (-5, -48, "#ff6b57"), (9, -51, "#ffd35c"), (1, -68, "#7fd4ff")];

    private static void Lights(ScenePen pen, int blink)
    {
        for (var i = 0; i < TreeLights.Length; i++)
        {
            var (x, y, color) = TreeLights[i];
            var on = (i + blink) % 3 != 0;
            if (on)
                pen.Circle(x, y, 4.5, C(color, 0.3));
            pen.Circle(x, y, 2.4, on ? C(color) : Mix(color, "#0f3a35", 0.55));
        }
        pen.Star(0, -99, 9, C("#ffd35c"));
    }

    private static void Cottage(ScenePen pen, string wall)
    {
        pen.Box(14, -58, 9, 20, C("#5a3a35"));
        pen.Shape("M12 -60C12 -65 25 -65 25 -60V-56H12Z", C("#f2f8ff"));
        pen.Box(-28, -32, 56, 32, C(wall));
        pen.Box(12, -32, 16, 32, Mix(wall, "#0b1530", 0.28));
        pen.Shape("M-35 -29L0 -58L35 -29Z", C("#33405f"));
        pen.Shape("M-37 -27C-39 -32 -35 -34 -31 -37L-4 -60C-1 -62 1 -62 4 -60L31 -37C35 -34 39 -32 37 -27C32 -24 30 -30 25 -30C19 -30 19 -26 13 -26C7 -26 6 -31 0 -31C-6 -31 -8 -25 -14 -26C-19 -26 -20 -31 -26 -30C-31 -29 -33 -24 -37 -27Z", C("#f2f8ff"));
        pen.Box(-6, -20, 12, 20, C("#6b2f22"), 2);
        pen.Circle(3, -9, 1.2, C("#ffd35c"));
        pen.Box(-21, -21, 10, 11, C("#ffc95c"), 1);
        pen.Box(11, -21, 10, 11, C("#ffc95c"), 1);
        pen.Line("M-16 -21V-10M-21 -15.5H-11M16 -21V-10M11 -15.5H21", C("#4a2c22"), 1.3);
    }

    protected override void Move(ScenePen pen, double t, bool full)
    {
        var blink = full ? (int)(t * 2) : 1;
        if (pen.Sees(438, 250, 70))
            pen.At(438, 300, 1.12, p => Lights(p, blink));
        if (pen.Sees(184, 275, 32))
            pen.At(184, 302, 0.5, p => Lights(p, blink + 1));
        for (var n = 0; full && n < 4; n++)
        {
            var p = (t * 0.22 + n / 4.0) % 1;
            pen.Circle(43 + p * 18 + 3 * Math.Sin(p * 6), 222 - p * 44, 3 + p * 7, C("#e6eefb", 0.42 * (1 - p)));
        }
        if (Sleighs(t, full) is >= 0 and var s)
        {
            var (x, y) = (-110 + s * (Width + 200), 74 - 46 * Math.Sin(s * Math.PI * 0.92));
            if (pen.Sees(x + 30, y, 62))
                pen.At(x, y, 0.86, p => Sleigh(p, t));
        }
        if (!full)
            return;
        foreach (var flake in Snow)
        {
            var speed = flake.Depth switch { 0 => 13, 1 => 20, _ => 30 };
            var y = (flake.Y + t * speed * flake.Size) % (Height + 12) - 6;
            var x = ((flake.X + Math.Sin(t * 0.8 + flake.Phase) * 7 + t * 4 * flake.Depth) % Width + Width) % Width;
            pen.Circle(x, y, (flake.Depth switch { 0 => 1.1, 1 => 1.8, _ => 2.7 }) * flake.Size, C("#ffffff", flake.Depth switch { 0 => 0.55, 1 => 0.75, _ => 0.95 }));
        }
    }

    private static double Sleighs(double t, bool full) => full ? Pass(t, 17, 7, 13) : Pass(t, 15, 7, 9);

    public override bool Passes(double t) => Sleighs(t, false) >= 0;

    private static void Sleigh(ScenePen pen, double t)
    {
        var dark = C("#0a1330");
        foreach (var (i, ahead) in new[] { (0, 0), (1, 30) })
        {
            var b = Math.Sin(t * 9 + i * 2) * 2;
            pen.At(ahead + 34, -6 + b, 1, p =>
            {
                p.Shape("M-10 -3C-6 -6 3 -6 7 -5L11 -14L16 -14.5L20 -11L14 -9L11 1C8 4 -6 4 -9 2Z", dark);
                p.Line($"M-8 1L{-13 - b} 9M-5 2L{-3 + b} 11M6 2L{11 + b} 9M8 1L{15 - b} 7M13 -14C12 -19 9 -20 8 -23M14 -14C15 -19 19 -19 20 -23M12 -18L16 -21", dark, 1.6);
            });
        }
        pen.Line("M14 -7C30 -13 60 -12 74 -9", dark, 1.2);
        pen.Shape("M-20 -14C-16 -6 -8 -7 2 -7C10 -7 11 -14 16 -15C17 -6 14 3 4 4H-10C-18 4 -22 -4 -20 -14Z", dark);
        pen.Line("M-18 9H10C16 9 18 6 17 3M-10 4V9M4 4V9", dark, 1.8);
        pen.Circle(-3, -13, 7, dark);
        pen.Circle(-1, -22, 4.5, dark);
        pen.Shape("M-6 -23C-5 -31 1 -30 4 -26L9 -22L3 -23Z", dark);
        pen.Circle(-14, -15, 6, dark);
        pen.Circle(78, -19, 1.8, C("#ff5a4a"));
    }

    protected override void Trim(ScenePen pen, int key, double t, bool full, double poke)
    {
        static double Wire(double x) => 17 + 7 * Math.Sin(Math.PI * x / 144);
        pen.Line("M-2 17C36 26.4 108 26.4 146 17", C("#0c2a26"), 2.4);
        var blink = full ? (int)(t * 1.6) : 0;
        foreach (var (x, n) in new[] { (13, 0), (37, 1), (107, 3), (131, 4) })
        {
            var (color, on, y) = (Bulbs[(n + key) % 4], !full || (n + key * 2 + blink) % 3 != 0, Wire(x));
            if (on)
                pen.Circle(x, y + 7, 10, C(color, 0.28));
            pen.Box(x - 2.5, y - 1, 5, 4, C("#0c2a26"), 1);
            pen.Oval(x, y + 8, 4, 5.5, on ? C(color) : Mix(color, "#0b1a3a", 0.6));
            if (on)
                pen.Circle(x - 1.3, y + 6, 1.2, SKColors.White);
        }
        // After a press the snow falls off, and new snow comes down.
        var drop = poke is < 0 or >= 1 ? 0 : poke < 0.55 ? poke * poke * 560 : -24 * (1 - (poke - 0.55) / 0.45);
        double h = new[] { 12, 15, 11, 14, 12, 16 }[key];
        FormattableString cap = $"M-2 -2H146V{h + 4}C140 {h + 9} 133 {h + 7} 128 {h}C120 {h - 5} 112 {h + 1} 104 {h + 3}C95 {h + 5} 90 {h - 3} 80 {h - 2}C70 {h - 1} 66 {h + 7} 56 {h + 5}C47 {h + 3} 45 {h - 3} 36 {h - 1}C27 {h + 1} 25 {h + 8} 15 {h + 7}C8 {h + 6} 4 {h + 1} -2 {h + 4}Z";
        pen.At(0, drop + 3, 1, p => p.Shape(cap, C("#8fb4dc")));
        pen.At(0, drop, 1, p => p.Shape(cap, C("#f6fbff")));
    }

    protected override void Poke(ScenePen pen, int key, double p)
    {
        var dice = new SceneDice(key + 2);
        for (var n = 0; n < 16; n++)
        {
            var (x, speed) = (dice.Next() * 144, 60 + dice.Next() * 90);
            pen.Circle(x + (dice.Next() - 0.5) * 40 * p, 14 + speed * p + 230 * p * p * dice.Next(), 2 + dice.Next() * 4, C("#ffffff", 1 - p));
        }
    }
}
