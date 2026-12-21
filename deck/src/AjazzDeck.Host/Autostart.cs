using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace AjazzDeck.Host;

/// <summary>
/// Starts AjazzDeck at logon through Task Scheduler, which (unlike the Startup folder and the
/// Run key) applies no start-up delay, so the deck lights up as early as possible.
/// <list type="bullet">
/// <item><c>--all-users</c> (used by the installer, elevated): one task for every user, run in the user's own session.</item>
/// <item>Without it: a task for the current user, or, if Windows refuses that without admin rights, the HKCU Run key.</item>
/// </list>
/// </summary>
[SupportedOSPlatform("windows")]
public static class Autostart
{
    public const string TaskName = "AjazzDeck";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string UsersGroupSid = "S-1-5-32-545";

    public static int Enable(bool allUsers)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Unknown executable path.");
        var principal = allUsers
            ? $"<GroupId>{UsersGroupSid}</GroupId>"
            : $"<UserId>{SecurityElement.Escape(Environment.UserDomainName + "\\" + Environment.UserName)}</UserId><LogonType>InteractiveToken</LogonType>";
        var trigger = allUsers
            ? "<LogonTrigger><Enabled>true</Enabled></LogonTrigger>"
            : $"<LogonTrigger><Enabled>true</Enabled><UserId>{SecurityElement.Escape(Environment.UserDomainName + "\\" + Environment.UserName)}</UserId></LogonTrigger>";

        // Priority 4 = normal; the Task Scheduler default (7) would run the deck below normal priority.
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Ajazz Deck: drives the stream controller.</Description></RegistrationInfo>
              <Triggers>{trigger}</Triggers>
              <Principals><Principal id="Author">{principal}<RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>4</Priority>
                <RestartOnFailure><Interval>PT1M</Interval><Count>3</Count></RestartOnFailure>
              </Settings>
              <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(exe)}</Command></Exec></Actions>
            </Task>
            """;

        var file = Path.Combine(Path.GetTempPath(), $"ajazzdeck-task-{Guid.NewGuid():N}.xml");
        File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
        try
        {
            var (code, output) = Schtasks($"/Create /TN \"{TaskName}\" /XML \"{file}\" /F");
            if (code == 0)
            {
                Registry.CurrentUser.OpenSubKey(RunKey, writable: true)?.DeleteValue(TaskName, throwOnMissingValue: false);
                Console.WriteLine("Autostart enabled (Task Scheduler, at logon, no delay).");
                return 0;
            }
            if (allUsers)
            {
                Console.Error.WriteLine($"Could not create the scheduled task: {output}");
                return code;
            }
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            key.SetValue(TaskName, $"\"{exe}\"");
            Console.WriteLine($"Task Scheduler refused ({output.Trim()}); using the Run key instead (Windows delays it a few seconds).");
            return 0;
        }
        finally
        {
            File.Delete(file);
        }
    }

    public static int Disable()
    {
        Schtasks($"/Delete /TN \"{TaskName}\" /F");
        Registry.CurrentUser.OpenSubKey(RunKey, writable: true)?.DeleteValue(TaskName, throwOnMissingValue: false);
        Console.WriteLine("Autostart disabled.");
        return 0;
    }

    private static (int Code, string Output) Schtasks(string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("schtasks.exe", arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}
