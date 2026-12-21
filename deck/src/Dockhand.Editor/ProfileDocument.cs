using System.Text.Json;
using System.Text.Json.Serialization;
using Dockhand.Core.Configuration;
using Dockhand.Device;

namespace Dockhand.Editor;

/// <summary>
/// profile.json as the editor sees it: read, change slots and pages, write back atomically.
/// The running deck picks up every save by itself (it watches the file).
/// </summary>
public sealed class ProfileDocument
{
    private static readonly JsonSerializerOptions WriteOptions = new(ProfileJson.Options)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private DateTime _lastWrite;

    public ProfileDocument(string path)
    {
        Path = path;
        Profile = Read();
    }

    public string Path { get; }
    public Profile Profile { get; private set; }
    public bool Dirty { get; private set; }

    /// <summary>Where a hand-written profile (with comments) is kept before the editor first rewrites it.</summary>
    public string BackupPath => Path + ".bak";

    public IReadOnlyList<string> Pages => [.. Profile.Pages.Keys];

    private Profile Read()
    {
        if (!File.Exists(Path))
        {
            _lastWrite = DateTime.MinValue;
            return new Profile { Pages = new(StringComparer.OrdinalIgnoreCase) { ["main"] = new Page() } };
        }
        _lastWrite = File.GetLastWriteTimeUtc(Path);
        var profile = ProfileJson.Parse(File.ReadAllText(Path));
        profile.Pages = new Dictionary<string, Page>(profile.Pages, StringComparer.OrdinalIgnoreCase);
        if (profile.Pages.Count == 0)
            profile.Pages["main"] = new Page();
        return profile;
    }

    /// <summary>True if someone else saved the file since we read or wrote it.</summary>
    public bool ChangedOnDisk => File.Exists(Path) && File.GetLastWriteTimeUtc(Path) != _lastWrite;

    public void Reload()
    {
        Profile = Read();
        Dirty = false;
    }

    public Slot? Get(string page, Control control) => Profile.Pages.GetValueOrDefault(page)?.Get(control);

    public void Set(string page, Control control, Slot? slot)
    {
        var p = Profile.Pages.GetValueOrDefault(page) ?? throw new KeyNotFoundException($"No page '{page}'");
        var list = control.Type switch
        {
            ControlType.Key => p.Keys,
            ControlType.Button => p.Buttons,
            _ => p.Knobs,
        };
        while (list.Count <= control.Index)
            list.Add(null);
        list[control.Index] = slot;
        while (list.Count > 0 && list[^1] is null)
            list.RemoveAt(list.Count - 1);
        Dirty = true;
    }

    public void SetDeckStyle(Dockhand.Core.Rendering.KeyStyle? style)
    {
        Profile.Style = style;
        Dirty = true;
    }

    public void Edit(Action<Profile> change)
    {
        change(Profile);
        Dirty = true;
    }

    public void SetScreen(ScreenSettings? screen)
    {
        Profile.Screen = screen;
        Profile.SleepAfterMinutes = 0; // moved into "screen"
        Dirty = true;
    }

    public string AddPage(string? name = null)
    {
        name = string.IsNullOrWhiteSpace(name) ? UniqueName("page") : name.Trim();
        if (Profile.Pages.ContainsKey(name))
            throw new InvalidOperationException($"A page named '{name}' already exists.");
        Profile.Pages[name] = new Page();
        Dirty = true;
        return name;
    }

    /// <summary>Renames a page and updates "go to page" keys that point at it.</summary>
    public void RenamePage(string from, string to)
    {
        to = to.Trim();
        if (string.Equals(from, to, StringComparison.Ordinal))
            return;
        if (to.Length == 0 || (Profile.Pages.ContainsKey(to) && !string.Equals(from, to, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Cannot rename to '{to}'.");
        // Keep page order: rebuild the dictionary.
        var pages = new Dictionary<string, Page>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, page) in Profile.Pages)
            pages[string.Equals(name, from, StringComparison.OrdinalIgnoreCase) ? to : name] = page;
        Profile.Pages = pages;
        if (string.Equals(Profile.StartPage, from, StringComparison.OrdinalIgnoreCase))
            Profile.StartPage = to;
        foreach (var slot in pages.Values.SelectMany(p => p.Keys.Concat(p.Buttons).Concat(p.Knobs)).OfType<Slot>())
        {
            if (slot.Action == "deck.page" && slot.Settings is { ValueKind: JsonValueKind.Object } s
                && s.TryGetProperty("page", out var target) && string.Equals(target.GetString(), from, StringComparison.OrdinalIgnoreCase))
            {
                var obj = System.Text.Json.Nodes.JsonNode.Parse(s.GetRawText())!.AsObject();
                obj["page"] = to;
                slot.Settings = JsonSerializer.SerializeToElement(obj);
            }
        }
        Dirty = true;
    }

    public void DeletePage(string name)
    {
        if (Profile.Pages.Count <= 1)
            throw new InvalidOperationException("The last page cannot be deleted.");
        Profile.Pages.Remove(name);
        if (string.Equals(Profile.StartPage, name, StringComparison.OrdinalIgnoreCase))
            Profile.StartPage = null;
        Dirty = true;
    }

    public void SetBrightness(int value)
    {
        Profile.Brightness = Math.Clamp(value, 0, 100);
        Dirty = true;
    }

    private string UniqueName(string stem)
    {
        for (var i = 2; ; i++)
        {
            var name = $"{stem}{i}";
            if (!Profile.Pages.ContainsKey(name))
                return name;
        }
    }

    public string Serialize() => JsonSerializer.Serialize(Profile, WriteOptions);

    /// <summary>Writes the file. A hand-written file with comments is copied to <see cref="BackupPath"/> once, first.</summary>
    public void Save()
    {
        var dir = System.IO.Path.GetDirectoryName(Path)!;
        Directory.CreateDirectory(dir);
        if (File.Exists(Path) && !File.Exists(BackupPath) && HasComments(File.ReadAllText(Path)))
            File.Copy(Path, BackupPath);
        var temp = Path + ".tmp";
        File.WriteAllText(temp, Serialize() + Environment.NewLine);
        File.Move(temp, Path, overwrite: true);
        _lastWrite = File.GetLastWriteTimeUtc(Path);
        Dirty = false;
    }

    internal static bool HasComments(string json)
    {
        var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(json),
            new JsonReaderOptions { CommentHandling = JsonCommentHandling.Allow, AllowTrailingCommas = true });
        try
        {
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.Comment)
                    return true;
            }
        }
        catch (JsonException)
        {
        }
        return false;
    }
}
