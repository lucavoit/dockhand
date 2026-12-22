using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dockhand.Core.Configuration;

/// <summary>
/// A whole profile in one file (<c>.dockhand</c>, a zip): profile.json plus every image, GIF or
/// script it points to, so it can be backed up, moved to another PC or shared. Secrets are never
/// included: they live in Credential Manager, and the profile only names them.
/// </summary>
public static class ProfileArchive
{
    public const string Extension = ".dockhand";
    private const string ProfileEntry = "profile.json";
    private const string AssetPrefix = "assets/";

    /// <summary>Marks a path that points into the archive's assets folder.</summary>
    public const string AssetScheme = "dockhand-asset:";

    private const long MaxAssetBytes = 20 * 1024 * 1024;

    /// <summary>
    /// Only pictures travel. A launch key's .exe or a script stays where it is: copying programs
    /// into a synced folder, or running one unpacked from an archive, is never what you want.
    /// </summary>
    private static readonly string[] PictureExtensions = [".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp"];

    private static bool IsPicture(string path) =>
        PictureExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Writes <paramref name="profileJson"/> and the files it references to <paramref name="archivePath"/>.</summary>
    public static int Export(string profileJson, string archivePath)
    {
        var root = JsonNode.Parse(profileJson, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
            ?? throw new JsonException("Empty profile");
        var assets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // local path -> entry name
        Rewrite(root, value =>
        {
            if (!LooksLikeFile(value) || new FileInfo(value).Length > MaxAssetBytes)
                return null;
            if (!assets.TryGetValue(value, out var entry))
            {
                entry = AssetPrefix + Unique(assets.Values, Path.GetFileName(value));
                assets[value] = entry;
            }
            return AssetScheme + entry[AssetPrefix.Length..];
        });

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(archivePath))!);
        var temp = archivePath + ".tmp";
        File.Delete(temp); // left over from an interrupted export
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            var profileEntry = zip.CreateEntry(ProfileEntry, CompressionLevel.Optimal);
            using (var writer = new StreamWriter(profileEntry.Open(), new UTF8Encoding(false)))
                writer.Write(root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            foreach (var (path, entry) in assets)
                zip.CreateEntryFromFile(path, entry, CompressionLevel.Optimal);
        }
        File.Move(temp, archivePath, overwrite: true);
        return assets.Count;
    }

    /// <summary>
    /// Reads an archive: its files go to <paramref name="assetsDirectory"/> (a new subfolder per
    /// import) and the returned profile JSON points at them.
    /// </summary>
    public static string Import(string archivePath, string assetsDirectory)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        var profileEntry = zip.GetEntry(ProfileEntry) ?? throw new InvalidDataException($"{Path.GetFileName(archivePath)} has no {ProfileEntry}.");
        string json;
        using (var reader = new StreamReader(profileEntry.Open()))
            json = reader.ReadToEnd();
        var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
            ?? throw new InvalidDataException("Empty profile");
        _ = ProfileJson.Parse(json); // must be a valid profile before anything is written

        var target = Path.Combine(assetsDirectory, $"{Path.GetFileNameWithoutExtension(archivePath)}-{DateTime.Now:yyyyMMdd-HHmmss}");
        var targetFull = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
        foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith(AssetPrefix, StringComparison.Ordinal) && e.Name.Length > 0))
        {
            var destination = Path.GetFullPath(Path.Combine(target, entry.FullName[AssetPrefix.Length..]));
            if (!destination.StartsWith(targetFull, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unsafe path in archive: {entry.FullName}"); // zip-slip
            if (!IsPicture(destination) || entry.Length > MaxAssetBytes)
                throw new InvalidDataException($"Not a picture, or too large: {entry.FullName}");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: true);
        }
        Rewrite(root, value => value.StartsWith(AssetScheme, StringComparison.Ordinal)
            ? Path.Combine(target, value[AssetScheme.Length..].Replace('/', Path.DirectorySeparatorChar))
            : null);
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>A short hash of the profile and its files, to skip identical backups.</summary>
    public static string Fingerprint(string archivePath)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var entry in zip.Entries.OrderBy(e => e.FullName, StringComparer.Ordinal))
        {
            sha.AppendData(Encoding.UTF8.GetBytes(entry.FullName));
            using var stream = entry.Open();
            var buffer = new byte[81920];
            int read;
            while ((read = stream.Read(buffer)) > 0)
                sha.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(sha.GetHashAndReset())[..16];
    }

    private static bool LooksLikeFile(string value) =>
        value.Length is > 3 and < 400 && IsPicture(value) && Path.IsPathFullyQualified(value) && File.Exists(value);

    private static string Unique(IEnumerable<string> taken, string name)
    {
        var set = taken.Select(t => t[AssetPrefix.Length..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!set.Contains(name))
            return name;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 2; ; i++)
        {
            var candidate = $"{stem}-{i}{ext}";
            if (!set.Contains(candidate))
                return candidate;
        }
    }

    /// <summary>Replaces every string value for which <paramref name="map"/> returns non-null.</summary>
    private static void Rewrite(JsonNode node, Func<string, string?> map)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, child) in obj.ToList())
                {
                    if (child is JsonValue v && v.TryGetValue<string>(out var s) && map(s) is { } replaced)
                        obj[key] = replaced;
                    else if (child is not null)
                        Rewrite(child, map);
                }
                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue v && v.TryGetValue<string>(out var s) && map(s) is { } replaced)
                        array[i] = replaced;
                    else if (array[i] is { } child)
                        Rewrite(child, map);
                }
                break;
        }
    }
}
