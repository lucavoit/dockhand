using System.Runtime.InteropServices;
using System.Text;
using SkiaSharp;

namespace Dockhand.Actions.ShareNot;

/// <summary>
/// Copies a capture: as a file, for Explorer, mail and chats, and a still picture also as an image,
/// for editors and documents. The program it is pasted into takes the form it likes.
/// </summary>
internal static class FileClipboard
{
    private const uint Dib = 8, FileDrop = 15, Movable = 2;

    public static void Copy(string path)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The clipboard needs Windows");
        // An animated GIF would lose its movement as an image.
        var image = ShareNotClient.IsVideo(path) || path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ? null : ToDib(path);
        for (var attempt = 0; !OpenClipboard(0); attempt++)
        {
            if (attempt == 10)
                throw new InvalidOperationException("Another program is using the clipboard");
            Thread.Sleep(30);
        }
        try
        {
            EmptyClipboard();
            Put(FileDrop, ToFileDrop(path));
            if (image is not null)
                Put(Dib, image);
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>A DROPFILES header, the path and two zeros, in UTF-16.</summary>
    internal static byte[] ToFileDrop(string path)
    {
        var data = new byte[20 + Encoding.Unicode.GetByteCount(path) + 4];
        BitConverter.TryWriteBytes(data.AsSpan(0), 20);
        BitConverter.TryWriteBytes(data.AsSpan(16), 1);
        Encoding.Unicode.GetBytes(path, data.AsSpan(20));
        return data;
    }

    /// <summary>A 32-bit bitmap without its file header, rows from the bottom up, on white where it was see-through.</summary>
    internal static byte[]? ToDib(string path)
    {
        using var image = SKImage.FromEncodedData(File.ReadAllBytes(path));
        if (image is null)
            return null;
        using var bitmap = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawImage(image, 0, 0);
        }
        var row = image.Width * 4;
        var data = new byte[40 + row * image.Height];
        BitConverter.TryWriteBytes(data.AsSpan(0), 40);
        BitConverter.TryWriteBytes(data.AsSpan(4), image.Width);
        BitConverter.TryWriteBytes(data.AsSpan(8), image.Height);
        BitConverter.TryWriteBytes(data.AsSpan(12), (short)1);
        BitConverter.TryWriteBytes(data.AsSpan(14), (short)32);
        BitConverter.TryWriteBytes(data.AsSpan(20), row * image.Height);
        var pixels = bitmap.GetPixelSpan();
        for (var y = 0; y < image.Height; y++)
            pixels.Slice(y * bitmap.RowBytes, row).CopyTo(data.AsSpan(40 + (image.Height - 1 - y) * row));
        return data;
    }

    private static void Put(uint format, byte[] data)
    {
        var memory = GlobalAlloc(Movable, (nuint)data.Length);
        var target = memory == 0 ? 0 : GlobalLock(memory);
        if (target == 0)
            throw new OutOfMemoryException("The capture is too big for the clipboard");
        Marshal.Copy(data, 0, target, data.Length);
        GlobalUnlock(memory);
        if (SetClipboardData(format, memory) == 0) // on success the memory belongs to Windows
            GlobalFree(memory);
    }

    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);
}
