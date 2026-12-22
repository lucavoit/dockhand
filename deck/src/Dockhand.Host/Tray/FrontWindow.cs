using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Dockhand.Host.Tray;

/// <summary>Finds the program whose window is in front.</summary>
[SupportedOSPlatform("windows")]
internal static class FrontWindow
{
    /// <summary>
    /// The program's name without ".exe", or null when there is none or it doesn't count: Dockhand's
    /// own windows (the editor must not switch the page being edited) and the lock screen.
    /// </summary>
    public static string? Program(int ownProcess)
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero)
            return null;
        var name = NameOf(window);
        // Store apps sit inside a frame that belongs to Windows; the app is a child window of it.
        if (string.Equals(name, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
        {
            GetWindowThreadProcessId(window, out var frame);
            string? inner = null;
            EnumChildWindows(window, (child, _) =>
            {
                GetWindowThreadProcessId(child, out var pid);
                if (pid == frame)
                    return true;
                inner = NameOf(child);
                return inner is null;
            }, IntPtr.Zero);
            name = inner ?? name;
        }
        return name is null || string.Equals(name, NameOf(ownProcess), StringComparison.OrdinalIgnoreCase)
            || name.Equals("LockApp", StringComparison.OrdinalIgnoreCase) ? null : name;
    }

    private static string? NameOf(IntPtr window)
    {
        GetWindowThreadProcessId(window, out var pid);
        return pid == 0 ? null : NameOf(pid);
    }

    private static string? NameOf(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null; // closed meanwhile
        }
    }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr lParam);
}
