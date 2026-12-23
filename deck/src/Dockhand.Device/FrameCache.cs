using System.Security.Cryptography;

namespace Dockhand.Device;

/// <summary>
/// Device-ready key images on disk, per model and page. On connect these are pushed before any
/// action or service has loaded, so the keys light up at once with what they showed last time.
/// Layout: &lt;root&gt;/&lt;model id&gt;/&lt;page&gt;/key1.jpg … key6.jpg, plus last-page.txt.
/// </summary>
public sealed class FrameCache(string root)
{
    public string Root { get; } = root;

    public static string Hash(ReadOnlySpan<byte> jpeg) => Convert.ToHexString(SHA256.HashData(jpeg));

    public IReadOnlyDictionary<int, byte[]> Load(DeviceModel model, string page)
    {
        var result = new Dictionary<int, byte[]>();
        var dir = PageDir(model, page);
        if (!Directory.Exists(dir))
            return result;
        for (var key = 0; key < model.DisplayKeys; key++)
        {
            var file = Path.Combine(dir, FileName(key));
            try
            {
                if (File.Exists(file))
                    result[key] = File.ReadAllBytes(file);
            }
            catch (IOException)
            {
                // a half-written or locked file only costs us the instant frame for that key
            }
        }
        return result;
    }

    public void Save(DeviceModel model, string page, int key, byte[] jpeg)
    {
        var dir = PageDir(model, page);
        Directory.CreateDirectory(dir);
        WriteAtomic(Path.Combine(dir, FileName(key)), jpeg);
    }

    public void Delete(DeviceModel model, string page, int key)
    {
        var file = Path.Combine(PageDir(model, page), FileName(key));
        if (File.Exists(file))
            File.Delete(file);
    }

    /// <summary>The page that was showing when the app last ran, so the first frames match it.</summary>
    public string? LoadLastPage(DeviceModel model)
    {
        var file = Path.Combine(Root, model.Id, "last-page.txt");
        return File.Exists(file) ? File.ReadAllText(file).Trim() : null;
    }

    public void SaveLastPage(DeviceModel model, string page)
    {
        Directory.CreateDirectory(Path.Combine(Root, model.Id));
        WriteAtomic(Path.Combine(Root, model.Id, "last-page.txt"), System.Text.Encoding.UTF8.GetBytes(page));
    }

    private string PageDir(DeviceModel model, string page) => Path.Combine(Root, model.Id, Sanitize(page));

    private static string FileName(int key) => $"key{key + 1}.jpg";

    private static string Sanitize(string page)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(page.Select(c => invalid.Contains(c) || c is '/' or '\\' ? '_' : c).ToArray());
    }

    private static void WriteAtomic(string path, byte[] bytes)
    {
        // a unique name per write: two renders of one key can overlap, and a shared .tmp is denied on Windows
        var tmp = $"{path}.{Environment.CurrentManagedThreadId}.{Guid.NewGuid():N}.tmp";
        File.WriteAllBytes(tmp, bytes);
        try
        {
            File.Move(tmp, path, overwrite: true);
        }
        catch (UnauthorizedAccessException)
        {
            // another render replaced the file at the same moment; the newer frame wins
            File.Delete(tmp);
        }
    }
}
