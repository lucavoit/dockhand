using System.ComponentModel;
using Dockhand.Core.Actions;
using Dockhand.Core.Rendering;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Dockhand.Actions.Toggl;

public sealed class TogglSettings
{
    /// <summary>Project to switch to; leave empty for a plain stop key. List ids with: Dockhand toggl projects</summary>
    [Description("Project to switch to; leave empty for a plain stop key. List ids with: Dockhand toggl projects")]
    public long? ProjectId { get; set; }

    public long? WorkspaceId { get; set; }
    public string? ProjectName { get; set; }

    /// <summary>#rrggbb, as listed by "Dockhand toggl projects".</summary>
    [Description("#rrggbb, as listed by \"Dockhand toggl projects\".")]
    [Color]
    public string? ProjectColor { get; set; }

    public string? Description { get; set; }

    /// <summary>Replaces the project name on the key.</summary>
    [Description("Replaces the project name on the key.")]
    public string? Label { get; set; }

    /// <summary>Optional PNG icon; only its shape is used, recoloured to the project colour.</summary>
    [Description("Optional PNG icon; only its shape is used, recoloured to the project colour.")]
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

        if (_icon is not null)
        {
            g.Image(_icon, 46, IsStopKey ? 12 : 20, 52, g.IconColor(accent));
            g.TextBlock(name, 86, 17, Theme.Text, 2, 19, FontWeight.Bold, 124);
        }
        else
        {
            g.TextBlock(name, IsStopKey ? 40 : 46, 22, Theme.Text, 3, 25, FontWeight.Bold, 124);
        }

        var error = live ? toggl.LastError : null;
        if (error is not null && !running)
            g.TextBlock(error, 118, 15, Theme.Error, 2, 17, FontWeight.SemiBold, 128);
        else if (_busy)
            g.Text("…", KeyCanvas.Center, 128, 15, Theme.Dim, FontWeight.SemiBold);
        else if (running)
            g.Text("● running", KeyCanvas.Center, 132, 15, Theme.Text, FontWeight.SemiBold);
        else if (!IsStopKey)
            g.Text("start", KeyCanvas.Center, _icon is not null ? 135 : 128, 15, Theme.Dim, FontWeight.SemiBold);
    }
}
