using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Dockhand.Core.Actions;
using Dockhand.Core.Rendering;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Dockhand.Actions.Desktop;

public sealed class ScriptSettings : LabelSettings
{
    [Description("A .ps1 file. Without one, the script below runs.")]
    [Format(SettingFormat.File)]
    public string? File { get; set; }

    [Description("Runs when no file is chosen.")]
    [Multiline]
    public string? Script { get; set; }

    [Description("powershell comes with Windows. pwsh is PowerShell 7, which you install yourself.")]
    [Advanced]
    [Choices("powershell", "pwsh")]
    public string Shell { get; set; } = "powershell";

    [DisplayName("Without a window")]
    [Description("When off, a window opens and stays open, so that you can read what the script says.")]
    [Advanced]
    public bool Hidden { get; set; } = true;

    [Description("Show the last line the script prints on the key.")]
    public bool ShowOutput { get; set; }

    [DisplayName("Stop after")]
    [Description("In seconds. 0 means never.")]
    [Advanced]
    public int TimeoutSeconds { get; set; } = 60;
}

/// <summary>
/// system.script: runs a PowerShell file or inline script. The key shows that it is running, then
/// flashes green or red by exit code, and can show the script's last line of output.
/// </summary>
public sealed class ScriptAction : LabelledAction<ScriptSettings>
{
    private volatile bool _running;
    private string? _output;

    protected override string DefaultIcon => "terminal";
    protected override string DefaultLabel => _running ? "Running…"
        : Settings.ShowOutput && _output is { Length: > 0 } o ? o
        : Settings.File is { Length: > 0 } f ? Path.GetFileNameWithoutExtension(f.Split('\\', '/')[^1]) : "Script";
    protected override SKColor DefaultAccent => KeyCanvas.Color("#a78bfa");

    public bool IsRunning => _running;

    public override void Render(KeyCanvas canvas)
    {
        base.Render(canvas);
        if (_running)
            canvas.AccentPill(Settings.Color is { } c ? KeyCanvas.Color(c) : DefaultAccent);
    }

    /// <summary>The program and arguments that run the configured script.</summary>
    public static ProcessStartInfo StartInfo(ScriptSettings settings)
    {
        var info = new ProcessStartInfo(settings.Shell is "pwsh" ? "pwsh.exe" : "powershell.exe");
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-ExecutionPolicy");
        info.ArgumentList.Add("Bypass");
        if (!settings.Hidden)
            info.ArgumentList.Add("-NoExit");
        if (!string.IsNullOrWhiteSpace(settings.File))
        {
            info.ArgumentList.Add("-File");
            info.ArgumentList.Add(settings.File);
            info.WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(settings.File)) ?? "";
        }
        else
        {
            // -EncodedCommand avoids every quoting problem: UTF-16LE, base64.
            info.ArgumentList.Add("-EncodedCommand");
            info.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(settings.Script ?? "")));
        }
        if (settings.Hidden)
        {
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            info.StandardOutputEncoding = Encoding.UTF8;
        }
        else
            info.UseShellExecute = true;
        return info;
    }

    public override Task OnKeyDownAsync()
    {
        if (_running || (string.IsNullOrWhiteSpace(Settings.File) && string.IsNullOrWhiteSpace(Settings.Script)))
        {
            ShowAlert();
            return Task.CompletedTask;
        }
        _running = true;
        Redraw();
        _ = Task.Run(RunAsync); // don't hold up the key's other input while the script runs
        return Task.CompletedTask;
    }

    private async Task RunAsync()
    {
        var ok = false;
        try
        {
            using var process = Process.Start(StartInfo(Settings)) ?? throw new InvalidOperationException("Could not start PowerShell.");
            if (!Settings.Hidden)
            {
                ok = true; // the window shows the result
                return;
            }
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = Settings.TimeoutSeconds > 0 ? new CancellationTokenSource(TimeSpan.FromSeconds(Settings.TimeoutSeconds)) : new CancellationTokenSource();
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                Log.LogWarning("Script stopped after {Seconds}s", Settings.TimeoutSeconds);
                return;
            }
            var text = await stdout;
            var errors = await stderr;
            _output = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            ok = process.ExitCode == 0;
            if (!ok)
                Log.LogWarning("Script exited with {Code}: {Errors}", process.ExitCode, errors.Trim());
        }
        catch (Exception ex)
        {
            Log.LogWarning(ex, "Script failed to run");
        }
        finally
        {
            _running = false;
            if (ok) ShowOk(); else ShowAlert();
        }
    }
}
