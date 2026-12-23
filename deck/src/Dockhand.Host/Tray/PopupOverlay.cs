using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Dockhand.Core.Popups;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Dockhand.Host.Tray;

/// <summary>
/// Shows a menu at the bottom of the screen you are working on. A plain Win32 layered
/// window: it opens at once, never takes the keyboard focus, lets clicks through and loads no UI
/// framework. Its thread starts with the first popup.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class PopupOverlay(ILogger<PopupOverlay> log) : IPopupDisplay, IDisposable
{
    private readonly object _gate = new();
    private Thread? _thread;
    private WndProc? _proc; // keeps the delegate alive for the native callback
    private static int _instances;
    // One per instance: Windows keeps a class, and with it the first instance's callback, for the whole process.
    private readonly string _class = $"Dockhand.Popup.{Interlocked.Increment(ref _instances)}";
    private IntPtr _hwnd;
    private PopupPicture? _picture; // the newest one; older ones are skipped
    private bool _posted, _disposed, _failed;

    // Only used on the window's thread.
    private IntPtr _memory, _bitmap, _previous, _bits;
    private int _width, _height;
    private bool _shown;
    private Rect _area;
    private float _scale = 1;

    public bool IsAvailable => !_failed;

    /// <summary>For tests.</summary>
    internal IntPtr Window => _hwnd;

    public void Show(PopupPicture picture) => Update(picture);

    public void Hide() => Update(null);

    private void Update(PopupPicture? picture)
    {
        lock (_gate)
        {
            _picture = picture;
            if (_disposed || _failed)
                return;
            if (_thread is null)
            {
                if (picture is null)
                    return;
                _thread = new Thread(Loop) { IsBackground = true, Name = "Menu" };
                _thread.Start();
            }
            if (_hwnd != IntPtr.Zero && !_posted)
                _posted = PostMessageW(_hwnd, UpdateMessage, IntPtr.Zero, IntPtr.Zero);
        }
    }

    private void Loop()
    {
        try
        {
            // Real pixels on this thread only; otherwise Windows would stretch the picture and blur it.
            SetThreadDpiAwarenessContext(PerMonitorAwareV2);
            _proc = WindowProc;
            var instance = GetModuleHandleW(null);
            var wc = new WndClassEx
            {
                cbSize = Marshal.SizeOf<WndClassEx>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                hInstance = instance,
                lpszClassName = _class,
            };
            RegisterClassExW(ref wc);
            var window = CreateWindowExW(WsExLayered | WsExTransparent | WsExTopmost | WsExToolWindow | WsExNoActivate,
                wc.lpszClassName, "Dockhand popup", WsPopup, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (window == IntPtr.Zero)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            _memory = CreateCompatibleDC(IntPtr.Zero);
            lock (_gate)
            {
                _hwnd = window;
                _posted = PostMessageW(window, _disposed ? WmClose : UpdateMessage, IntPtr.Zero, IntPtr.Zero);
            }
            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
                DispatchMessageW(ref msg);
        }
        catch (Exception ex)
        {
            _failed = true; // knobs keep their normal press from now on
            log.LogWarning(ex, "Menus are unavailable");
        }
        finally
        {
            FreeBitmap();
            if (_memory != IntPtr.Zero)
                DeleteDC(_memory);
            UnregisterClassW(_class, GetModuleHandleW(null));
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case UpdateMessage:
                try
                {
                    Draw(hwnd);
                }
                catch (Exception ex)
                {
                    log.LogWarning(ex, "Could not draw the menu");
                }
                return IntPtr.Zero;
            case WmDestroy:
                PostQuitMessage(0);
                return IntPtr.Zero;
            default:
                return DefWindowProcW(hwnd, msg, wParam, lParam);
        }
    }

    private void Draw(IntPtr hwnd)
    {
        PopupPicture? picture;
        lock (_gate)
        {
            _posted = false;
            picture = _picture;
        }
        if (picture is null)
        {
            if (_shown)
                ShowWindow(hwnd, 0);
            _shown = false;
            return;
        }
        if (!_shown)
            FindScreen();
        var width = (int)MathF.Ceiling(picture.Size.Width * _scale);
        var height = (int)MathF.Ceiling(picture.Size.Height * _scale);
        EnsureBitmap(width, height);
        using (var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul), _bits, width * 4))
        {
            picture.Paint(surface.Canvas, _scale);
            surface.Canvas.Flush();
        }
        var at = new Point { X = (_area.Left + _area.Right - width) / 2, Y = _area.Bottom - height };
        var size = new Point { X = width, Y = height };
        var from = new Point();
        var blend = new BlendFunction { SourceConstantAlpha = (byte)(255 * Math.Clamp(picture.Opacity, 0, 1)), AlphaFormat = 1 };
        if (!UpdateLayeredWindow(hwnd, IntPtr.Zero, ref at, ref size, _memory, ref from, 0, ref blend, UlwAlpha))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        if (!_shown)
        {
            SetWindowPos(hwnd, TopMost, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoActivate | SwpShowWindow);
            _shown = true;
            log.LogInformation("Menu on the screen at {X},{Y}, {Width}x{Height}, scale {Scale}", at.X, at.Y, width, height, _scale);
        }
    }

    /// <summary>The screen with the window in front, so the popup is where you are looking.</summary>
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

    private const int UpdateMessage = 0x8001, WmClose = 0x0010, WmDestroy = 0x0002;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExTopmost = 0x8, WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExLayered = 0x80000, WsExNoActivate = 0x08000000;
    private const int SwpNoSize = 0x1, SwpNoMove = 0x2, SwpNoActivate = 0x10, SwpShowWindow = 0x40;
    private const int MonitorDefaultToPrimary = 1, UlwAlpha = 2;
    private static readonly IntPtr TopMost = -1, PerMonitorAwareV2 = -4;

    private delegate IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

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

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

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

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public Rect rcMonitor;
        public Rect rcWork;
        public int dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WndClassEx wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClassW(string cls, IntPtr instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowExW(int exStyle, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Msg msg, IntPtr hwnd, int min, int max);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref Msg msg);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, int flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr screen, ref Point at, ref Point size, IntPtr source, ref Point from, int key, ref BlendFunction blend, int flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out int x, out int y);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfoHeader info, int usage, out IntPtr bits, IntPtr section, int offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
}
