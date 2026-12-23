using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Dockhand.Core.Configuration;
using Dockhand.Core.Runtime;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dockhand.Host.Tray;

/// <summary>
/// The notification-area icon, written against plain Win32 so the always-running process loads
/// no UI framework. Left click opens the editor; right click shows status, pages and quit.
/// Its window also tells the deck when Windows is locked or unlocked, and which program is in front.
/// Runs its own message loop on a background thread.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class TrayIcon(DeckRuntime runtime, DeckPaths paths, ProfileStore profiles, Dockhand.Core.Remote.RemoteServer remote,
    IHostApplicationLifetime lifetime, ILogger<TrayIcon> log) : IHostedService
{
    private const int CallbackMessage = WmApp + 1;
    private const int UpdateMessage = WmApp + 2;
    private const int HotkeyMessage = WmApp + 3;
    private const int CmdOpenEditor = 1, CmdScreen = 2, CmdProfileFolder = 3, CmdLogs = 4, CmdQuit = 5, CmdPopup = 6, CmdRemote = 7, CmdReconnect = 8, CmdPageBase = 100;
    private const int PopupHotkeyId = 1;
    private const int InputHotkeyBase = 1000;
    private string? _hotkey;
    private readonly Dictionary<int, InputBinding> _inputs = [];
    private string _inputsKey = "";

    private Thread? _thread;
    private IntPtr _hwnd;
    private volatile bool _stopping;

    /// <summary>For tests.</summary>
    internal IntPtr Window => _hwnd;

    /// <summary>True once Windows reports locking and unlocking to this window.</summary>
    internal bool WatchesLock { get; private set; }

    /// <summary>True once Windows reports the display turning on and off.</summary>
    internal bool WatchesDisplay => _displayHook != IntPtr.Zero;
    private IntPtr _displayHook;
    private bool _displayOff;
    private IntPtr _icon;
    private int _taskbarCreated;
    private WinEventProc? _frontChanged; // kept alive for the native callback, like _proc
    private IntPtr _frontHook;

    /// <summary>True once Windows reports which window is in front.</summary>
    internal bool WatchesFront => _frontHook != IntPtr.Zero;
    private WndProc? _proc; // keeps the delegate alive for the native callback
    private readonly ManualResetEventSlim _ready = new();

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "Tray" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5), cancellationToken);
        runtime.StateChanged += OnStateChanged;
        profiles.Changed += OnProfileChanged;
        return Task.CompletedTask;
    }

    private void OnProfileChanged(Profile _)
    {
        if (_hwnd != IntPtr.Zero)
            PostMessageW(_hwnd, HotkeyMessage, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>(Re)registers the on-screen deck shortcut from the profile. Runs on the tray thread.</summary>
    private void UpdateHotkey()
    {
        var wanted = profiles.Current.Popup is { } p ? p.Hotkey : new PopupSettings().Hotkey;
        if (wanted == _hotkey)
            return;
        UnregisterHotKey(_hwnd, PopupHotkeyId);
        _hotkey = wanted;
        if (string.IsNullOrWhiteSpace(wanted))
            return;
        if (ParseHotkey(wanted) is not { } parsed)
        {
            log.LogWarning("On-screen deck shortcut '{Hotkey}' is not a valid shortcut", wanted);
            return;
        }
        if (!RegisterHotKey(_hwnd, PopupHotkeyId, parsed.Modifiers | ModNoRepeat, parsed.Key))
            log.LogWarning("On-screen deck shortcut {Hotkey} is taken by another app", wanted);
    }

    /// <summary>
    /// (Re)registers the shortcuts of extra pads and knobs from the profile. Windows keeps them from
    /// reaching other apps, so the pad can use keys nobody else wants. Runs on the tray thread.
    /// </summary>
    private void UpdateInputs()
    {
        var wanted = (profiles.Current.Inputs ?? []).Where(i => i.IsValid).ToList();
        var key = string.Join("|", wanted.Select(i => $"{i.Chord}>{i.Control}{i.Index}{i.Kind}"));
        if (key == _inputsKey)
            return;
        _inputsKey = key;
        foreach (var id in _inputs.Keys)
            UnregisterHotKey(_hwnd, id);
        _inputs.Clear();
        var next = InputHotkeyBase;
        foreach (var input in wanted)
        {
            if (ParseHotkey(input.Chord!, allowBareFunctionKey: true) is not { } parsed)
            {
                log.LogWarning("Input shortcut '{Chord}' is not valid: use a modifier, or F13 to F24 alone", input.Chord);
                continue;
            }
            var repeat = input.Delta is null ? ModNoRepeat : 0; // a fast knob may send held-down repeats
            if (!RegisterHotKey(_hwnd, next, parsed.Modifiers | repeat, parsed.Key))
            {
                log.LogWarning("Input shortcut {Chord} is taken by another app or listed twice", input.Chord);
                continue;
            }
            _inputs[next++] = input;
        }
    }

    /// <summary>"Ctrl+Alt+D" → RegisterHotKey modifiers and virtual key; null if it has no modifier or no key.</summary>
    internal static (int Modifiers, int Key)? ParseHotkey(string text, bool allowBareFunctionKey = false)
    {
        IReadOnlyList<ushort> keys;
        try
        {
            keys = Dockhand.Actions.Desktop.WindowsInput.ParseChord(text);
        }
        catch (FormatException)
        {
            return null;
        }
        var mods = 0;
        int? key = null;
        foreach (var k in keys)
        {
            switch (k)
            {
                case 0x11: mods |= 0x2; break; // Ctrl
                case 0x12: mods |= 0x1; break; // Alt
                case 0x10: mods |= 0x4; break; // Shift
                case 0x5B: mods |= 0x8; break; // Win
                default: key = k; break;
            }
        }
        if (key is not { } vk)
            return null;
        // A pad can send F13 to F24 on their own: no keyboard has those keys, so nothing else needs them.
        return mods != 0 || (allowBareFunctionKey && vk is >= 0x7C and <= 0x87) ? (mods, vk) : null;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping = true;
        runtime.StateChanged -= OnStateChanged;
        profiles.Changed -= OnProfileChanged;
        if (_hwnd != IntPtr.Zero)
            PostMessageW(_hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
        _thread?.Join(TimeSpan.FromSeconds(2));
        return Task.CompletedTask;
    }

    private void OnStateChanged()
    {
        if (_hwnd != IntPtr.Zero)
            PostMessageW(_hwnd, UpdateMessage, IntPtr.Zero, IntPtr.Zero);
    }

    private void Loop()
    {
        try
        {
            _proc = WindowProc;
            var instance = GetModuleHandleW(null);
            var wc = new WndClassEx
            {
                cbSize = Marshal.SizeOf<WndClassEx>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                hInstance = instance,
                lpszClassName = "Dockhand.Tray",
            };
            RegisterClassExW(ref wc);
            _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
            // A normal window that is never shown. A message-only one misses broadcasts such as TaskbarCreated.
            _hwnd = CreateWindowExW(WsExToolWindow, wc.lpszClassName, "Dockhand", WsPopup, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            _icon = LoadAppIcon();
            AddIcon();
            UpdateHotkey();
            UpdateInputs();
            WatchesLock = WTSRegisterSessionNotification(_hwnd, 0);
            if (!WatchesLock)
                log.LogWarning("Windows won't report locking (error {Error}); no screensaver while locked", Marshal.GetLastWin32Error());
            // Modern standby often shows only as the display turning off and on.
            var display = DisplayState;
            _displayHook = RegisterPowerSettingNotification(_hwnd, ref display, 0);
            if (!WatchesDisplay)
                log.LogWarning("Windows won't report the display turning on (error {Error})", Marshal.GetLastWin32Error());
            // Runs on this thread, between messages. Switching passes through other windows (Alt+Tab,
            // the taskbar), so wait until it settles before looking.
            _frontChanged = (_, _, _, _, _, _, _) => SetTimer(_hwnd, FrontTimer, 200, IntPtr.Zero);
            _frontHook = SetWinEventHook(EventForeground, EventForeground, IntPtr.Zero, _frontChanged, 0, 0, 0);
            if (!WatchesFront)
                log.LogWarning("Windows won't report the window in front; pages won't follow apps");
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Tray icon unavailable");
            return;
        }
        finally
        {
            _ready.Set();
        }

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    private static IntPtr LoadAppIcon()
    {
        if (Environment.ProcessPath is { } exe && ExtractIconExW(exe, 0, IntPtr.Zero, out var small, 1) > 0 && small != IntPtr.Zero)
            return small;
        return LoadIconW(IntPtr.Zero, (IntPtr)32512); // IDI_APPLICATION
    }

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == CallbackMessage)
            {
                switch ((int)(lParam.ToInt64() & 0xFFFF))
                {
                    case NinSelect:
                    case NinKeySelect:
                        // No deck plugged in: the click opens the on-screen deck instead of the editor.
                        if (runtime.Model is null)
                            OpenPopup();
                        else
                            OpenEditor();
                        break;
                    case WmContextMenu:
                        ShowMenu();
                        break;
                }
                return IntPtr.Zero;
            }
            if (msg == WmHotkey && wParam.ToInt32() == PopupHotkeyId)
            {
                OpenPopup();
                return IntPtr.Zero;
            }
            if (msg == WmHotkey && _inputs.TryGetValue(wParam.ToInt32(), out var input))
            {
                runtime.Trigger(input);
                return IntPtr.Zero;
            }
            if (msg == HotkeyMessage)
            {
                UpdateHotkey();
            UpdateInputs();
                return IntPtr.Zero;
            }
            if (msg == UpdateMessage)
            {
                Notify(NimModify);
                return IntPtr.Zero;
            }
            if (msg == _taskbarCreated && _taskbarCreated != 0)
            {
                AddIcon(); // Explorer restarted
                return IntPtr.Zero;
            }
            if (msg == WmSessionChange)
            {
                switch (wParam.ToInt32())
                {
                    case SessionLock:
                        runtime.SetLocked(true);
                        break;
                    case SessionUnlock:
                        runtime.SetLocked(false);
                        break;
                }
                return IntPtr.Zero;
            }
            if (msg == WmPowerBroadcast)
            {
                switch (wParam.ToInt32())
                {
                    case ResumeAutomatic or ResumeSuspend:
                        log.LogInformation("The PC woke up");
                        runtime.OnPcResumed();
                        break;
                    case PowerSettingChange when lParam != IntPtr.Zero && Marshal.PtrToStructure<Guid>(lParam) == DisplayState:
                        var state = Marshal.ReadInt32(lParam, 20); // after the GUID and the length: 0 off, 1 on, 2 dimmed
                        if (state == 1 && _displayOff)
                        {
                            log.LogInformation("The display turned on");
                            runtime.OnPcResumed();
                        }
                        _displayOff = state == 0 || (_displayOff && state != 1);
                        break;
                }
                return 1;
            }
            if (msg == WmTimer && wParam == FrontTimer)
            {
                KillTimer(_hwnd, FrontTimer);
                if (FrontWindow.Program(Environment.ProcessId) is { } program)
                    runtime.SetFrontApp(program);
                return IntPtr.Zero;
            }
            if (msg == WmClose && !_stopping)
            {
                lifetime.StopApplication(); // e.g. the installer asks: quit properly, not just the icon
                return IntPtr.Zero;
            }
            if (msg == WmDestroy)
            {
                WTSUnRegisterSessionNotification(_hwnd);
                UnhookWinEvent(_frontHook);
                if (_displayHook != IntPtr.Zero)
                    UnregisterPowerSettingNotification(_displayHook);
                UnregisterHotKey(_hwnd, PopupHotkeyId);
                foreach (var id in _inputs.Keys)
                    UnregisterHotKey(_hwnd, id);
                Notify(NimDelete);
                PostQuitMessage(0);
                return IntPtr.Zero;
            }
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Tray action failed");
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void AddIcon()
    {
        Notify(NimAdd);
        var data = Data();
        data.uVersion = NotifyIconVersion4;
        Shell_NotifyIconW(NimSetVersion, ref data);
    }

    private void Notify(int message)
    {
        var data = Data();
        Shell_NotifyIconW(message, ref data);
    }

    private NotifyIconData Data() => new()
    {
        cbSize = Marshal.SizeOf<NotifyIconData>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = NifMessage | NifIcon | NifTip | NifShowTip,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = Tooltip(),
        szInfo = "",
        szInfoTitle = "",
    };

    internal string Tooltip()
    {
        var device = runtime.Model?.Name ?? "no deck (virtual only)";
        var text = $"Dockhand · {device} · {runtime.CurrentPage}{(runtime.IsAsleep ? " · screen off" : "")}";
        return text.Length > 127 ? text[..127] : text;
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        var pages = CreatePopupMenu();
        try
        {
            AppendMenuW(menu, MfString | MfGrayed, 0, runtime.Model is { } m ? $"{m.Name} connected" : "No deck connected");
            AppendMenuW(menu, MfSeparator, 0, null);
            AppendMenuW(menu, MfString, CmdOpenEditor, "Open editor");
            AppendMenuW(menu, MfString, CmdPopup, string.IsNullOrWhiteSpace(_hotkey) ? "On-screen deck" : $"On-screen deck\t{_hotkey}");
            var link = remote.Link;
            AppendMenuW(menu, MfString | (link is null ? MfGrayed : 0), CmdRemote, link is null ? "Phone remote (off: turn on in the editor)" : "Phone remote: open link");
            var list = runtime.Pages;
            for (var i = 0; i < list.Count; i++)
                AppendMenuW(pages, MfString | (list[i] == runtime.CurrentPage ? MfChecked : 0), CmdPageBase + i, list[i]);
            AppendMenuW(menu, MfPopup | (list.Count == 0 ? MfGrayed : 0), (int)pages, "Page");
            AppendMenuW(menu, MfString | (runtime.IsAsleep ? MfChecked : 0), CmdScreen, "Screen off");
            AppendMenuW(menu, MfString, CmdReconnect, "Reconnect deck");
            AppendMenuW(menu, MfSeparator, 0, null);
            AppendMenuW(menu, MfString, CmdProfileFolder, "Open profile folder");
            AppendMenuW(menu, MfString, CmdLogs, "Open logs");
            AppendMenuW(menu, MfSeparator, 0, null);
            AppendMenuW(menu, MfString, CmdQuit, "Quit Dockhand");
            SetMenuDefaultItem(menu, CmdOpenEditor, 0);

            GetCursorPos(out var pt);
            SetForegroundWindow(_hwnd); // otherwise the menu does not close when clicking elsewhere
            var cmd = TrackPopupMenuEx(menu, TpmReturnCmd | TpmRightButton, pt.X, pt.Y, _hwnd, IntPtr.Zero);
            PostMessageW(_hwnd, 0, IntPtr.Zero, IntPtr.Zero);
            Run(cmd, list);
        }
        finally
        {
            DestroyMenu(menu); // also destroys the submenu
        }
    }

    private void Run(int cmd, IReadOnlyList<string> pages)
    {
        switch (cmd)
        {
            case CmdOpenEditor:
                OpenEditor();
                break;
            case CmdPopup:
                OpenPopup();
                break;
            case CmdRemote when remote.Link is { } url:
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); // open it here; send or scan it from the browser
                break;
            case CmdScreen:
                if (runtime.IsAsleep) runtime.Wake(); else runtime.Sleep();
                break;
            case CmdReconnect:
                runtime.ReconnectDeck();
                break;
            case CmdProfileFolder:
                Shell(paths.ConfigDirectory);
                break;
            case CmdLogs:
                Shell(paths.LogsDirectory);
                break;
            case CmdQuit:
                lifetime.StopApplication();
                break;
            case >= CmdPageBase when cmd - CmdPageBase < pages.Count:
                runtime.GoToPage(pages[cmd - CmdPageBase]);
                break;
        }
    }

    private static void OpenEditor()
    {
        if (Environment.ProcessPath is { } exe)
            Process.Start(new ProcessStartInfo(exe, "edit") { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory })?.Dispose();
    }

    /// <summary>Opens the on-screen deck, or closes it if it is open (the popup process handles the toggle).</summary>
    private static void OpenPopup()
    {
        if (Environment.ProcessPath is { } exe)
            Process.Start(new ProcessStartInfo(exe, "popup") { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory })?.Dispose();
    }

    private static void Shell(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
    }

    // ---- Win32 ----

    private const int WmApp = 0x8000, WmClose = 0x0010, WmDestroy = 0x0002, WmContextMenu = 0x007B, WmHotkey = 0x0312;
    private const int ModNoRepeat = 0x4000;
    private const int NinSelect = 0x0400, NinKeySelect = 0x0401;
    private const int NimAdd = 0, NimModify = 1, NimDelete = 2, NimSetVersion = 4, NotifyIconVersion4 = 4;
    private const int NifMessage = 0x1, NifIcon = 0x2, NifTip = 0x4, NifShowTip = 0x80;
    private const int MfString = 0x0, MfGrayed = 0x1, MfChecked = 0x8, MfPopup = 0x10, MfSeparator = 0x800;
    private const int TpmReturnCmd = 0x100, TpmRightButton = 0x2;
    private const int WmSessionChange = 0x02B1, SessionLock = 7, SessionUnlock = 8;
    private const int WmTimer = 0x0113, EventForeground = 0x0003;
    private const int WmPowerBroadcast = 0x0218, ResumeSuspend = 0x7, ResumeAutomatic = 0x12, PowerSettingChange = 0x8013;
    private static readonly Guid DisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47"); // GUID_CONSOLE_DISPLAY_STATE
    private const nint FrontTimer = 1;
    private const int WsPopup = unchecked((int)0x80000000), WsExToolWindow = 0x80;

    private delegate IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public int cbSize;
        public int style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr hwnd;
        public int message;
        public IntPtr wParam;
        public IntPtr lParam;
        public int time;
        public Point pt;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WndClassEx wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessageW(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(int exStyle, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Msg msg, IntPtr hwnd, int min, int max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Msg msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref Msg msg);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(IntPtr menu, int flags, nint id, string? text);
    [DllImport("user32.dll")] private static extern bool SetMenuDefaultItem(IntPtr menu, int item, int byPosition);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu, int flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr LoadIconW(IntPtr instance, IntPtr name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int ExtractIconExW(string file, int index, IntPtr large, out IntPtr small, int count);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(int message, ref NotifyIconData data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, int modifiers, int key);
    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSRegisterSessionNotification(IntPtr hwnd, int flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, int flags);
    [DllImport("user32.dll")] private static extern bool UnregisterPowerSettingNotification(IntPtr handle);
    [DllImport("wtsapi32.dll")] private static extern bool WTSUnRegisterSessionNotification(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(int min, int max, IntPtr module, WinEventProc proc, int process, int thread, int flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern nint SetTimer(IntPtr hwnd, nint id, int ms, IntPtr proc);
    [DllImport("user32.dll")] private static extern bool KillTimer(IntPtr hwnd, nint id);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
