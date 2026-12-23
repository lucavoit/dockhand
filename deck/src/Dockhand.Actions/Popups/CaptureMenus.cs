using Dockhand.Actions.ShareNot;
using Dockhand.Core.Configuration;
using Dockhand.Core.Popups;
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

    protected override string EmptyText => "Every entry of this menu is hidden";

    protected override IReadOnlyList<Choice> Choices => _choices ??= Fill();

    private List<Choice> Fill()
    {
        var installed = client.IsInstalled;
        client.CheckRecording();
        var tool = installed ? "sharenot" : "windows";
        var choices = new List<Choice>();
        void Add(MenuEntry entry, string? label, string note, Action work)
        {
            choices.Add(new Choice(label ?? entry.Name, entry.Color, () => note, (canvas, x, y, size) => canvas.Icon(entry.Icon, x, y, size, entry.Color)));
            _work.Add(work);
        }
        // Always first, whatever the profile says: it is what the menu is opened for then.
        if (installed && client.State == RecordState.Recording)
            Add(new("stop", "Stop recording", "square", RecordingKeyState.Accent), null, "", () => client.Run("StopScreenRecording"));
        foreach (var (entry, label) in MenuPick.Arrange(Picks, new CaptureEntries(client).All(null), e => e.Id))
        {
            (string Note, Action Work)? choice = entry.Id switch
            {
                "screenshot" => ("pick an area", () => ScreenshotAction.Take(client, "screenshot", "snip", tool)),
                "window" => ("screenshot", () => ScreenshotAction.Take(client, "screenshot", "window", tool)),
                "screen" => ("screenshot", () => ScreenshotAction.Take(client, "screenshot", "screen", tool)),
                _ when !installed => null,
                "gif" or "mp4" when client.State != RecordState.Idle => null,
                "gif" or "mp4" => ("pick an area", () => client.Record(ScreenshotAction.Command(entry.Id, "snip"))),
                "last" => ("screenshot", () => ScreenshotAction.Take(client, "screenshot", "last", tool)),
                "readText" => ("", () => client.Run("OCR")),
                _ => ("", () => client.Run("workflow", entry.Id[CaptureEntries.Workflow.Length..])),
            };
            if (choice is var (note, work))
                Add(entry, label, note, work);
        }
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

/// <summary>What the Capture menu can offer; ShareNot's workflows come last.</summary>
public sealed class CaptureEntries(ShareNotClient client) : IMenuEntries
{
    internal const string Workflow = "workflow:";
    private static readonly SKColor Red = RecordingKeyState.Accent;

    public IReadOnlyList<MenuEntry> All(Profile? profile) =>
    [
        new("screenshot", "Screenshot", "crop", CaptureTools.Green),
        new("gif", "GIF", "film", Red),
        new("mp4", "MP4", "video", Red),
        new("window", "Window", "app-window", CaptureTools.Green),
        new("screen", "Whole screen", "monitor", CaptureTools.Green),
        new("last", "Same area again", "history", CaptureTools.Green),
        new("readText", "Read text", "scan-text", KeyCanvas.Color("#38bdf8")),
        .. client.Workflows().Select(w => new MenuEntry(Workflow + w, w, "workflow", CaptureTools.Green)),
    ];
}

public sealed class LatestCaptureEntries : IMenuEntries
{
    public IReadOnlyList<MenuEntry> All(Profile profile) => [.. CaptureTools.All.Select(t => new MenuEntry(t.Id, t.Name, t.Icon, CaptureTools.Green))];
}

/// <summary>What to do with the newest capture.</summary>
public sealed class LatestCaptureMenu(ShareNotClient client) : ChoiceMenu
{
    private List<Choice>? _choices;
    private List<CaptureTools.Tool> _tools = [];
    private bool _hidden;

    protected override string EmptyText => _hidden ? "Every entry for this capture is hidden" : client.IsInstalled ? "ShareNot has no capture yet" : "ShareNot was not found on this PC";

    protected override IReadOnlyList<Choice> Choices => _choices ??= Fill();

    private List<Choice> Fill()
    {
        if (client.LatestPath() is not { } path)
            return [];
        var video = ShareNotClient.IsVideo(path);
        var picked = MenuPick.Arrange(Picks, CaptureTools.All, t => t.Id).Where(t => t.Entry.ForVideo || !video).ToList();
        _tools = [.. picked.Select(t => t.Entry)];
        _hidden = picked.Count == 0;
        return [.. picked.Select(t => new Choice(t.Label ?? (video && t.Entry.Id == "edit" ? "Trim" : t.Entry.Name), CaptureTools.Green, () => "",
            (canvas, x, y, size) => canvas.Icon(t.Entry.Icon, x, y, size, CaptureTools.Green)))];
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
