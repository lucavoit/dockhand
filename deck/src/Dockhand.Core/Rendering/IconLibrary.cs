using System.Collections.Concurrent;
using System.IO.Compression;
using SkiaSharp;

namespace Dockhand.Core.Rendering;

/// <summary>
/// The built-in icons, shipped compressed inside the app and drawn as vectors on a 24-unit grid:
/// <list type="bullet">
/// <item>Lucide line icons (ISC licence, Icons/Lucide-LICENSE.txt), about 2,500, named e.g. <c>"mic"</c>;</item>
/// <item>Simple Icons brand logos (CC0, Icons/SimpleIcons-*.md; the logos stay their owners'
/// trademarks), about 3,500, filled, with the brand colour, named e.g. <c>"brand:spotify"</c>.</item>
/// </list>
/// A key's <c>icon</c> setting names one or gives an image file path.
/// </summary>
public static class IconLibrary
{
    public const string BrandPrefix = "brand:";

    /// <param name="Title">Display name ("Spotify"); the name itself for line icons.</param>
    /// <param name="BrandColor">The brand's colour, for brand logos.</param>
    public sealed record Entry(string Name, string Title, string[] Tags, string PathData, SKColor? BrandColor)
    {
        public bool IsBrand => BrandColor is not null;
    }

    private static readonly Lazy<Dictionary<string, Entry>> All = new(Load);
    private static readonly ConcurrentDictionary<string, SKPath> Paths = new();

    public static IReadOnlyCollection<Entry> Entries => All.Value.Values;

    public static bool Contains(string? name) => name is { Length: > 0 } && All.Value.ContainsKey(name);

    public static Entry? Find(string? name) => name is { Length: > 0 } && All.Value.TryGetValue(name, out var e) ? e : null;

    /// <summary>
    /// Icons whose name or tags contain every word of <paramref name="query"/>; name matches first.
    /// <paramref name="brands"/>: true for brand logos only, false for line icons only, null for both.
    /// </summary>
    public static IReadOnlyList<Entry> Search(string? query, int max = 200, bool? brands = null)
    {
        var words = (query ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var pool = All.Value.Values.Where(e => brands is null || e.IsBrand == brands);
        if (words.Length == 0)
            return [.. pool.Take(max)];
        static string Key(Entry e) => e.IsBrand ? e.Name[BrandPrefix.Length..] + " " + e.Title.ToLowerInvariant() : e.Name;
        return
        [
            .. pool
                .Select(e => (e, score: words.All(w => Key(e).Contains(w)) ? 0
                    : words.All(w => Key(e).Contains(w) || e.Tags.Any(t => t.Contains(w, StringComparison.OrdinalIgnoreCase))) ? 1 : 2))
                .Where(x => x.score < 2)
                .OrderBy(x => x.score).ThenBy(x => x.e.Name.Length).ThenBy(x => x.e.Name, StringComparer.Ordinal)
                .Take(max)
                .Select(x => x.e),
        ];
    }

    /// <summary>The icon's outline on the 24×24 grid, or null for an unknown name.</summary>
    public static SKPath? Path(string name) =>
        All.Value.TryGetValue(name, out var entry) ? Paths.GetOrAdd(name, _ => SKPath.ParseSvgPathData(entry.PathData) ?? new SKPath()) : null;

    /// <summary>
    /// A brand's colour made readable on dark keys: near-black logos (GitHub, X…) come back white.
    /// Null for line icons.
    /// </summary>
    public static SKColor? KeyColor(string? name)
    {
        if (Find(name)?.BrandColor is not { } c)
            return null;
        var luminance = (0.2126f * c.Red + 0.7152f * c.Green + 0.0722f * c.Blue) / 255f;
        return luminance < 0.22f ? new SKColor(0xEE, 0xF1, 0xF6) : c;
    }

    private static Dictionary<string, Entry> Load()
    {
        var result = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        foreach (var parts in Lines("Icons.lucide.txt.gz"))
        {
            if (parts.Length == 3)
                result[parts[0]] = new Entry(parts[0], parts[0], parts[1].Length == 0 ? [] : parts[1].Split(','), parts[2], null);
        }
        foreach (var parts in Lines("Icons.simple-icons.txt.gz"))
        {
            if (parts.Length == 4)
            {
                var names = parts[1].Split(',');
                result[BrandPrefix + parts[0]] = new Entry(BrandPrefix + parts[0], names[0], names, parts[3], KeyCanvas.Color("#" + parts[2]));
            }
        }
        return result;
    }

    private static IEnumerable<string[]> Lines(string resource)
    {
        using var stream = typeof(IconLibrary).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException("Built-in icons are missing: " + resource);
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        while (reader.ReadLine() is { } line)
            yield return line.Split('\t');
    }
}
