using System.ComponentModel;
using System.Diagnostics;
using Dockhand.Core.Actions;
using Dockhand.Core.Rendering;
using Dockhand.Core.Security;
using SkiaSharp;

namespace Dockhand.Actions.Desktop;

public sealed class ScreenshotSettings : LabelSettings
{
    [Description("snip: pick an area (Snipping Tool). screen: save the whole screen to Pictures\\Screenshots. window: the active window to the clipboard. clipboard: the whole screen to the clipboard.")]
    [Choices("snip", "screen", "window", "clipboard")]
    public string Mode { get; set; } = "snip";
}

/// <summary>system.screenshot: Windows' own screenshot shortcuts, so nothing extra is installed.</summary>
public sealed class ScreenshotAction : LabelledAction<ScreenshotSettings>
{
    protected override string DefaultIcon => Settings.Mode == "snip" ? "scan" : "camera";
    protected override string DefaultLabel => Settings.Mode switch
    {
        "screen" => "Screenshot",
        "window" => "Window shot",
        "clipboard" => "Copy screen",
        _ => "Snip",
    };
    protected override SKColor DefaultAccent => KeyCanvas.Color("#a3e635");

    public static string Chord(string mode) => mode switch
    {
        "screen" => "Win+PrintScreen",
        "window" => "Alt+PrintScreen",
        "clipboard" => "PrintScreen",
        _ => "Win+Shift+S",
    };

    public override Task OnKeyDownAsync()
    {
        WindowsInput.SendChord(WindowsInput.ParseChord(Chord(Settings.Mode)));
        return Task.CompletedTask;
    }
}

public sealed class CloseSettings : LabelSettings
{
    [Description("Program to close, e.g. spotify or spotify.exe. Empty: the window in front (Alt+F4).")]
    public string? Process { get; set; }

    [Description("End the program even if it doesn't want to close (unsaved work is lost).")]
    public bool Force { get; set; }
}

/// <summary>system.close: closes the front window, or every window of a program.</summary>
public sealed class CloseAction : LabelledAction<CloseSettings>
{
    protected override string DefaultIcon => "circle-x";
    protected override string DefaultLabel => string.IsNullOrWhiteSpace(Settings.Process) ? "Close" : $"Close {ProcessName(Settings.Process)}";
    protected override SKColor DefaultAccent => KeyCanvas.Color("#fb7185");

    public static string ProcessName(string value) =>
        Path.GetFileNameWithoutExtension(value.Trim());

    public override Task OnKeyDownAsync()
    {
        if (string.IsNullOrWhiteSpace(Settings.Process))
        {
            WindowsInput.SendChord(WindowsInput.ParseChord("Alt+F4"));
            return Task.CompletedTask;
        }
        var processes = System.Diagnostics.Process.GetProcessesByName(ProcessName(Settings.Process));
        if (processes.Length == 0)
        {
            ShowAlert();
            return Task.CompletedTask;
        }
        foreach (var process in processes)
        {
            using (process)
            {
                try
                {
                    if (Settings.Force || !process.CloseMainWindow())
                        process.Kill(entireProcessTree: Settings.Force);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    Log.LogDebugMessage($"Could not close {process.ProcessName}: {ex.Message}");
                }
            }
        }
        ShowOk();
        return Task.CompletedTask;
    }
}

public sealed class MouseSettings : LabelSettings
{
    [Choices("click", "rightClick", "middleClick", "doubleClick", "scrollUp", "scrollDown", "scrollLeft", "scrollRight", "moveTo", "moveBy")]
    public string Action { get; set; } = "click";

    [Description("Screen position for moveTo, or how far to move for moveBy. For clicks: click there instead of where the pointer is (both X and Y set).")]
    public int? X { get; set; }

    public int? Y { get; set; }

    [Description("Scroll notches.")]
    public int Amount { get; set; } = 3;
}

/// <summary>mouse.event: clicks, scrolls or moves the pointer.</summary>
public sealed class MouseAction : LabelledAction<MouseSettings>
{
    protected override string DefaultIcon => Settings.Action switch
    {
        "scrollUp" => "arrow-up",
        "scrollDown" => "arrow-down",
        "scrollLeft" => "arrow-left",
        "scrollRight" => "arrow-right",
        "moveTo" or "moveBy" => "move",
        _ => "mouse-pointer-click",
    };
    protected override string DefaultLabel => Settings.Action switch
    {
        "rightClick" => "Right click",
        "middleClick" => "Middle click",
        "doubleClick" => "Double click",
        "scrollUp" => "Scroll up",
        "scrollDown" => "Scroll down",
        "scrollLeft" => "Scroll left",
        "scrollRight" => "Scroll right",
        "moveTo" => "Move pointer",
        "moveBy" => "Nudge pointer",
        _ => "Click",
    };
    protected override SKColor DefaultAccent => KeyCanvas.Color("#38bdf8");

    public override Task OnKeyDownAsync()
    {
        var at = Settings is { X: { } x, Y: { } y } ? (x, y) : ((int, int)?)null;
        switch (Settings.Action)
        {
            case "moveTo" when at is { } p:
                WindowsInput.MoveTo(p.Item1, p.Item2);
                break;
            case "moveBy":
                WindowsInput.MoveBy(Settings.X ?? 0, Settings.Y ?? 0);
                break;
            case "scrollUp": WindowsInput.Scroll(Settings.Amount); break;
            case "scrollDown": WindowsInput.Scroll(-Settings.Amount); break;
            case "scrollRight": WindowsInput.Scroll(Settings.Amount, horizontal: true); break;
            case "scrollLeft": WindowsInput.Scroll(-Settings.Amount, horizontal: true); break;
            case "click" or "rightClick" or "middleClick" or "doubleClick":
                if (at is { } c)
                    WindowsInput.MoveTo(c.Item1, c.Item2);
                WindowsInput.Click(Settings.Action switch
                {
                    "rightClick" => WindowsInput.MouseButton.Right,
                    "middleClick" => WindowsInput.MouseButton.Middle,
                    _ => WindowsInput.MouseButton.Left,
                }, Settings.Action == "doubleClick" ? 2 : 1);
                break;
            default:
                ShowAlert();
                break;
        }
        return Task.CompletedTask;
    }
}

public sealed class PasswordSettings : LabelSettings
{
    [Description("Name of the saved password. Save it once with: Dockhand secret set <name>. It is kept in Windows Credential Manager, never in the profile.")]
    public string Secret { get; set; } = "";

    [Description("Press Enter after typing it.")]
    public bool PressEnter { get; set; }
}

/// <summary>system.password: types a password from Windows Credential Manager.</summary>
public sealed class PasswordAction(ISecretStore secrets) : LabelledAction<PasswordSettings>
{
    protected override string DefaultIcon => "key-round";
    protected override string DefaultLabel => string.IsNullOrWhiteSpace(Settings.Secret) ? "Password" : Settings.Secret;
    protected override SKColor DefaultAccent => KeyCanvas.Color("#f472b6");

    public override Task OnKeyDownAsync()
    {
        if (string.IsNullOrWhiteSpace(Settings.Secret) || secrets.Get(Settings.Secret) is not { Length: > 0 } password)
        {
            ShowAlert();
            return Task.CompletedTask;
        }
        WindowsInput.Type(password);
        if (Settings.PressEnter)
            WindowsInput.Tap(0x0D);
        return Task.CompletedTask;
    }
}

internal static class LogExtensions
{
    public static void LogDebugMessage(this Microsoft.Extensions.Logging.ILogger log, string message) =>
        Microsoft.Extensions.Logging.LoggerExtensions.LogDebug(log, "{Message}", message);
}
