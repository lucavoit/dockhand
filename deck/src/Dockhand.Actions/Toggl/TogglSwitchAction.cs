using System.ComponentModel;
using Dockhand.Core.Actions;
using Dockhand.Core.Rendering;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Dockhand.Actions.Toggl;

public sealed class TogglSettings
{
    /// <summary>Project to switch to; empty for a plain stop key. The editor's dropdown fills in the next three as well.</summary>
    [Description("A press starts this project, or stops it if it is already running.")]
    [OptionsFrom(typeof(TogglProjectOptions))]
    [DisplayName("Project")]
    public long? ProjectId { get; set; }

    [HiddenSetting]
    public long? WorkspaceId { get; set; }

    [HiddenSetting]
    public string? ProjectName { get; set; }

    /// <summary>#rrggbb.</summary>
    [Description("Set when you pick a project; change it if you like.")]
    [Color]
    public string? ProjectColor { get; set; }

    [Description("Optional text for the new time entry.")]
    public string? Description { get; set; }

    /// <summary>Replaces the project name on the key.</summary>
    [Description("A shorter name for the key, instead of the project name.")]
    public string? Label { get; set; }

    /// <summary>A built-in icon name or a PNG file; drawn in the project colour.</summary>
    [Description("A built-in icon, or your own PNG; drawn in the project colour.")]
    [Icon]
    public string? Icon { get; set; }
}

/// <summary>toggl.switch: stop the running entry and start this project (or stop, if it is already running).</summary>
public sealed class TogglSwitchAction(TogglService toggl) : DeckAction<TogglSettings>
{
    private Action? _onChanged;
    private bool _busy;
    private SKImage? _icon;

    public override Task OnAppearAsync()
    {
        _onChanged = Redraw;
        toggl.Changed += _onChanged;
        if (Settings.Icon is { Length: > 0 } path && File.Exists(path))
            _icon = SKImage.FromEncodedData(path);
        return Task.CompletedTask;
    }

    public override Task OnDisappearAsync()
    {
        toggl.Changed -= _onChanged;
        return Task.CompletedTask;
    }

    public override async Task OnKeyDownAsync()
    {
        _busy = true;
        Redraw();
        try
        {
            await toggl.SwitchAsync(Settings.ProjectId, Settings.WorkspaceId, Settings.Description);
            ShowOk();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.LogWarning("Toggl switch failed: {Message}", ex.Message);
            ShowAlert();
        }
        finally
        {
            _busy = false;
            Redraw();
        }
    }

    /// <summary>Without a token the service never gets ready; fail fast instead of holding the press.</summary>
    public override PressPolicy WhenNotReady => PressPolicy.Reject;

    public override ActionFace Face => new(
        Settings.Label ?? Title ?? (IsStopKey ? "Stop timer" : Settings.ProjectName ?? "Toggl project"),
        Settings.ProjectColor is { } c ? KeyCanvas.Color(c) : IsStopKey ? Theme.Error : Theme.Accent,
        IconLibrary.Contains(Settings.Icon) ? (canvas, x, y, size) => canvas.Icon(Settings.Icon!, x, y, size, KeyCanvas.Color(Settings.ProjectColor ?? "#f59e0b")) : null);

    private bool IsStopKey => Settings.ProjectId is null;
    private bool IsRunning => !IsStopKey && toggl.Running?.ProjectId == Settings.ProjectId;

    public override void RenderPlaceholder(KeyCanvas canvas) => Draw(canvas, live: false);

    public override void Render(KeyCanvas canvas) => Draw(canvas, live: true);

    private void Draw(KeyCanvas g, bool live)
    {
        var accent = Settings.ProjectColor is { } hex && hex.Length == 7 ? KeyCanvas.Color(hex) : Theme.Dim;
        var name = Settings.Label ?? (IsStopKey ? "Stop" : Settings.ProjectName ?? "Pick a project");
        var running = live && IsRunning;

        g.Surface(IsStopKey ? Theme.Error : accent, emphasis: running ? 1 : 0);
        if (!IsStopKey)
            g.AccentPill(accent, running ? 60 : 34);

        // Icon, name and status each get their own band with a gap between them.
        var error = live && !running ? toggl.LastError : null;
        var hasStatus = running || _busy || error is not null;
        var bottom = hasStatus ? 112 : 136;
        var top = g.Preset == KeyStyle.Modern && !IsStopKey ? 22 : 10;
        if (IconLibrary.Contains(Settings.Icon))
            g.IconAndLabel((x, y, size) => g.Icon(Settings.Icon!, x, y, size, accent), name, Theme.Text, top: top, bottom: bottom);
        else if (_icon is not null)
            g.IconAndLabel((x, y, size) => g.Image(_icon, x - size / 2, y - size / 2, size, g.IconColor(accent)), name, Theme.Text, top: top, bottom: bottom);
        else
        {
            const float size = 24, lineHeight = 28;
            var lines = g.Wrap(name, KeyCanvas.Size - 20, size, hasStatus ? 2 : 3, FontWeight.Bold).Count;
            var scale = g.LineScale;
            var middle = (top + bottom) / 2f;
            g.TextBlock(name, middle - (lines - 1) * lineHeight * scale / 2 + size * scale * 0.35f, size, Theme.Text, hasStatus ? 2 : 3, lineHeight, FontWeight.Bold);
        }

        if (error is not null)
            g.Text(g.Fit(error, KeyCanvas.Size - 16, 15, FontWeight.SemiBold), KeyCanvas.Center, 132, 15, Theme.Error, FontWeight.SemiBold);
        else if (_busy)
            g.Text("…", KeyCanvas.Center, 130, 18, Theme.Dim, FontWeight.Bold);
        else if (running)
            g.Status("running", 131, Theme.Text, g.Preset == KeyStyle.Cartoon ? KeyCanvas.Ink : accent);
    }
}
