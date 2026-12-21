using System.Collections.Concurrent;
using System.IO.Compression;
using SkiaSharp;

namespace Dockhand.Core.Rendering;

/// <summary>
/// The built-in icons: the Lucide set (ISC licence, see Icons/Lucide-LICENSE.txt), about 2,500 line
/// icons on a 24-unit grid, shipped compressed inside the app and drawn as vectors.
/// A key's <c>icon</c> setting names one (e.g. <c>"mic"</c>) or gives an image file path.
/// </summary>
public static class IconLibrary
{
    public sealed record Entry(string Name, string[] Tags, string PathData);

    private static readonly Lazy<Dictionary<string, Entry>> All = new(Load);
    private static readonly ConcurrentDictionary<string, SKPath> Paths = new();

    public static IReadOnlyCollection<Entry> Entries => All.Value.Values;

    public static bool Contains(string? name) => name is { Length: > 0 } && All.Value.ContainsKey(name);

    public static Entry? Find(string? name) => name is { Length: > 0 } && All.Value.TryGetValue(name, out var e) ? e : null;

    /// <summary>Icons whose name or tags contain every word of <paramref name="query"/>; name matches first.</summary>
    public static IReadOnlyList<Entry> Search(string? query, int max = 200)
    {
        var words = (query ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return [.. All.Value.Values.Take(max)];
        return
        [
            .. All.Value.Values
                .Select(e => (e, score: words.All(w => e.Name.Contains(w)) ? 0
                    : words.All(w => e.Name.Contains(w) || e.Tags.Any(t => t.Contains(w))) ? 1 : 2))
                .Where(x => x.score < 2)
                .OrderBy(x => x.score).ThenBy(x => x.e.Name.Length).ThenBy(x => x.e.Name, StringComparer.Ordinal)
                .Take(max)
                .Select(x => x.e),
        ];
    }

    /// <summary>The icon's outline on the 24×24 grid, or null for an unknown name.</summary>
    public static SKPath? Path(string name) =>
        All.Value.TryGetValue(name, out var entry) ? Paths.GetOrAdd(name, _ => SKPath.ParseSvgPathData(entry.PathData) ?? new SKPath()) : null;

    private static Dictionary<string, Entry> Load()
    {
        using var stream = typeof(IconLibrary).Assembly.GetManifestResourceStream("Icons.lucide.txt.gz")
            ?? throw new InvalidOperationException("Built-in icons are missing.");
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        var result = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        while (reader.ReadLine() is { } line)
        {
            var parts = line.Split('\t');
            if (parts.Length == 3)
                result[parts[0]] = new Entry(parts[0], parts[1].Length == 0 ? [] : parts[1].Split(','), parts[2]);
        }
        return result;
    }
}
