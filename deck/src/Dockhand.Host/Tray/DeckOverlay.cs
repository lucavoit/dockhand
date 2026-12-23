using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Dockhand.Core.Configuration;
using Dockhand.Core.Popups;
using Dockhand.Core.Runtime;
using Dockhand.Device;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Dockhand.Host.Tray;

/// <summary>
/// The on-screen deck: your keys in a small window at the corner of the screen you are working on, for
/// when the deck is unplugged or out of reach. It is a plain Win32 layered window like the menus
/// (<see cref="PopupOverlay"/>), drawn by <see cref="DeckOverlayModel"/>: it opens at once inside the
/// running service, never takes the keyboard focus, and loads no UI framework. While it is open, a
/// keyboard hook turns 1-9, the arrows, Enter, Tab and Esc into deck input and swallows those keys, and a
/// mouse hook closes it when you click elsewhere. Both hooks exist only while the window is shown.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class DeckOverlay(DeckRuntime runtime, ProfileStore profiles, ILogger<DeckOverlay> log) : IDeckOverlay, IDisposable
{
    private readonly object _gate = new();
    private readonly DeckOverlayModel _model = new();
    private Thread? _thread;
    private IntPtr _hwnd;
    private bool _disposed, _failed;

    // Only used on the window's thread.
    private WndProc? _proc;
    private HookProc? _keyboardProc, _mouseProc;
    private IntPtr _keyboardHook, _mouseHook, _memory, _bitmap, _previous, _bits;
    private int _width, _height;
    private bool _shown;
    private Rect _area;
    private float _scale = 1;
    private readonly HashSet<uint> _swallowed = [];

    /// <summary>For tests.</summary>
    internal IntPtr Window => _hwnd;
    internal bool IsShown => _shown;

    public void Toggle() => Post(ToggleMessage);

    public void Close() => Post(HideMessage);

    private void Post(int message)
    {
        lock (_gate)
        {
            if (_disposed || _failed)
                return;
            if (_thread is null)
            {
                if (message == HideMessage)
                    return;
                _thread = new Thread(Loop) { IsBackground = true, Name = "On-screen deck" };
                _pending = message;
                _thread.Start();
                return;
            }
            if (_hwnd != IntPtr.Zero)
                PostMessageW(_hwnd, message, IntPtr.Zero, IntPtr.Zero);
            else
                _pending = message;
        }
    }

    private int _pending;

    private void Loop()
    {
        try
        {
            SetThreadDpiAwarenessContext(PerMonitorAwareV2);
            _proc = WindowProc;
            var instance = GetModuleHandleW(null);
            var wc = new WndClassEx
            {
                cbSize = Marshal.SizeOf<WndClassEx>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                hInstance = instance,
                hCursor = LoadCursorW(IntPtr.Zero, new IntPtr(32512)),
                lpszClassName = "Dockhand.Deck",
            };
            RegisterClassExW(ref wc);
            var window = CreateWindowExW(WsExLayered | WsExTopmost | WsExToolWindow | WsExNoActivate,
                wc.lpszClassName, "Dockhand", WsPopup, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (window == IntPtr.Zero)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            _memory = CreateCompatibleDC(IntPtr.Zero);
            lock (_gate)
            {
                _hwnd = window;
                if (_pending != 0)
                    PostMessageW(window, _pending, IntPtr.Zero, IntPtr.Zero);
                _pending = 0;
            }
            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
                DispatchMessageW(ref msg);
        }
        catch (Exception ex)
        {
            _failed = true;
            log.LogWarning(ex, "The on-screen deck is unavailable");
        }
        finally
        {
            Unhook();
            FreeBitmap();
            if (_memory != IntPtr.Zero)
                DeleteDC(_memory);
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            switch (msg)
            {
                case ToggleMessage:
                    if (_shown)
                        Hide(hwnd);
                    else
                        Open(hwnd);
                    return IntPtr.Zero;
                case HideMessage:
                    Hide(hwnd);
                    return IntPtr.Zero;
                case KeyUpMessage:
                    LetGo(hwnd, (uint)wParam.ToInt64());
                    return IntPtr.Zero;
                case WmLButtonUp or WmCaptureChanged:
                    LetGo(hwnd, 0);
                    return IntPtr.Zero;
                case KeyMessage:
                    OnKey(hwnd, (uint)wParam.ToInt64(), lParam != IntPtr.Zero);
                    return IntPtr.Zero;
                case WmTimer:
                    Refresh(hwnd);
                    return IntPtr.Zero;
                case WmLButtonDown:
                    SetCapture(hwnd); // so that letting go outside is noticed too
                    Run(hwnd, _model.Click(X(lParam) / _scale, Y(lParam) / _scale), by: 0);
                    if (_held is null)
                        ReleaseCapture();
                    Draw(hwnd);
                    return IntPtr.Zero;
                case WmMouseMove:
                    if (_model.Hover(X(lParam) / _scale, Y(lParam) / _scale))
                        Draw(hwnd);
                    return IntPtr.Zero;
                case WmMouseWheel:
                    var at = new Point { X = unchecked((short)(lParam.ToInt64() & 0xFFFF)), Y = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF)) };
                    ScreenToClient(hwnd, ref at);
                    if (_model.KnobAt(at.X / _scale, at.Y / _scale) is { } knob)
                        runtime.Simulate(new InputEvent(Control.Knob(knob), InputKind.Turn, unchecked((short)((wParam.ToInt64() >> 16) & 0xFFFF)) > 0 ? 1 : -1));
                    return IntPtr.Zero;
                case WmMouseActivate:
                    return new IntPtr(MaNoActivate);
                case WmDestroy:
                    PostQuitMessage(0);
                    return IntPtr.Zero;
            }
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "On-screen deck failed");
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private static int X(IntPtr lParam) => unchecked((short)(lParam.ToInt64() & 0xFFFF));
    private static int Y(IntPtr lParam) => unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));

    // ---- open, close, refresh ----

    private void Open(IntPtr hwnd)
    {
        FindScreen();
        _model.Update(runtime.Snapshot());
        _shown = true;
        Draw(hwnd);
        SetWindowPos(hwnd, TopMost, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoActivate | SwpShowWindow);
        _keyboardProc = KeyboardHook;
        _mouseProc = MouseHook;
        var module = GetModuleHandleW(null);
        _keyboardHook = SetWindowsHookExW(WhKeyboardLl, _keyboardProc, module, 0);
        _mouseHook = SetWindowsHookExW(WhMouseLl, _mouseProc, module, 0);
        if (_keyboardHook == IntPtr.Zero)
            log.LogWarning("The on-screen deck can't read the keyboard; the mouse still works");
        SetTimer(hwnd, 1, 250, IntPtr.Zero);
    }

    private void Hide(IntPtr hwnd)
    {
        if (!_shown)
            return;
        _shown = false;
        if (_held is { } held)
        {
            _held = null;
            runtime.Simulate(new InputEvent(held.Control, InputKind.Up));
        }
        ReleaseCapture();
        KillTimer(hwnd, 1);
        Unhook();
        ShowWindow(hwnd, 0);
    }

    private void Unhook()
    {
        if (_keyboardHook != IntPtr.Zero)
            UnhookWindowsHookEx(_keyboardHook);
        if (_mouseHook != IntPtr.Zero)
            UnhookWindowsHookEx(_mouseHook);
        _keyboardHook = _mouseHook = IntPtr.Zero;
        _swallowed.Clear();
    }

    private void Refresh(IntPtr hwnd)
    {
        var before = _model.Version;
        _model.Update(runtime.Snapshot(before));
        if (_model.Version != before)
            Draw(hwnd);
    }

    private void OnKey(IntPtr hwnd, uint vk, bool shift)
    {
        OverlayCommand? command = vk switch
        {
            0x1B => _model.Handle(OverlayKey.Escape),
            0x25 => _model.Handle(OverlayKey.Left),
            0x26 => _model.Handle(OverlayKey.Up),
            0x27 => _model.Handle(OverlayKey.Right),
            0x28 => _model.Handle(OverlayKey.Down),
            0x0D or 0x20 => _model.Handle(OverlayKey.Enter),
            0x09 => _model.Handle(shift ? OverlayKey.PreviousPage : OverlayKey.NextPage),
            0x21 => _model.Handle(OverlayKey.PreviousPage),
            0x22 => _model.Handle(OverlayKey.NextPage),
            0xBD or 0x6D => _model.Handle(OverlayKey.TurnLeft),
            0xBB or 0x6B => _model.Handle(OverlayKey.TurnRight),
            >= 0x31 and <= 0x39 => _model.Digit((int)vk - 0x30),
            >= 0x61 and <= 0x69 => _model.Digit((int)vk - 0x60),
            _ => null,
        };
        Run(hwnd, command, by: vk);
        Draw(hwnd);
    }

    /// <summary>The control being pressed here, and by which keyboard key (0 = the mouse).</summary>
    private (Control Control, uint By)? _held;

    /// <summary>The key or mouse button came up. Together with the press this makes long presses work here too.</summary>
    private void LetGo(IntPtr hwnd, uint by)
    {
        if (_held is not { } held || held.By != by)
            return;
        _held = null;
        runtime.Simulate(new InputEvent(held.Control, InputKind.Up));
        if (by == 0)
            ReleaseCapture();
        // A press that can still become a double press keeps the window open for the second one.
        var page = profiles.Current.Pages.GetValueOrDefault(runtime.CurrentPage);
        if (profiles.Current.Popup?.CloseAfterPress == true && page?.Get(held.Control)?.Double is null)
            Hide(hwnd);
    }

    private void Run(IntPtr hwnd, OverlayCommand? command, uint by)
    {
        switch (command)
        {
            case OverlayCommand.PressControl press:
                if (_held is { } before)
                    runtime.Simulate(new InputEvent(before.Control, InputKind.Up));
                _held = (press.Control, by);
                runtime.Simulate(new InputEvent(press.Control, InputKind.Down));
                break;
            case OverlayCommand.TurnKnob turn:
                runtime.Simulate(new InputEvent(Control.Knob(turn.Index), InputKind.Turn, turn.Delta));
                break;
            case OverlayCommand.GoToPage page:
                runtime.GoToPage(page.Name);
                _model.Update(runtime.Snapshot());
                break;
            case OverlayCommand.Close:
                Hide(hwnd);
                break;
        }
    }

    // ---- hooks (run on this thread; keep them quick) ----

    private static readonly HashSet<uint> Handled = [0x1B, 0x25, 0x26, 0x27, 0x28, 0x0D, 0x20, 0x09, 0x21, 0x22, 0xBD, 0x6D, 0xBB, 0x6B,
        0x31, 0x32, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x61, 0x62, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69];

    private IntPtr KeyboardHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && _shown)
        {
            var vk = (uint)Marshal.ReadInt32(lParam, 0);
            var flags = Marshal.ReadInt32(lParam, 8);
            var message = wParam.ToInt32();
            var injected = (flags & 0x10) != 0;
            if (!injected && message is WmKeyDown or WmSysKeyDown && Handled.Contains(vk) && !Held(0x11) && !Held(0x12) && !Held(0x5B) && !Held(0x5C))
            {
                if (!_swallowed.Add(vk) && vk is 0x0D or 0x20 or >= 0x31 and <= 0x39 or >= 0x61 and <= 0x69)
                    return new IntPtr(1); // held down: the keyboard repeats, the deck's key doesn't
                PostMessageW(_hwnd, KeyMessage, new IntPtr(vk), Held(0x10) ? new IntPtr(1) : IntPtr.Zero);
                return new IntPtr(1);
            }
            if (message is WmKeyUp or WmSysKeyUp && _swallowed.Remove(vk))
            {
                PostMessageW(_hwnd, KeyUpMessage, new IntPtr(vk), IntPtr.Zero);
                return new IntPtr(1); // the key was ours, so the matching release must not reach the other app
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private IntPtr MouseHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && _shown && wParam.ToInt32() is WmLButtonDown or WmRButtonDown or WmMButtonDown)
        {
            var at = new Point { X = Marshal.ReadInt32(lParam, 0), Y = Marshal.ReadInt32(lParam, 4) };
            if (GetWindowRect(_hwnd, out var r) && (at.X < r.Left || at.X >= r.Right || at.Y < r.Top || at.Y >= r.Bottom))
                PostMessageW(_hwnd, HideMessage, IntPtr.Zero, IntPtr.Zero); // the click itself goes on to the other app
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private static bool Held(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    // ---- drawing ----

    private void Draw(IntPtr hwnd)
    {
        var size = _model.Size;
        var width = (int)MathF.Ceiling(size.Width * _scale);
        var height = (int)MathF.Ceiling(size.Height * _scale);
        EnsureBitmap(width, height);
        using (var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul), _bits, width * 4))
        {
            _model.Paint(surface.Canvas, _scale);
            surface.Canvas.Flush();
        }
        // Bottom right of the work area, where the tray icon is; the picture's margin holds the shadow.
        var margin = (int)(DeckOverlayModel.Margin * _scale / 2);
        var at = new Point { X = _area.Right - width + margin, Y = _area.Bottom - height + margin };
        var sz = new Point { X = width, Y = height };
        var from = new Point();
        var blend = new BlendFunction { SourceConstantAlpha = 255, AlphaFormat = 1 };
        if (!UpdateLayeredWindow(hwnd, IntPtr.Zero, ref at, ref sz, _memory, ref from, 0, ref blend, UlwAlpha))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    private void FindScreen()
    {
        var monitor = MonitorFromWindow(GetForegroundWindow(), MonitorDefaultToPrimary);
        var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfoW(monitor, ref info);
        _area = info.rcWork;
        _scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 && dpi > 0 ? dpi / 96f : 1;
    }

    private void EnsureBitmap(int width, int height)
    {
        if (_bitmap != IntPtr.Zero && width == _width && height == _height)
            return;
        FreeBitmap();
        var header = new BitmapInfoHeader { biSize = Marshal.SizeOf<BitmapInfoHeader>(), biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 };
        _bitmap = CreateDIBSection(IntPtr.Zero, ref header, 0, out _bits, IntPtr.Zero, 0);
        if (_bitmap == IntPtr.Zero)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        _previous = SelectObject(_memory, _bitmap);
        (_width, _height) = (width, height);
    }

    private void FreeBitmap()
    {
        if (_bitmap == IntPtr.Zero)
            return;
        SelectObject(_memory, _previous);
        DeleteObject(_bitmap);
        _bitmap = _bits = IntPtr.Zero;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            if (_hwnd != IntPtr.Zero)
                PostMessageW(_hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
        }
        _thread?.Join(TimeSpan.FromSeconds(2));
    }

    // ---- Win32 ----

    private const int ToggleMessage = 0x8001, HideMessage = 0x8002, KeyMessage = 0x8003, KeyUpMessage = 0x8004;
    private const int WmClose = 0x0010, WmDestroy = 0x0002, WmTimer = 0x0113, WmMouseMove = 0x0200, WmMouseWheel = 0x020A, WmMouseActivate = 0x0021;
    private const int WmLButtonDown = 0x0201, WmLButtonUp = 0x0202, WmCaptureChanged = 0x0215, WmRButtonDown = 0x0204, WmMButtonDown = 0x0207;
    private const int WmKeyDown = 0x0100, WmKeyUp = 0x0101, WmSysKeyDown = 0x0104, WmSysKeyUp = 0x0105;
    private const int MaNoActivate = 3, WhKeyboardLl = 13, WhMouseLl = 14;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExTopmost = 0x8, WsExToolWindow = 0x80, WsExLayered = 0x80000, WsExNoActivate = 0x08000000;
    private const int SwpNoSize = 0x1, SwpNoMove = 0x2, SwpNoActivate = 0x10, SwpShowWindow = 0x40;
    private const int MonitorDefaultToPrimary = 1, UlwAlpha = 2;
    private static readonly IntPtr TopMost = -1, PerMonitorAwareV2 = -4;

    private delegate IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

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

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Msg { public IntPtr hwnd; public int message; public IntPtr wParam; public IntPtr lParam; public int time; public Point pt; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int cbSize; public Rect rcMonitor; public Rect rcWork; public int dwFlags; }
    [StructLayout(LayoutKind.Sequential)] private struct BlendFunction { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WndClassEx wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowExW(int exStyle, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Msg msg, IntPtr hwnd, int min, int max);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref Msg msg);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, int flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr screen, ref Point at, ref Point size, IntPtr source, ref Point from, int key, ref BlendFunction blend, int flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr instance, IntPtr name);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hwnd, ref Point at);
    [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr hwnd, int id, int ms, IntPtr proc);
    [DllImport("user32.dll")] private static extern bool KillTimer(IntPtr hwnd, int id);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookExW(int id, HookProc proc, IntPtr module, int thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out int x, out int y);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfoHeader info, int usage, out IntPtr bits, IntPtr section, int offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
}
