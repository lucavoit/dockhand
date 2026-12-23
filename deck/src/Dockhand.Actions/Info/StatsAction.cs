using System.ComponentModel;
using System.Diagnostics;
using Dockhand.Actions.Desktop;
using Dockhand.Core.Actions;
using Dockhand.Core.Rendering;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Dockhand.Actions.Info;

public sealed class StatsSettings
{
    [Choices("cpu", "ram", "gpu", "temperature", "disk", "download", "upload")]
    public string Metric { get; set; } = "cpu";

    [Description("ring: a gauge. graph: the last minute as a chart.")]
    [Choices("ring", "graph")]
    public string Display { get; set; } = "ring";

    [Description("Drive for disk, e.g. C: or D:.")]
    public string Drive { get; set; } = "C:";

    [Description("Seconds between readings.")]
    public int Interval { get; set; } = 2;

    [Description("The text on the key. Without one, the name of what it measures.")]
    public string? Label { get; set; }

    [Description("Without one: green, then amber and red as it gets high.")]
    [Color]
    public string? Color { get; set; }
}

/// <summary>info.stats: CPU, memory, GPU, temperature, disk or network, as a ring or a small graph. A press opens Task Manager.</summary>
[LiveState("normal", "Normal", "#38bdf8", LiveLook.Level, Progress = true)]
[LiveState("high", "Over 70 %", "#f59e0b", LiveLook.Level, Progress = true)]
[LiveState("max", "Over 90 %", "#ef4444", LiveLook.Level, Progress = true)]
public sealed class StatsAction : DeckAction<StatsSettings>
{
    private const int HistoryLength = 30;
    private readonly Queue<double> _history = new();
    private double? _value;
    private string _detail = "";
    private Timer? _timer;

    private string Metric => Settings.Metric.ToLowerInvariant();

    /// <summary>Network rates have no fixed maximum, so the ring and graph scale to this.</summary>
    private double Scale => Metric switch
    {
        "temperature" => 100,
        "download" or "upload" => Math.Max(1e6, _history.DefaultIfEmpty(0).Max() * 1.2),
        _ => 100,
    };

    public override Task OnAppearAsync()
    {
        Sample();
        var every = TimeSpan.FromSeconds(Math.Clamp(Settings.Interval, 1, 60));
        _timer = new Timer(_ =>
        {
            Sample();
            Redraw();
        }, null, every, every);
        return Task.CompletedTask;
    }

    public override Task OnDisappearAsync()
    {
        _timer?.Dispose();
        _timer = null;
        return Task.CompletedTask;
    }

    /// <summary>Through the shell, because Task Manager asks Windows for higher rights. If it is open already, it comes to the front.</summary>
    public static ProcessStartInfo TaskManager { get; } =
        new(Path.Combine(Environment.SystemDirectory, "Taskmgr.exe")) { UseShellExecute = true };

    public override Task OnKeyDownAsync()
    {
        try
        {
            Process.Start(TaskManager)?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Log.LogWarning("Task Manager didn't start: {Message}", ex.Message);
            ShowAlert();
        }
        return Task.CompletedTask;
    }

    private void Sample()
    {
        var s = SystemStats.Read();
        (_value, _detail) = Metric switch
        {
            "ram" => (s.Ram, s.RamUsedGb is { } gb ? $"{gb:0.0} GB" : ""),
            "gpu" => (s.Gpu, ""),
            "temperature" => (s.TemperatureC, ""),
            "disk" => (SystemStats.DiskUsed(Settings.Drive), SystemStats.DiskFreeGb(Settings.Drive) is { } free ? $"{free:0} GB free" : ""),
            "download" => (s.DownBytesPerSecond, ""),
            "upload" => (s.UpBytesPerSecond, ""),
            _ => (s.Cpu, ""),
        };
        if (_value is { } v)
        {
            _history.Enqueue(v);
            while (_history.Count > HistoryLength)
                _history.Dequeue();
        }
    }

    private string Name => Settings.Label ?? Title ?? Metric switch
    {
        "ram" => "RAM",
        "gpu" => "GPU",
        "temperature" => "Temp",
        "disk" => $"Disk {Settings.Drive.TrimEnd(':', '\\')}",
        "download" => "Down",
        "upload" => "Up",
        _ => "CPU",
    };

    private string Format(double v) => Metric switch
    {
        "temperature" => $"{v:0}°",
        "download" or "upload" => SystemStats.Rate(v),
        _ => $"{v:0}%",
    };

    private SKColor Accent(double fraction) => Settings.Color is { } c ? KeyCanvas.Color(c)
        : fraction >= 0.85 ? Theme.Error
        : fraction >= 0.65 ? Theme.Warn
        : Metric is "download" or "upload" ? KeyCanvas.Color("#38bdf8") : Theme.Ok;

    public override void Render(KeyCanvas canvas)
    {
        if (_value is null && _history.Count == 0)
            Sample(); // first draw, e.g. a preview in the editor
        var fraction = _value is { } v ? Math.Clamp(v / Scale, 0, 1) : 0;
        var accent = Accent(Metric is "download" or "upload" ? 0 : fraction);
        // A graph shows the reading itself, so its state only colors it.
        var state = Metric is "download" or "upload" || fraction < 0.7 ? "normal" : fraction < 0.9 ? "high" : "max";
        var live = canvas.Live(state, out var shown, Settings.Color is null ? null : accent, Settings.Display == "graph" ? null : (float)fraction);
        if (live)
            accent = shown.Color;
        else
            canvas.Surface(accent);
        var text = _value is { } value ? Format(value) : "n/a";
        var big = text.Length > 5 ? 22 : 30;

        if (Settings.Display == "graph")
        {
            canvas.Text(Name, 18, 36, 18, Theme.Dim, FontWeight.SemiBold, SKTextAlign.Left);
            canvas.Text(text, KeyCanvas.Size - 18, 36, 20, Theme.Text, FontWeight.Bold, SKTextAlign.Right);
            DrawGraph(canvas, accent);
            if (_detail.Length > 0)
                canvas.Text(_detail, KeyCanvas.Center, 130, 14, Theme.Dim, FontWeight.SemiBold);
            return;
        }

        if (live && shown.ShowsProgress)
        {
            canvas.Text(text, KeyCanvas.Center, 82, text.Length > 5 ? 26 : 40, Theme.Text, FontWeight.Bold);
            canvas.Text(Name, KeyCanvas.Center, 106, 17, Theme.Text, FontWeight.SemiBold);
            if (_detail.Length > 0 && shown.Look != LiveLook.Edge)
                canvas.Text(_detail, KeyCanvas.Center, 128, 15, Theme.Text, FontWeight.SemiBold);
            return;
        }

        const float cx = KeyCanvas.Center, cy = 66, r = 44;
        canvas.Arc(cx, cy, r, 135, 270, 10, Theme.Track);
        if (fraction > 0)
            canvas.Arc(cx, cy, r, 135, (float)(270 * fraction), 10, accent);
        canvas.Text(text, cx, cy + big / 3f, big, Theme.Text, FontWeight.Bold);
        var caption = _detail.Length > 0 ? $"{Name} · {_detail}" : Name;
        if (canvas.Measure(caption, 16, FontWeight.SemiBold) > KeyCanvas.Size - 16)
            caption = Name;
        canvas.Text(caption, cx, 128, 16, Theme.Dim, FontWeight.SemiBold);
    }

    private void DrawGraph(KeyCanvas canvas, SKColor accent)
    {
        const float left = 14, right = KeyCanvas.Size - 14, top = 50, bottom = 112;
        var points = _history.ToArray();
        var scale = Scale;
        using var line = new SKPath();
        using var area = new SKPath();
        area.MoveTo(left, bottom);
        for (var i = 0; i < points.Length; i++)
        {
            var x = right - (points.Length - 1 - i) * (right - left) / (HistoryLength - 1);
            var y = bottom - (float)Math.Clamp(points[i] / scale, 0, 1) * (bottom - top);
            if (i == 0)
            {
                line.MoveTo(x, y);
                area.LineTo(x, bottom);
            }
            else
                line.LineTo(x, y);
            area.LineTo(x, y);
        }
        if (points.Length == 0)
            return;
        area.LineTo(right, bottom);
        area.Close();
        using var fill = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, top), new SKPoint(0, bottom),
                [accent.WithAlpha(110), accent.WithAlpha(0)], SKShaderTileMode.Clamp),
        };
        canvas.Canvas.DrawPath(area, fill);
        using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 3, Color = accent, StrokeJoin = SKStrokeJoin.Round };
        canvas.Canvas.DrawPath(line, stroke);
    }

    public override void RenderPlaceholder(KeyCanvas canvas) => Render(canvas);

    /// <summary>For previews and tests: pretend these readings came in.</summary>
    public void Feed(params double[] values)
    {
        foreach (var v in values)
        {
            _value = v;
            _history.Enqueue(v);
        }
    }
}
