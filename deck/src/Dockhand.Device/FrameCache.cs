using System.Security.Cryptography;

namespace Dockhand.Device;

/// <summary>
/// Device-ready key images on disk, per model and page. On connect these are pushed before any
/// action or service has loaded, so the keys light up at once with what they showed last time.
/// Layout: &lt;root&gt;/&lt;model id&gt;/&lt;page&gt;/key1.jpg … key6.jpg, plus last-page.txt.
/// </summary>
public sealed class FrameCache(string root)
{
    /// <summary>One file operation at a time: Windows refuses to replace a file that is being read.</summary>
    private readonly object _gate = new();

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
                lock (_gate)
                {
                    if (File.Exists(file))
                        result[key] = File.ReadAllBytes(file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // a half-written or locked file only costs us the instant frame for that key
            }
        }
        return result;
    }

    public void Save(DeviceModel model, string page, int key, byte[] jpeg)
    {
        var dir = PageDir(model, page);
        WriteAtomic(Path.Combine(dir, FileName(key)), jpeg);
    }

    public void Delete(DeviceModel model, string page, int key)
    {
        var file = Path.Combine(PageDir(model, page), FileName(key));
        try
        {
            lock (_gate)
            {
                if (File.Exists(file))
                    File.Delete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // held by another program: the next start shows this key's old picture for a moment
        }
    }

    /// <summary>The page that was showing when the app last ran, so the first frames match it.</summary>
    public string? LoadLastPage(DeviceModel model)
    {
        var file = Path.Combine(Root, model.Id, "last-page.txt");
        lock (_gate)
            return File.Exists(file) ? File.ReadAllText(file).Trim() : null;
    }

    public void SaveLastPage(DeviceModel model, string page)
    {
        WriteAtomic(Path.Combine(Root, model.Id, "last-page.txt"), System.Text.Encoding.UTF8.GetBytes(page));
    }

    private string PageDir(DeviceModel model, string page) => Path.Combine(Root, model.Id, Sanitize(page));

    private static string FileName(int key) => $"key{key + 1}.jpg";

    private static string Sanitize(string page)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(page.Select(c => invalid.Contains(c) || c is '/' or '\\' ? '_' : c).ToArray());
    }

    /// <summary>
    /// Replaces a file in one step. Another program (a virus scanner, a backup) can hold it for a moment,
    /// so it tries a few times and then leaves the old file: this is only a cache and must never stop the deck.
    /// </summary>
    private void WriteAtomic(string path, byte[] bytes)
    {
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                lock (_gate)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    var tmp = path + ".tmp";
                    File.WriteAllBytes(tmp, bytes);
                    File.Move(tmp, path, overwrite: true);
                }
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(5 * attempt);
            }
        }
    }
}
