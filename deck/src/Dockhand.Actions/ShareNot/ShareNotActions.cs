using System.ComponentModel;
using System.Diagnostics;
using Dockhand.Actions.Desktop;
using Dockhand.Core.Actions;
using Dockhand.Core.Rendering;
using SkiaSharp;

namespace Dockhand.Actions.ShareNot;

/// <summary>What can be done with the newest capture; keys and the ready-made menu share it.</summary>
public static class CaptureTools
{
    public static readonly SKColor Green = KeyCanvas.Color("#a3e635");

    public sealed record Tool(string Id, string Name, string Icon, string? Command, bool ForVideo);

    public static readonly IReadOnlyList<Tool> All =
    [
        new("edit", "Edit", "pencil", "ImageEditor", true),
        new("copy", "Copy", "copy", null, true),
        new("pin", "Pin on top", "pin", "PinToScreen", false),
        new("readText", "Read its text", "scan-text", "OCR", false),
        new("folder", "Show in folder", "folder-open", null, true),
    ];

    public static Tool Get(string id) => All.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    public static void Use(ShareNotClient client, Tool tool)
    {
        var path = client.LatestPath() ?? throw new InvalidOperationException("ShareNot has no capture yet");
        var video = ShareNotClient.IsVideo(path);
        if (video && !tool.ForVideo)
            throw new InvalidOperationException("That needs a picture, and the latest capture is a video");
        switch (tool.Id)
        {
            case "copy":
                FileClipboard.Copy(path);
                break;
            case "folder":
                // Explorer reads its own command line and wants exactly this form; a file name can't contain quotes.
                using (Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false }))
                {
                }
                break;
            default:
                client.Run(video ? "VideoTrimmer" : tool.Command!, path);
                break;
        }
    }
}

public sealed class LatestCaptureSettings
{
    [Description("Show when it was taken.")]
    public bool ShowTime { get; set; } = true;
}

/// <summary>
/// sharenot.latest: the newest capture as the key's picture. A press opens the menu of what to do with it;
/// where no menu can be shown, it opens the editor.
/// </summary>
public sealed class LatestCaptureAction(ShareNotClient client) : DeckAction<LatestCaptureSettings>
{
    private IDisposable? _watch;

    /// <summary>Screen contents: never written to the frame cache.</summary>
    public override bool IsAnimated => true;

    public override Task OnAppearAsync()
    {
        client.Changed += Redraw;
        _watch = client.Watch();
        return Task.CompletedTask;
    }

    public override Task OnDisappearAsync()
    {
        client.Changed -= Redraw;
        _watch?.Dispose();
        _watch = null;
        return Task.CompletedTask;
    }

    public override Task OnKeyDownAsync()
    {
        CaptureTools.Use(client, CaptureTools.Get("edit"));
        return Task.CompletedTask;
    }

    public override void RenderPlaceholder(KeyCanvas canvas)
    {
        canvas.Surface(CaptureTools.Green);
        canvas.IconAndLabel((x, y, size) => canvas.Icon("image", x, y, size, CaptureTools.Green), Title ?? "Latest capture", Theme.Text);
    }

    public override void Render(KeyCanvas canvas)
    {
        if (client.Latest is not { } latest)
        {
            RenderPlaceholder(canvas);
            return;
        }
        var time = latest.Taken.Date == DateTime.Today ? latest.Taken.ToString("t") : latest.Taken.ToString("d");
        if (latest.Picture is { } picture)
        {
            canvas.Photo(picture, Settings.ShowTime ? 1 : 0);
            if (Settings.ShowTime)
                canvas.Text(time, KeyCanvas.Center, 130, 18, SKColors.White, FontWeight.SemiBold, exactColor: true);
            return;
        }
        canvas.Surface(CaptureTools.Green);
        canvas.IconAndLabel((x, y, size) => canvas.Icon("film", x, y, size, CaptureTools.Green),
            Settings.ShowTime ? time : Path.GetExtension(latest.Path).TrimStart('.').ToUpperInvariant(), Theme.Text, maxLines: 1);
    }
}

public sealed class UseCaptureSettings : LabelSettings
{
    [Description("pin and readText need a picture. edit opens a video in the trimmer.")]
    [Choices("edit", "copy", "pin", "readText", "folder")]
    public string Do { get; set; } = "edit";
}

/// <summary>sharenot.use: does one thing with the newest capture.</summary>
public sealed class UseCaptureAction(ShareNotClient client) : LabelledAction<UseCaptureSettings>
{
    protected override string DefaultLabel => CaptureTools.Get(Settings.Do).Name;
    protected override string DefaultIcon => CaptureTools.Get(Settings.Do).Icon;
    protected override SKColor DefaultAccent => CaptureTools.Green;

    public override Task OnKeyDownAsync()
    {
        CaptureTools.Use(client, CaptureTools.Get(Settings.Do));
        return Task.CompletedTask;
    }
}

/// <summary>sharenot.text: drag over anything on the screen to read its text.</summary>
public sealed class ReadTextAction(ShareNotClient client) : LabelledAction<LabelSettings>
{
    protected override string DefaultLabel => "Read text";
    protected override string DefaultIcon => "scan-text";
    protected override SKColor DefaultAccent => KeyCanvas.Color("#38bdf8");

    public override Task OnKeyDownAsync()
    {
        client.Run("OCR");
        return Task.CompletedTask;
    }
}

public sealed class WorkflowSettings : LabelSettings
{
    [Description("Workflows show up here once you give them a description in ShareNot's hotkey settings. After renaming one there, pick it again.")]
    [Choices(ShareNotWorkflows)]
    public string? Workflow { get; set; }

    /// <summary>Stands for the names in ShareNot's settings.</summary>
    public const string ShareNotWorkflows = "@workflows";
}

/// <summary>sharenot.workflow: runs a workflow made in ShareNot.</summary>
public sealed class WorkflowAction(ShareNotClient client) : LabelledAction<WorkflowSettings>
{
    protected override string DefaultLabel => Settings.Workflow is { Length: > 0 } name ? name : "Workflow";
    protected override string DefaultIcon => "workflow";
    protected override SKColor DefaultAccent => CaptureTools.Green;

    public override Task OnKeyDownAsync()
    {
        if (string.IsNullOrWhiteSpace(Settings.Workflow))
            ShowAlert();
        else
            client.Run("workflow", Settings.Workflow);
        return Task.CompletedTask;
    }
}
