using SkiaSharp;

namespace Dockhand.Core.Rendering.Scenes;

/// <summary>A haunted house under a full moon, with bats, pumpkins and a ghost.</summary>
internal sealed class HalloweenScene : HolidayScene
{
    public override SKColor Face => C("#2a1645");
    public override SKColor Halo => C("#150a26");

    private static readonly (double X, double Y, double W, double H)[] Windows = [(-34, -36, 10, 14), (2, -62, 11, 17), (36, -34, 12, 15), (-32, -14, 9, 10)];

    // Every how many seconds bats fly past, how long it takes, when, how high, how much up and down, how big.
    private static readonly (double Every, double Takes, double Offset, double Y, double Swing, double Size)[] Flights = [(9, 5, 0, 60, 30, 0.95), (11, 6, 4, 30, 24, 0.7), (13, 7, 8, 104, 34, 0.8)];

    protected override void Back(ScenePen pen)
    {
        pen.Sky(0, Height, "#150b2e", "#3a1b5c", "#7a2c5a", "#c2541f");
        var dice = new SceneDice(3);
        for (var i = 0; i < 46; i++)
            pen.Circle(dice.Next() * Width, dice.Next() * 130, 0.6 + dice.Next() * 0.9, C("#ffe9c9", 0.35 + dice.Next() * 0.5));

        pen.Glow(321, 44, 120, C("#ffdf9a", 0.42));
        pen.Circle(321, 44, 47, C("#ffe7ae"));
        pen.Canvas.Save();
        using (var moon = new SKPath())
        {
            moon.AddCircle(321, 44, 47);
            pen.Canvas.ClipPath(moon, antialias: true);
        }
        pen.Circle(335, 56, 47, C("#f3cf86"));
        pen.Circle(317, 40, 45, C("#ffeec2"));
        foreach (var (x, y, r) in new[] { (300, 30, 8), (340, 62, 10), (318, 68, 6), (345, 30, 5), (305, 54, 4) })
            pen.Circle(x, y, r, C("#ecd08c"));
        pen.Canvas.Restore();
        foreach (var (x, y, w) in new[] { (20.0, 64.0, 110.0), (232, 92, 130), (380, 20, 100), (150, 118, 90) })
            pen.Shape($"M{x} {y}C{x + w * .2} {y - 12} {x + w * .35} {y - 3} {x + w * .5} {y - 10}C{x + w * .7} {y - 16} {x + w * .8} {y - 2} {x + w} {y}C{x + w * .7} {y + 6} {x + w * .3} {y + 6} {x} {y}Z", C("#5b2f74", 0.6));

        pen.Hills(C("#4a1f4f"), (0, 232), (90, 206), (190, 238), (300, 214), (400, 236), (Width, 212));
        pen.Hills(C("#2b1238"), (0, 250), (70, 238), (170, 262), (280, 246), (380, 262), (Width, 244));
        pen.At(56, 246, 1, House);
        var tree = C("#140a22");
        pen.Line("M462 300C458 262 468 240 458 214C452 196 456 180 446 166", tree, 9);
        pen.Line("M459 218C446 206 436 208 424 194M456 194C466 184 470 176 478 168M463 246C450 240 444 242 436 232", tree, 4.5);
        pen.Line("M424 194C418 188 418 182 410 180M432 200C426 204 420 202 414 206M446 166C442 156 446 150 440 142M446 166C452 158 456 158 460 148", tree, 2.4);
        pen.Hills(tree, (0, 286), (110, 276), (230, 292), (340, 280), (Width, 290));
        foreach (var (x, y, size) in new[] { (186, 284, 1.0), (296, 282, 0.9), (214, 290, 0.75) })
        {
            pen.At(x, y, size, p =>
            {
                p.Shape("M-13 4V-20C-13 -34 13 -34 13 -20V4Z", C("#6a5580"));
                p.Shape("M6 4V-28C11 -26 13 -24 13 -20V4Z", C("#4b3a62"));
                p.Line("M-5 -20H4M-.5 -25V-12", C("#3a2b50"), 2);
            });
        }
        var fence = C("#0e0619");
        for (var x = 338; x < 440; x += 13)
            pen.Line(x, 292, x, 258, fence, 3);
        pen.Line("M334 270H440M334 284H440", fence, 2.4);
    }

    private static void House(ScenePen pen)
    {
        var (wall, light, line) = (C("#160b26"), C("#291640"), C("#0d0618"));
        pen.Shape("M-44 0V-46L-50 -46L-26 -76L-8 -56V-70H-12L8 -108L28 -70H24V-44H30L46 -62L62 -44H57V0Z", wall);
        pen.Shape("M34 -60V-76H42V-52Z M8 -106V-120", wall);
        pen.Line("M8 -106V-122M3 -117H13", wall, 2);
        pen.Shape("M-44 -46L-26 -70L-10 -50V0H-16V-46Z M-8 -70L8 -101L13 -92L2 -70Z", light);
        pen.Line("M-50 -46H-8M-12 -70H28M24 -44H62", line, 1.5);
        pen.Box(-7, -20, 15, 20, C("#0b0514"));
    }

    protected override void Move(ScenePen pen, double t, bool full)
    {
        for (var i = 0; i < Windows.Length; i++)
        {
            var (x, y, w, h) = (56 + Windows[i].X, 246 + Windows[i].Y, Windows[i].W, Windows[i].H);
            if (!pen.Sees(x, y, 40))
                continue;
            var on = !full || Math.Sin(t * 0.9 + i * 2.1) > -0.5;
            pen.Box(x, y, w, h, on ? C("#ffb52e") : C("#3a2147"), i == 1 ? 5 : 1);
            if (on)
                pen.Glow(x + w / 2, y + h / 2, 17, C("#ff9d2e", 0.32));
            pen.Line(x + w / 2, y, x + w / 2, y + h, C("#160b26"), 1.6);
            pen.Line(x, y + h / 2, x + w, y + h / 2, C("#160b26"), 1.6);
        }
        foreach (var (y, speed, alpha) in new[] { (262.0, 9.0, 0.2), (290, -14, 0.24) })
        {
            for (var i = -1; i < 4; i++)
            {
                var x = ((i * 190 + (full ? t : 0) * speed) % 760 + 760) % 760 - 190;
                if (pen.Sees(x + 95, y, 95))
                    pen.Shape($"M{x} {y}C{x + 40} {y - 15} {x + 80} {y - 4} {x + 110} {y - 9}C{x + 150} {y - 13} {x + 170} {y} {x + 190} {y}C{x + 150} {y + 13} {x + 50} {y + 13} {x} {y}Z", C("#c9a9e8", alpha));
            }
        }
        var flame = full ? 0.5 + 0.5 * Math.Sin(t * 7) * Math.Sin(t * 3.1) : 0.6;
        foreach (var (x, y, size) in new[] { (20, 292, 0.72), (152, 290, 0.62), (330, 291, 0.8), (454, 288, 0.85) })
        {
            pen.Glow(x, y, 46 * size, C("#ff9a2a", 0.3 + 0.2 * flame));
            if (pen.Sees(x, y, 40 * size))
                pen.At(x, y, size, p => Pumpkin(p, flame));
        }
        foreach (var (every, takes, offset, y, swing, size) in full ? Flights : [(14, 5, 0, 60, 30, 0.95)])
        {
            if (Pass(t, every, takes, offset) is not (>= 0 and var p))
                continue;
            var left = offset == 4;
            for (var n = 0; n < 3; n++)
            {
                var x = (left ? 1 - p : p) * (Width + 160) - 80 - n * 26 * (left ? -1 : 1);
                var high = y + swing * Math.Sin(p * 7 + n * 0.8) + n * 9;
                if (pen.Sees(x, high, 34))
                    pen.At(x, high, size - n * 0.14, b => Bat(b, Math.Sin(t * 13 + n)));
            }
        }
        if (Ghosts(t, full) is >= 0 and var g)
            pen.At(150 + g * 190, 216 - 26 * Math.Sin(g * 6), 0.78, p => Ghost(p, 0.9 * Math.Sin(g * Math.PI), t));
    }

    private static double Ghosts(double t, bool full) => full ? Pass(t, 16, 9, 6) : Pass(t, 28, 8, 20);

    public override bool Passes(double t) => Pass(t, 14, 5) >= 0 || Ghosts(t, false) >= 0;

    private static void Pumpkin(ScenePen pen, double flame)
    {
        pen.Line("M0 -19C0 -27 4 -30 9 -31", C("#4d5a1c"), 5);
        pen.Oval(0, 0, 29, 21, C("#a8420c"));
        pen.Oval(-15, 0, 13, 21, C("#c9540f"));
        pen.Oval(15, 0, 13, 21, C("#c9540f"));
        pen.Oval(0, 0, 14, 21, C("#ee7418"));
        pen.Oval(-7, -12, 5, 3, C("#ffb25c", 0.55), -0.5);
        pen.Shape("M-15 -4L-9 -13L-4 -4Z M15 -4L9 -13L4 -4Z M-3 1L0 -4L3 1Z M-19 4C-12 8 12 8 19 4C15 15 8 17 4 16L3 12L-2 12L-3 16.5C-10 16 -16 13 -19 4Z", Mix("#ffb01f", "#fff2a0", flame));
    }

    private static void Bat(ScenePen pen, double wings)
    {
        var body = C("#120920");
        foreach (var side in new[] { 1, -1 })
        {
            pen.Canvas.Save();
            pen.Canvas.Scale(side, 1);
            pen.Canvas.RotateRadians((float)(-wings * 0.7));
            pen.Shape("M0 -3C5 -5 9 -12 17 -13C24 -13 29 -8 32 -1C27 -3 24 -2 22 3C19 -1 15 -1 13 5C10 1 5 1 0 6Z", body);
            pen.Canvas.Restore();
        }
        pen.Shape("M-4 -3L-5 -10L-1.5 -6.5H1.5L5 -10L4 -3C5 4 2 9 0 10C-2 9 -5 4 -4 -3Z", body);
        pen.Circle(-1.7, -3, 0.9, C("#ffc24a"));
        pen.Circle(1.7, -3, 0.9, C("#ffc24a"));
    }

    private static void Ghost(ScenePen pen, double alpha, double t)
    {
        var k = Math.Sin(t * 3) * 2;
        pen.Shape($"M-17 24C-19 -4 -14 -24 0 -24C14 -24 19 -4 17 24C{13 + k} 17 {9 + k} 18 6 25C3 18 -3 18 -6 25C{-9 + k} 18 {-13 + k} 17 -17 24Z", C("#efeaff", alpha));
        pen.Shape("M17 24C19 -4 14 -24 0 -24C10 -14 11 8 10 21C12 18 14 18 17 24Z", C("#cfc4ee", alpha));
        pen.Oval(-6, -7, 3, 4.4, C("#1a0f2e", alpha));
        pen.Oval(5, -7, 3, 4.4, C("#1a0f2e", alpha));
        pen.Oval(-0.5, 3, 3.4, 4.6, C("#1a0f2e", alpha));
    }

    private static readonly string Threads = Web();

    private static string Web()
    {
        double[] angles = [0, 0.4, 0.8, 1.18, 1.57];
        var data = string.Concat(angles.Select(a => FormattableString.Invariant($"M0 0L{46 * Math.Cos(a):0.##} {46 * Math.Sin(a):0.##}")));
        foreach (var r in new[] { 13, 24, 35, 45 })
        {
            data += $"M{r} 0";
            for (var i = 1; i < angles.Length; i++)
            {
                var m = (angles[i] + angles[i - 1]) / 2;
                data += FormattableString.Invariant($"Q{r * .8 * Math.Cos(m):0.##} {r * .8 * Math.Sin(m):0.##} {r * Math.Cos(angles[i]):0.##} {r * Math.Sin(angles[i]):0.##}");
            }
        }
        return data;
    }

    private static void Web(ScenePen pen, bool right, double size) =>
        pen.At(right ? KeyCanvas.Size : 0, 0, size, p => p.Line(Threads, C("#e9e2ff", 0.62), 1.3 / size), right ? -1 : 1);

    private static void Slime(ScenePen pen, double drop)
    {
        var (a, b) = (24 + drop, 34 + drop);
        FormattableString shape = $"M0 0H144V9C140 9 139 13 138 20C137 28 130 28 129 20C128 12 124 10 119 10C113 10 113 14 112 19C111 24 105 24 104 18C103 11 96 8 84 8C70 8 66 9 64 14C62 18 57 18 55 13C53 9 47 9 43 9C38 9 37 16 36 {a}C35 {b} 27 {b} 26 {a}C25 14 22 9 14 9C9 9 9 14 7 18C5 20 1 19 0 15Z";
        pen.Shape(shape, C("#4f8a1d"));
        pen.At(0, -3, 1, p => p.Shape(shape, C("#8fd12f")));
        pen.Circle(31, 22 + drop, 2, C("#dcff9a"));
        pen.Circle(133, 14, 1.8, C("#dcff9a"));
        pen.Box(46, 2, 30, 2, C("#c9f57a"), 1);
    }

    private static void Spider(ScenePen pen, double x, double length)
    {
        pen.Line(x, 0, x, length - 6, C("#e9e2ff", 0.7), 1.2);
        pen.At(x, length, 1, p =>
        {
            var body = C("#0d0717");
            p.Line("M-3 -1C-9 -8 -12 -5 -13 1M-3 1C-9 -2 -12 2 -12 7M-3 3C-8 3 -9 7 -8 11M3 -1C9 -8 12 -5 13 1M3 1C9 -2 12 2 12 7M3 3C8 3 9 7 8 11", body, 2);
            p.Circle(0, 3, 6.5, body);
            p.Circle(0, -4, 4, body);
            p.Circle(-1.5, -4.5, 1.1, C("#ff8a2a"));
            p.Circle(1.5, -4.5, 1.1, C("#ff8a2a"));
        });
    }

    protected override void Trim(ScenePen pen, int key, double t, bool full, double poke)
    {
        switch (key)
        {
            case 0:
                Web(pen, false, 0.95);
                break;
            case 1:
                Slime(pen, full ? 4 + 4 * Math.Sin(t * 1.1) : 5);
                break;
            case 2:
                Web(pen, true, 0.72);
                Spider(pen, 22, full ? 30 + 12 * Math.Sin(t * 0.8) : 34);
                break;
            case 3:
                Web(pen, true, 0.8);
                break;
            case 4:
                Web(pen, false, 0.62);
                break;
            default:
                Slime(pen, full ? 4 + 4 * Math.Sin(t * 0.9 + 2) : 4);
                break;
        }
    }

    /// <summary>A ghost looks out.</summary>
    protected override void Poke(ScenePen pen, int key, double p)
    {
        var up = Math.Sin(p * Math.PI);
        pen.At(72, 160 - 88 * up, 1.9, g => Ghost(g, Math.Min(1, up * 1.5) * 0.94, p * 5));
    }
}
