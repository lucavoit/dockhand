using System.Collections.Concurrent;
using SkiaSharp;

namespace Dockhand.Core.Rendering;

/// <summary>
/// A still or animated image (GIF, animated WebP) decoded once into frames. Keys pick the frame for
/// the current time, so an animation stays in step however often the key is redrawn.
/// </summary>
public sealed class AnimatedImage
{
    /// <summary>Frames shorter than this are shown longer: the deck takes ~15 uploads a second per key at most.</summary>
    public const int MinFrameMs = 66;

    private static readonly ConcurrentDictionary<string, (DateTime Written, AnimatedImage? Image)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly int[] _ends;

    private AnimatedImage(SKImage[] frames, int[] durations)
    {
        Frames = frames;
        Durations = durations;
        _ends = new int[durations.Length];
        var total = 0;
        for (var i = 0; i < durations.Length; i++)
            _ends[i] = total += durations[i];
        LoopMs = total;
    }

    public IReadOnlyList<SKImage> Frames { get; }
    public IReadOnlyList<int> Durations { get; }
    public int LoopMs { get; }
    public bool IsAnimated => Frames.Count > 1;
    public int Width => Frames[0].Width;
    public int Height => Frames[0].Height;

    /// <summary>How often a key showing this image should redraw.</summary>
    public TimeSpan FrameInterval => TimeSpan.FromMilliseconds(Math.Clamp(Durations.Min(), MinFrameMs, 1000));

    /// <summary>The frame to show <paramref name="elapsed"/> after the animation started.</summary>
    public SKImage FrameAt(TimeSpan elapsed)
    {
        if (!IsAnimated)
            return Frames[0];
        var t = (int)(elapsed.TotalMilliseconds % LoopMs);
        var index = Array.BinarySearch(_ends, t + 1);
        return Frames[Math.Min(index < 0 ? ~index : index, Frames.Count - 1)];
    }

    /// <summary>Loads (and caches until the file changes) an image file, or returns null when it is missing or unreadable.</summary>
    public static AnimatedImage? Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        var written = File.GetLastWriteTimeUtc(path);
        if (Cache.TryGetValue(path, out var hit) && hit.Written == written)
            return hit.Image;
        AnimatedImage? image;
        try
        {
            image = Decode(File.ReadAllBytes(path));
        }
        catch (IOException)
        {
            image = null;
        }
        Cache[path] = (written, image);
        return image;
    }

    public static AnimatedImage? Decode(byte[] data)
    {
        using var stream = new SKMemoryStream(data);
        using var codec = SKCodec.Create(stream);
        if (codec is null)
            return null;
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var frameInfos = codec.FrameInfo;
        if (frameInfos.Length <= 1)
        {
            var still = SKImage.FromEncodedData(data);
            return still is null ? null : new AnimatedImage([still], [1000]);
        }

        var frames = new SKImage[frameInfos.Length];
        var durations = new int[frameInfos.Length];
        var bitmaps = new SKBitmap[frameInfos.Length];
        try
        {
            for (var i = 0; i < frameInfos.Length; i++)
            {
                var bitmap = new SKBitmap(info);
                var required = frameInfos[i].RequiredFrame;
                if (required >= 0 && bitmaps[required] is { } prior)
                    prior.CopyTo(bitmap);
                else
                    bitmap.Erase(SKColors.Transparent);
                var options = new SKCodecOptions(i, required >= 0 ? required : -1);
                var result = codec.GetPixels(info, bitmap.GetPixels(), options);
                if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
                    throw new InvalidDataException($"Frame {i}: {result}");
                bitmaps[i] = bitmap;
                frames[i] = SKImage.FromPixelCopy(bitmap.PeekPixels());
                durations[i] = Math.Max(frameInfos[i].Duration <= 10 ? 100 : frameInfos[i].Duration, MinFrameMs);
            }
        }
        finally
        {
            foreach (var bitmap in bitmaps)
                bitmap?.Dispose();
        }
        return new AnimatedImage(frames, durations);
    }
}
