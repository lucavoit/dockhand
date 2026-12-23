using System.Text.Json;
using Dockhand.Device;

namespace Dockhand.Core.Runtime;

/// <summary>
/// How often each key is pressed, to find keys that are never used. Kept on this PC only, in
/// <c>stats.json</c> next to the frame cache; written at most once a minute.
/// </summary>
public sealed class PressStats
{
    public sealed class Entry
    {
        public string Action { get; set; } = "";
        public int Count { get; set; }
        public DateTimeOffset? Last { get; set; }
    }

    public sealed class Data
    {
        /// <summary>When counting started, so "never pressed" can say since when.</summary>
        public DateTimeOffset Since { get; set; } = DateTimeOffset.Now;

        /// <summary>By <see cref="Id"/>.</summary>
        public Dictionary<string, Entry> Keys { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string? _path;
    private bool _dirty;

    public PressStats(string? path)
    {
        _path = path;
        Current = Load(path) ?? new Data();
    }

    public Data Current { get; }

    /// <summary>"main/key 3", "apps/knob 0": a page and a control.</summary>
    public static string Id(string page, Control control) =>
        $"{page.ToLowerInvariant()}/{control.Type.ToString().ToLowerInvariant()} {control.Index}";

    public void Count(string page, Control control, string action)
    {
        lock (_gate)
        {
            var id = Id(page, control);
            if (!Current.Keys.TryGetValue(id, out var entry) || !string.Equals(entry.Action, action, StringComparison.OrdinalIgnoreCase))
                Current.Keys[id] = entry = new Entry { Action = action }; // a different action now sits here: start over
            entry.Count++;
            entry.Last = DateTimeOffset.Now;
            _dirty = true;
        }
    }

    public Entry? Get(string page, Control control, string action)
    {
        lock (_gate)
            return Current.Keys.TryGetValue(Id(page, control), out var e) && string.Equals(e.Action, action, StringComparison.OrdinalIgnoreCase) ? e : null;
    }

    public void Save()
    {
        string json;
        lock (_gate)
        {
            if (!_dirty || _path is null)
                return;
            json = JsonSerializer.Serialize(Current, Json);
            _dirty = false;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _path, overwrite: true);
        }
        catch (IOException)
        {
            _dirty = true;
        }
    }

    public static Data? Load(string? path)
    {
        try
        {
            return path is not null && File.Exists(path) ? JsonSerializer.Deserialize<Data>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Keys that are set up in the profile but were never pressed since counting started.</summary>
    public static IEnumerable<(string Page, Control Control, string Action, string? Title)> Unused(Configuration.Profile profile, Data data)
    {
        foreach (var (page, definition) in profile.Pages.Where(p => p.Value.Pad is null))
        {
            foreach (var (type, list) in new[] { (ControlType.Key, definition.Keys), (ControlType.Button, definition.Buttons), (ControlType.Knob, definition.Knobs) })
            {
                for (var i = 0; i < list.Count; i++)
                {
                    if (list[i] is not { } slot)
                        continue;
                    var control = new Control(type, i);
                    if (!data.Keys.TryGetValue(Id(page, control), out var e) || e.Count == 0 || !string.Equals(e.Action, slot.Action, StringComparison.OrdinalIgnoreCase))
                        yield return (page, control, slot.Action, slot.Title ?? Label(slot) ?? slot.Menu);
                }
            }
        }
    }

    private static string? Label(Configuration.Slot slot) =>
        slot.Settings is { ValueKind: JsonValueKind.Object } s && s.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
}
