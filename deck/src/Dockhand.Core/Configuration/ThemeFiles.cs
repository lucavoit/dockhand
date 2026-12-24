using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dockhand.Core.Rendering;
using SkiaSharp;

namespace Dockhand.Core.Configuration;

/// <summary>A theme that can't be read, with a message for the user.</summary>
public sealed class ThemeFileException(string message) : Exception(message);

/// <summary>
/// Themes from outside: Dockhand's own files, Base16 colour schemes, classic Winamp skins and pictures. Only
/// colours, a font name and a look are taken over, whatever else a file holds.
/// </summary>
public static partial class ThemeFiles
{
    public const int MaxBytes = 8 * 1024 * 1024;
    public const string Extension = ".dockhand-theme.json";
    private const int MaxText = 256 * 1024;

    public const string GalleryUrl = "https://tinted-theming.github.io/tinted-gallery/", SchemesUrl = "https://github.com/tinted-theming/schemes", SkinsUrl = "https://skins.webamp.org";

    private static readonly JsonSerializerOptions Writing = new(ProfileJson.Options) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>What a shared theme file says besides the theme.</summary>
    private sealed record Shared(string App, string Name, DeckTheme Theme);

    public static (string Name, DeckTheme Theme) Read(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
            throw new ThemeFileException("This file is gone.");
        if (file.Length > MaxBytes)
            throw new ThemeFileException("This file is too big for a theme.");
        var name = Path.GetFileName(path);
        name = name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? name[..^Extension.Length] : Path.GetFileNameWithoutExtension(name);
        try
        {
            return Read(File.ReadAllBytes(path), name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ThemeFileException("This file can't be opened.");
        }
    }

    /// <param name="data">A theme file, a Base16 scheme or a .wsz skin.</param>
    /// <param name="name">Used if the file has no name inside.</param>
    public static (string Name, DeckTheme Theme) Read(byte[] data, string name)
    {
        if (data.Length > 1 && data[0] == 'P' && data[1] == 'K')
            return (Themes.Clean(name), FromSkin(PlaylistColors(data)));
        if (data.Length > MaxText)
            throw new ThemeFileException("This isn't a theme, a Base16 scheme or a Winamp skin.");
        return FromText(Encoding.UTF8.GetString(data).TrimStart('\uFEFF'), name);
    }

    /// <summary>A shared theme or a Base16 scheme, as text.</summary>
    public static (string Name, DeckTheme Theme) FromText(string text, string name = "Base16 scheme") => FromShared(text) ?? FromBase16(text, name);

    // ---- Dockhand's own ----

    public static string Write(string name, DeckTheme theme) => JsonSerializer.Serialize(new Shared("Dockhand", name, theme with { AsBefore = false }), Writing) + Environment.NewLine;

    private static (string Name, DeckTheme Theme)? FromShared(string text)
    {
        Shared? file;
        try
        {
            file = JsonSerializer.Deserialize<Shared>(text, ProfileJson.Options);
        }
        catch (JsonException)
        {
            return null; // a Base16 scheme can be JSON as well
        }
        if (file is not { App: "Dockhand", Theme: { } theme })
            return null;
        static string? Look(string? look) => look is KeyStyle.Modern or KeyStyle.Glass or KeyStyle.Cartoon ? look : null;
        static ThemeColors? Colors(ThemeColors? colors) => colors is null ? null
            : ThemeColors.Roles.Aggregate(new ThemeColors(), (all, role) => role.Get(colors) is { } c && HexColor().IsMatch(c) ? role.Set(all, c.ToLowerInvariant()) : all);
        return (Themes.Clean(file.Name), new DeckTheme
        {
            Look = Look(theme.Look), NightLook = Look(theme.NightLook), Font = FontName(theme.Font),
            Icons = theme.Icons is DeckTheme.One or DeckTheme.Two ? theme.Icons : null,
            Day = Colors(theme.Day) ?? new ThemeColors(), Night = Colors(theme.Night),
        });
    }

    private static string? FontName(string? name) =>
        name?.Trim() is { Length: > 0 and <= 60 } font && !font.Any(char.IsControl) ? font : null;

    // ---- Base16 ----

    /// <summary>The colours used, by their place in a scheme: 00 background, 05 text, 0D blue, 0E purple, 0B green, 09 orange.</summary>
    private static readonly int[] Used = [0x0, 0x2, 0x5, 0x7, 0x9, 0xB, 0xD, 0xE];

    private static (string Name, DeckTheme Theme) FromBase16(string text, string name)
    {
        var colors = new Dictionary<int, SKColor>();
        foreach (Match m in Base16Color().Matches(text))
            colors[int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)] = KeyCanvas.Color("#" + m.Groups[2].Value);
        var missing = Used.Where(c => !colors.ContainsKey(c)).ToList();
        if (missing.Count == Used.Length)
            throw new ThemeFileException("No theme found in it. A Base16 scheme has lines like base00: \u201C002b36\u201D.");
        if (missing.Count > 0)
            throw new ThemeFileException($"This scheme has no {string.Join(", ", missing.Select(c => $"base0{c:X}"))}.");
        var named = SchemeName().Match(text);
        return (Themes.Clean(named.Success ? named.Groups[1].Value : name), FromBase16(colors));
    }

    /// <summary>A scheme is made for dark or for light. The other half of the day takes its lightest or darkest colour as background.</summary>
    private static DeckTheme FromBase16(IReadOnlyDictionary<int, SKColor> c)
    {
        ThemeColors On(int background, int text) => ThemeColors.Of(c[background], c[text], c[0xD], c[0xE], c[0xB], c[0x9]);
        var (own, other) = (On(0x0, 0x5), On(0x7, 0x2));
        return Contrast.Luminance(c[0x0]) > 0.45 ? new DeckTheme { Day = own, Night = other } : new DeckTheme { Day = other, Night = own };
    }

    /// <summary>A few well-known schemes, from the MIT-licensed npm package base16: name, then base00 to base0F.</summary>
    private static readonly string[] Schemes =
    [
        "Solarized 002b36 073642 586e75 657b83 839496 93a1a1 eee8d5 fdf6e3 dc322f cb4b16 b58900 859900 2aa198 268bd2 6c71c4 d33682",
        "Monokai 272822 383830 49483e 75715e a59f85 f8f8f2 f5f4f1 f9f8f5 f92672 fd971f f4bf75 a6e22e a1efe4 66d9ef ae81ff cc6633",
        "Ocean 2b303b 343d46 4f5b66 65737e a7adba c0c5ce dfe1e8 eff1f5 bf616a d08770 ebcb8b a3be8c 96b5b4 8fa1b3 b48ead ab7967",
        "Tomorrow 1d1f21 282a2e 373b41 969896 b4b7b4 c5c8c6 e0e0e0 ffffff cc6666 de935f f0c674 b5bd68 8abeb7 81a2be b294bb a3685a",
        "Eighties 2d2d2d 393939 515151 747369 a09f93 d3d0c8 e8e6df f2f0ec f2777a f99157 ffcc66 99cc99 66cccc 6699cc cc99cc d27b53",
        "Mocha 3b3228 534636 645240 7e705a b8afad d0c8c6 e9e1dd f5eeeb cb6077 d28b71 f4bc87 beb55b 7bbda4 8ab3b5 a89bb9 bb9584",
    ];

    public static readonly IReadOnlyList<(string Name, DeckTheme Theme)> ReadyMade = [.. Schemes.Select(s => s.Split(' '))
        .Select(p => (p[0], FromBase16(p[1..].Select((hex, i) => (i, KeyCanvas.Color("#" + hex))).ToDictionary(x => x.i, x => x.Item2))))];

    // ---- Winamp ----

    /// <summary>A classic skin is a zip of pictures for Winamp's window. Its playlist's colours and font are text, in pledit.txt.</summary>
    private static string PlaylistColors(byte[] skin)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(skin), ZipArchiveMode.Read);
            var entry = zip.Entries.FirstOrDefault(e => e.FullName.Split('/', '\\')[^1].Equals("pledit.txt", StringComparison.OrdinalIgnoreCase))
                ?? throw new ThemeFileException("This skin has no playlist colors (pledit.txt), so there is nothing to take over. Try \u201CFrom a picture\u201D with a screenshot of it.");
            using var stream = entry.Open();
            // Read up to a limit: a zip can claim any size.
            var buffer = new byte[MaxText];
            var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return Encoding.Latin1.GetString(buffer, 0, length);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
        {
            throw new ThemeFileException("This skin is damaged and can't be opened.");
        }
    }

    private static DeckTheme FromSkin(string text)
    {
        var colors = new Dictionary<string, SKColor>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in SkinColor().Matches(text))
            colors.TryAdd(m.Groups[1].Value, KeyCanvas.Color("#" + m.Groups[2].Value));
        // What Winamp takes for a missing line.
        SKColor Get(string key, string usual) => colors.TryGetValue(key, out var c) ? c : KeyCanvas.Color(usual);
        var font = SkinFont().Match(text);
        return new DeckTheme
        {
            Font = font.Success ? FontName(font.Groups[1].Value) : null,
            Day = ThemeColors.Of(Get("NormalBG", "#000000"), Get("Normal", "#00ff00"), Get("Current", "#ffffff"), Get("SelectedBG", "#0000c6"),
                KeyCanvas.Color("#34d399"), KeyCanvas.Color("#fb923c"), textContrast: 4.5),
        };
    }

    // ---- a picture ----

    /// <summary>Day and night colours from a picture's main colour and its two accents.</summary>
    public static DeckTheme FromPicture(SKImage picture)
    {
        var c = AlbumColors.From(picture);
        ThemeColors On(SKColor background, SKColor text, string active, string warning, float darker) => ThemeColors.Of(background, text,
            KeyCanvas.Mix(c.Accent, SKColors.Black, darker), KeyCanvas.Mix(c.Support, SKColors.Black, darker), KeyCanvas.Color(active), KeyCanvas.Color(warning));
        return new DeckTheme
        {
            Day = On(KeyCanvas.Mix(c.Base, SKColors.White, 0.86f), KeyCanvas.Mix(c.Base, SKColors.Black, 0.8f), "#0b8f5a", "#c2410c", 0.15f),
            Night = On(KeyCanvas.Mix(c.Base, SKColors.Black, 0.78f), KeyCanvas.Mix(c.Base, SKColors.White, 0.9f), "#34d399", "#fb923c", 0),
        };
    }

    public static (string Name, DeckTheme Theme) FromPicture(string path)
    {
        if (new FileInfo(path) is not { Exists: true, Length: <= 64 * 1024 * 1024 } || AnimatedImage.Load(path) is not { } image)
            throw new ThemeFileException("This picture can't be opened.");
        return (Themes.Clean(Path.GetFileNameWithoutExtension(path)), FromPicture(image.Frames[0]));
    }

    [GeneratedRegex(@"base0([0-9a-f])[""']?\s*:\s*[""']?#?([0-9a-f]{6})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Base16Color();

    [GeneratedRegex(@"^[\s{,]*[""']?(?:scheme|name)[""']?\s*:\s*[""']?([^""'\r\n,#]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex SchemeName();

    [GeneratedRegex(@"^\s*(NormalBG|Normal|Current|SelectedBG)\s*=\s*#?([0-9a-f]{6})", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex SkinColor();

    [GeneratedRegex(@"^\s*Font\s*=\s*([\w -]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex SkinFont();

    [GeneratedRegex("^#[0-9a-f]{6}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HexColor();
}
