using Dockhand.Actions.ShareNot;
using Dockhand.Core.Rendering;
using SkiaSharp;

namespace Dockhand.Actions.Popups;

/// <summary>
/// Take a screenshot, a GIF or an MP4, read text, or run one of your ShareNot workflows. While a
/// recording runs, stopping it comes first. Without ShareNot it offers what Windows can do.
/// </summary>
public sealed class CaptureMenu(ShareNotClient client) : ChoiceMenu
{
    /// <summary>Long enough for the menu to leave the screen, so it isn't in the picture.</summary>
    internal static readonly TimeSpan MenuGone = TimeSpan.FromMilliseconds(500);

    private List<Choice>? _choices;
    private readonly List<Action> _work = [];

    protected override string EmptyText => "";

    protected override IReadOnlyList<Choice> Choices => _choices ??= Fill();

    private List<Choice> Fill()
    {
        var choices = new List<Choice>();
        void Add(string name, string icon, SKColor color, string note, Action work)
        {
            choices.Add(new Choice(name, color, () => note, (canvas, x, y, size) => canvas.Icon(icon, x, y, size, color)));
            _work.Add(work);
        }
        var red = KeyCanvas.Color("#f87171");
        var installed = client.IsInstalled;
        client.CheckRecording();
        if (installed && client.State == RecordState.Recording)
            Add("Stop recording", "square", red, "", () => client.Run("StopScreenRecording"));
        var tool = installed ? "sharenot" : "windows";
        void Shot(string name, string icon, string note, string mode) =>
            Add(name, icon, CaptureTools.Green, note, () => ScreenshotAction.Take(client, "screenshot", mode, tool));
        Shot("Screenshot", "crop", "pick an area", "snip");
        if (installed && client.State == RecordState.Idle)
        {
            Add("GIF", "film", red, "pick an area", () => client.Record(ScreenshotAction.Command("gif", "snip")));
            Add("MP4", "video", red, "pick an area", () => client.Record(ScreenshotAction.Command("mp4", "snip")));
        }
        Shot("Window", "app-window", "screenshot", "window");
        Shot("Whole screen", "monitor", "screenshot", "screen");
        if (!installed)
            return choices;
        Shot("Same area again", "history", "screenshot", "last");
        Add("Read text", "scan-text", KeyCanvas.Color("#38bdf8"), "", () => client.Run("OCR"));
        foreach (var workflow in client.Workflows())
            Add(workflow, "workflow", CaptureTools.Green, "", () => client.Run("workflow", workflow));
        return choices;
    }

    protected override Func<Task>? Take(int index)
    {
        var work = _work[index];
        return async () =>
        {
            await Task.Delay(MenuGone);
            work();
        };
    }
}

/// <summary>What to do with the newest capture.</summary>
public sealed class LatestCaptureMenu(ShareNotClient client) : ChoiceMenu
{
    private List<Choice>? _choices;
    private List<CaptureTools.Tool> _tools = [];

    protected override string EmptyText => client.IsInstalled ? "ShareNot has no capture yet" : "ShareNot was not found on this PC";

    protected override IReadOnlyList<Choice> Choices => _choices ??= Fill();

    private List<Choice> Fill()
    {
        if (client.LatestPath() is not { } path)
            return [];
        var video = ShareNotClient.IsVideo(path);
        _tools = [.. CaptureTools.All.Where(t => t.ForVideo || !video)];
        return [.. _tools.Select(t => new Choice(video && t.Id == "edit" ? "Trim" : t.Name, CaptureTools.Green, () => "",
            (canvas, x, y, size) => canvas.Icon(t.Icon, x, y, size, CaptureTools.Green)))];
    }

    protected override Func<Task>? Take(int index)
    {
        var tool = _tools[index];
        return () =>
        {
            CaptureTools.Use(client, tool);
            return Task.CompletedTask;
        };
    }
}
