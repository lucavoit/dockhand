using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Dockhand.Core.Actions;
using Dockhand.Core.Rendering;
using SkiaSharp;

namespace Dockhand.Actions.Info;

public sealed class TimerSettings
{
    [Description("Stopwatch counts up; countdown counts down from the time below.")]
    [Choices("stopwatch", "countdown")]
    public string Mode { get; set; } = "stopwatch";

    [Description("Countdown length in minutes.")]
    public int Minutes { get; set; } = 5;

    [Description("Extra seconds for the countdown.")]
    public int Seconds { get; set; }

    [Description("Small text above the time.")]
    public string? Label { get; set; }

    [Description("Without one, the key uses its usual color.")]
    [Color]
    public string? Color { get; set; }

    [Description("Beep when a countdown ends.")]
    public bool Sound { get; set; } = true;
}

/// <summary>
/// info.timer: a stopwatch or countdown. Press starts and pauses; a double press or holding the
/// key for a second resets. On a knob, turning sets the countdown a minute at a time.
/// </summary>
[LiveState("ready", "Ready", "#22d3ee")]
[LiveState("running", "Running", "#34d399", LiveLook.Edge, Progress = true)]
[LiveState("ending", "Almost done", "#f59e0b", LiveLook.Edge, Progress = true)]
[LiveState("done", "Done", "#ef4444", LiveLook.Fill, Pulse = true)]
public sealed class TimerAction : DeckAction<TimerSettings>
{
    private static readonly TimeSpan DoublePress = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan Hold = TimeSpan.FromMilliseconds(900);

    private readonly Stopwatch _running = new();
    private readonly Func<long> _now;
    private TimeSpan _offset;          // countdown: extra time set by the knob
    private long _downAt = -1, _lastPressAt = long.MinValue / 2;
    private bool _finished, _beeped;

    [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
    public TimerAction() : this(() => Environment.TickCount64) { }

    /// <summary>For tests: a clock in milliseconds.</summary>
    public TimerAction(Func<long> now) => _now = now;

    private bool IsCountdown => string.Equals(Settings.Mode, "countdown", StringComparison.OrdinalIgnoreCase);
    private TimeSpan Length => TimeSpan.FromMinutes(Math.Max(0, Settings.Minutes)) + TimeSpan.FromSeconds(Math.Max(0, Settings.Seconds)) + _offset;

    /// <summary>What the key shows: elapsed time, or the time left.</summary>
    public TimeSpan Shown => IsCountdown ? (Length - _running.Elapsed < TimeSpan.Zero ? TimeSpan.Zero : Length - _running.Elapsed) : _running.Elapsed;

    public bool IsRunning => _running.IsRunning;
    public bool IsFinished => _finished;

    public override Task OnAppearAsync()
    {
        RedrawEvery(TimeSpan.FromMilliseconds(500));
        return Task.CompletedTask;
    }

    public override Task OnKeyDownAsync()
    {
        _downAt = _now();
        return Task.CompletedTask;
    }

    public override Task OnKeyUpAsync()
    {
        var now = _now();
        var held = _downAt >= 0 ? now - _downAt : 0;
        _downAt = -1;
        if (_finished || held >= Hold.TotalMilliseconds || now - _lastPressAt <= DoublePress.TotalMilliseconds)
        {
            Reset();
            _lastPressAt = long.MinValue / 2;
        }
        else
        {
            if (_running.IsRunning)
                _running.Stop();
            else
                _running.Start();
            _lastPressAt = now;
        }
        Redraw();
        return Task.CompletedTask;
    }

    public override Task OnTurnAsync(int ticks)
    {
        if (!IsCountdown || _running.IsRunning)
            return Task.CompletedTask;
        var next = _offset + TimeSpan.FromMinutes(ticks);
        if (Length - _offset + next >= TimeSpan.FromSeconds(10))
            _offset = next;
        Redraw();
        return Task.CompletedTask;
    }

    public void Reset()
    {
        _running.Reset();
        _finished = false;
        _beeped = false;
    }

    public override void Render(KeyCanvas canvas)
    {
        if (IsCountdown && _running.IsRunning && _running.Elapsed >= Length)
        {
            _running.Stop();
            _finished = true;
        }
        if (_finished && !_beeped)
        {
            _beeped = true;
            if (Settings.Sound)
                Beep();
        }

        var accent = Settings.Color is { } c ? KeyCanvas.Color(c) : KeyCanvas.Color("#22d3ee");
        // Blink when done: every other half second.
        var blinkOn = _finished && (_now() / 500) % 2 == 0;
        var shown = Shown;
        var (state, progress) = LiveNow(shown);
        if (!canvas.Live(state, out var live, Settings.Color is not null && state is "ready" or "running" ? accent : null, progress))
        {
            canvas.Surface(_finished ? Theme.Error : accent, emphasis: _running.IsRunning || blinkOn ? 0.6f : 0);
            if (_running.IsRunning || _finished)
                canvas.AccentPill(_finished ? Theme.Error : accent);
        }

        var text = shown.TotalHours >= 1 ? $"{(int)shown.TotalHours}:{shown:mm\\:ss}" : $"{shown:mm\\:ss}";
        var label = Settings.Label ?? Title ?? (IsCountdown ? "Timer" : "Stopwatch");
        canvas.Text(label, KeyCanvas.Center, 44, 18, Theme.Dim, FontWeight.SemiBold);
        canvas.Text(text, KeyCanvas.Center, 88, (text.Length > 5 ? 34 : 42) * (live.Look == LiveLook.Edge ? 0.84f : 1), Theme.Text, FontWeight.Bold);
        var status = _finished ? "Done" : _running.IsRunning ? "Running" : shown > TimeSpan.Zero && !(IsCountdown && shown == Length) ? "Paused" : "Press to start";
        canvas.Text(status, KeyCanvas.Center, 118, 15, _finished ? Theme.Error : Theme.Dim, FontWeight.SemiBold);
    }

    /// <summary>The state to show, and how much of the countdown (or of the stopwatch's minute) is over, in whole seconds.</summary>
    private (string State, float? Progress) LiveNow(TimeSpan shown)
    {
        if (_finished)
            return ("done", 1);
        if (_running.Elapsed == TimeSpan.Zero)
            return ("ready", null);
        if (!IsCountdown)
            return ("running", (int)shown.TotalSeconds % 60 / 60f);
        var length = Length.TotalSeconds;
        var left = Math.Ceiling(shown.TotalSeconds);
        return (left <= Math.Min(20, length / 3) ? "ending" : "running", length > 0 ? (float)(1 - left / length) : 1);
    }

    public override void RenderPlaceholder(KeyCanvas canvas) => Render(canvas);

    private static void Beep()
    {
        if (OperatingSystem.IsWindows())
            MessageBeep(0x30); // MB_ICONEXCLAMATION
    }

    [DllImport("user32.dll")]
    private static extern bool MessageBeep(uint type);
}
