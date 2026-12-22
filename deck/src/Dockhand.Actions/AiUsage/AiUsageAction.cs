using System.ComponentModel;
using Dockhand.Core.Actions;
using Dockhand.Core.Rendering;
using SkiaSharp;

namespace Dockhand.Actions.AiUsage;

public sealed class AiUsageSettings
{
    /// <summary>"claude" or "copilot".</summary>
    [Choices("claude", "copilot")]
    public string Provider { get; set; } = "copilot";

    /// <summary>Claude window: "block" (5 h), "today", "week".</summary>
    [Description("Claude window: block = the current 5-hour block, today, or the last 7 days.")]
    [Choices("block", "today", "week")]
    public string ClaudeMetric { get; set; } = "block";

    /// <summary>Claude limit in thousands of tokens; 0 = your previous peak.</summary>
    [Description("Claude limit in thousands of tokens; 0 = your previous peak.")]
    public double ClaudeLimit { get; set; }

    /// <summary>bar, ring, big, battery, segments.</summary>
    [Choices("bar", "ring", "big", "battery", "segments")]
    public string Style { get; set; } = "bar";

    /// <summary>traffic, blue, orange, mono, light.</summary>
    [Choices("traffic", "blue", "orange", "mono", "light")]
    public string Theme { get; set; } = "traffic";
}

/// <summary>ai.usage: Copilot premium requests or Claude Code tokens as a gauge. Press to refresh, or to sign in if Copilot needs it.</summary>
public sealed class AiUsageAction(AiUsageService usage) : DeckAction<AiUsageSettings>
{
    private sealed record Palette(SKColor Bg, SKColor Track, SKColor Text, SKColor Dim, Func<double, SKColor> Color);

    private static SKColor C(string hex) => KeyCanvas.Color(hex);

    private static readonly Dictionary<string, Palette> Themes = new()
    {
        ["traffic"] = new(C("#14161c"), C("#2a2e38"), C("#e5e7eb"), C("#9ca3af"), p => C(p >= 90 ? "#ef4444" : p >= 70 ? "#f59e0b" : "#34d399")),
        ["blue"] = new(C("#0f172a"), C("#1e293b"), C("#e2e8f0"), C("#94a3b8"), p => C(p >= 90 ? "#f87171" : "#38bdf8")),
        ["orange"] = new(C("#1c1410"), C("#3a2a20"), C("#fde8d8"), C("#b8967c"), p => C(p >= 90 ? "#ef4444" : "#fb923c")),
        ["mono"] = new(C("#000000"), C("#333333"), C("#ffffff"), C("#999999"), _ => C("#ffffff")),
        ["light"] = new(C("#f3f4f6"), C("#d1d5db"), C("#111827"), C("#6b7280"), p => C(p >= 90 ? "#dc2626" : p >= 70 ? "#d97706" : "#059669")),
    };

    private sealed record Values(double Pct, string Big, string Amount, string Label, string Reset, SKColor Col);

    private Action? _onChanged;

    public override Task OnAppearAsync()
    {
        _onChanged = Redraw;
        usage.Changed += _onChanged;
        RedrawEvery(TimeSpan.FromMinutes(1)); // the "resets in" countdown
        return Task.CompletedTask;
    }

    public override Task OnDisappearAsync()
    {
        usage.Changed -= _onChanged;
        return Task.CompletedTask;
    }

    public override async Task OnKeyDownAsync()
    {
        await usage.RefreshAsync();
        if (NeedsSignIn(usage.Current))
        {
            _ = usage.SignInAsync(); // takes minutes: don't hold up the key
            return;
        }
        ShowOk();
    }

    private bool NeedsSignIn(UsageSnapshot s) => !IsClaude && s.CopilotNeedsSignIn;

    private bool IsClaude => string.Equals(Settings.Provider, "claude", StringComparison.OrdinalIgnoreCase);

    public override void RenderPlaceholder(KeyCanvas canvas)
    {
        var t = Themes.GetValueOrDefault(Settings.Theme) ?? Themes["traffic"];
        canvas.Surface(null, t.Bg);
        canvas.Text(IsClaude ? "Claude" : "Copilot", KeyCanvas.Center, 30, 20, t.Dim, FontWeight.SemiBold);
        canvas.Text("…", KeyCanvas.Center, 82, 42, t.Text, FontWeight.Bold);
    }

    public override void Render(KeyCanvas canvas)
    {
        var t = Themes.GetValueOrDefault(Settings.Theme) ?? Themes["traffic"];
        var snapshot = usage.Current;
        var (used, limit, label, resets, error) = IsClaude ? Claude(snapshot) : Copilot(snapshot);
        canvas.Surface(null, t.Bg);
        if (NeedsSignIn(snapshot))
        {
            canvas.Text("Copilot", KeyCanvas.Center, 28, 20, t.Dim, FontWeight.SemiBold);
            canvas.Text("Sign in", KeyCanvas.Center, 80, 30, C("#f59e0b"), FontWeight.Bold);
            canvas.Text("press here", KeyCanvas.Center, 114, 16, t.Text);
            return;
        }
        if (error is not null)
        {
            DrawError(canvas, t, error);
            return;
        }

        var pct = limit > 0 ? Math.Min(999, used * 100.0 / limit) : 0;
        var v = new Values(pct,
            limit > 0 ? $"{Math.Round(pct)}%" : Fmt(used),
            limit > 0 ? $"{Fmt(used)} / {Fmt(limit)}" : "unlimited",
            label, UntilReset(resets), t.Color(pct));

        switch (Settings.Style)
        {
            case "ring": Ring(canvas, t, v); break;
            case "big": Big(canvas, t, v); break;
            case "battery": Battery(canvas, t, v); break;
            case "segments": Segments(canvas, t, v); break;
            default: Bar(canvas, t, v); break;
        }
    }

    private (long Used, long Limit, string Label, DateTimeOffset? Resets, string? Error) Claude(UsageSnapshot s)
    {
        if (s.Claude is not { } c)
            return (0, 0, "Claude", null, s.ClaudeError ?? "No data");
        var (window, label) = Settings.ClaudeMetric switch
        {
            "today" => (c.Today, "Claude day"),
            "week" => (c.Week, "Claude 7d"),
            _ => (c.Block, "Claude 5h"),
        };
        var custom = (long)(Settings.ClaudeLimit * 1000);
        return (window.Used, custom > 0 ? custom : window.AutoLimit, label, window.ResetsAt, null);
    }

    private static (long Used, long Limit, string Label, DateTimeOffset? Resets, string? Error) Copilot(UsageSnapshot s) =>
        s.Copilot is { } q
            ? (q.Used, q.Unlimited ? 0 : q.Limit, "Copilot", q.ResetsAt, null)
            : (0, 0, "Copilot", null, s.CopilotError ?? "No data");

    internal static string Fmt(double v) => v switch
    {
        >= 1e6 => (v / 1e6).ToString("0.0") + "M",
        >= 1e4 => Math.Round(v / 1e3) + "k",
        >= 1e3 => (v / 1e3).ToString("0.0") + "k",
        _ => Math.Round(v).ToString(),
    };

    internal static string UntilReset(DateTimeOffset? at)
    {
        if (at is null)
            return "";
        var m = (int)Math.Round((at.Value - DateTimeOffset.Now).TotalMinutes);
        if (m <= 0)
            return "";
        return m >= 1440 ? $"{Math.Round(m / 1440.0)}d" : m >= 60 ? $"{m / 60}h{m % 60:00}" : $"{m}m";
    }

    // ---- styles, ported 1:1 from plugin.js (144×144 logical canvas) ----

    private static void Bar(KeyCanvas g, Palette t, Values v)
    {
        g.Text(v.Label, 72, 26, 20, t.Dim, FontWeight.SemiBold);
        g.Text(v.Big, 72, 70, 42, v.Col, FontWeight.Bold);
        g.RoundRect(16, 82, 112, 10, 5, t.Track);
        if (v.Pct > 0)
            g.RoundRect(16, 82, (float)Math.Max(10, 112 * Math.Min(1, v.Pct / 100)), 10, 5, v.Col);
        g.Text(v.Amount, 72, 114, 17, t.Text);
        if (v.Reset.Length > 0)
            g.Text("resets " + v.Reset, 72, 136, 14, t.Dim);
    }

    private static void Ring(KeyCanvas g, Palette t, Values v)
    {
        const float cx = 72, cy = 68, r = 48;
        g.Arc(cx, cy, r, 0, 360, 12, t.Track);
        if (v.Pct > 0)
            g.Arc(cx, cy, r, -90, (float)(360 * Math.Min(1, v.Pct / 100)), 12, v.Col);
        g.Text(v.Big, cx, cy + 9, 28, t.Text, FontWeight.Bold);
        g.Text(v.Label, cx, cy + 28, 13, t.Dim);
        g.Text(v.Reset.Length > 0 ? $"{v.Amount} · {v.Reset}" : v.Amount, 72, 136, 14, t.Dim);
    }

    private static void Big(KeyCanvas g, Palette t, Values v)
    {
        g.Text(v.Big, 72, 88, v.Big.Length > 3 ? 50 : 58, v.Col, FontWeight.Bold);
        g.Text(v.Label, 72, 36, 20, t.Dim, FontWeight.SemiBold);
        if (v.Reset.Length > 0)
            g.Text(v.Reset, 72, 128, 18, t.Dim);
    }

    private static void Battery(KeyCanvas g, Palette t, Values v)
    {
        const float x = 22, y = 30, w = 100, h = 56;
        g.RoundRect(x + w, y + 16, 8, 24, 3, t.Dim);
        g.RoundRectOutline(x, y, w, h, 8, 4, t.Dim);
        var left = Math.Max(0, 1 - v.Pct / 100);
        if (left > 0)
            g.RoundRect(x + 6, y + 6, (float)Math.Max(8, (w - 12) * left), h - 12, 4, v.Col);
        g.Text(v.Label, 72, 20, 16, t.Dim, FontWeight.SemiBold);
        g.Text($"{Math.Max(0, Math.Round(100 - v.Pct))}% left", 72, 114, 24, t.Text, FontWeight.Bold);
        if (v.Reset.Length > 0)
            g.Text("resets " + v.Reset, 72, 135, 14, t.Dim);
    }

    private static void Segments(KeyCanvas g, Palette t, Values v)
    {
        g.Text(v.Label, 72, 26, 20, t.Dim, FontWeight.SemiBold);
        g.Text(v.Big, 72, 72, 38, t.Text, FontWeight.Bold);
        const int n = 10;
        var filled = (int)Math.Round(Math.Min(1, v.Pct / 100) * n);
        for (var i = 0; i < n; i++)
        {
            var h = 12 + i * 2.2f;
            g.RoundRect(15 + i * 11.5f, 114 - h, 8, h, 2, i < filled ? v.Col : t.Track);
        }
        if (v.Reset.Length > 0)
            g.Text(v.Reset, 72, 138, 13, t.Dim);
    }

    private void DrawError(KeyCanvas g, Palette t, string message)
    {
        g.Text(IsClaude ? "Claude" : "Copilot", 72, 28, 20, t.Dim, FontWeight.SemiBold);
        g.Text("ERROR", 72, 76, 28, C("#ef4444"), FontWeight.Bold);
        g.TextBlock(message, 102, 14, t.Text, 3, 17, maxWidth: 120);
    }
}
