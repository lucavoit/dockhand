using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Dockhand.Core.Connect;

/// <summary>Checks what apps send (nothing from outside is trusted) and fits saved option values to a schema.</summary>
public static partial class ConnectValidator
{
    public const int MaxActions = 100;
    public const int MaxOptions = 40;
    public const int MaxChoices = 200;
    public const int MaxLists = 20;

    public static readonly string[] OptionTypes = ["text", "multiline", "integer", "number", "toggle", "choice", "color", "icon", "list"];
    public static readonly string[] Placements = ["press", "knob", "screen"];

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,30}$")]
    private static partial Regex AppIdPattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,63}$")]
    private static partial Regex ActionIdPattern();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,39}$")]
    private static partial Regex KeyPattern();

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex ColorPattern();

    public static bool IsAppId(string? id) => id is not null && AppIdPattern().IsMatch(id);

    public static bool IsColor(string? value) => value is not null && ColorPattern().IsMatch(value);

    private static ConnectException Bad(string message) => new(400, "invalid", message);

    private static string Text(string? value, string what, int max, bool required = false)
    {
        value = value?.Trim() ?? "";
        if (required && value.Length == 0)
            throw Bad($"{what} is required.");
        if (value.Length > max)
            throw Bad($"{what} is longer than {max} characters.");
        return value;
    }

    /// <summary>Checks and cleans a list of actions in place. Throws <see cref="ConnectException"/>.</summary>
    public static void CheckActions(List<ConnectActionDef> actions)
    {
        if (actions.Count > MaxActions)
            throw Bad($"At most {MaxActions} actions.");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in actions)
        {
            if (!ActionIdPattern().IsMatch(a.Id ?? ""))
                throw Bad($"Action id '{a.Id}' must be lowercase letters, digits, '.', '-' or '_' (max 64).");
            if (!ids.Add(a.Id!))
                throw Bad($"Action id '{a.Id}' appears twice.");
            a.Name = Text(a.Name, $"Action '{a.Id}' name", 60, required: true);
            a.Description = Text(a.Description, $"Action '{a.Id}' description", 300) is { Length: > 0 } d ? d : null;
            a.Group = Text(a.Group, $"Action '{a.Id}' group", 40) is { Length: > 0 } g ? g : null;
            a.Icon = Text(a.Icon, $"Action '{a.Id}' icon", 120) is { Length: > 0 } i ? i : null;
            a.Display = Text(a.Display, $"Action '{a.Id}' display", 64) is { Length: > 0 } disp ? disp : null;
            if (a.Display is not null && (!ActionIdPattern().IsMatch(a.Display) || a.Display.Equals(a.Id, StringComparison.OrdinalIgnoreCase)))
                throw Bad($"Action '{a.Id}': display must be the id of another action of your app.");
            a.Placement = (a.Placement ?? "press").ToLowerInvariant();
            if (!Placements.Contains(a.Placement))
                throw Bad($"Action '{a.Id}': placement must be press, knob or screen.");
            a.Options ??= [];
            if (a.Options.Count > MaxOptions)
                throw Bad($"Action '{a.Id}': at most {MaxOptions} options.");
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in a.Options)
                CheckOption(a.Id!, o, keys);
        }
    }

    private static void CheckOption(string actionId, ConnectOption o, HashSet<string> keys)
    {
        var where = $"Action '{actionId}', option '{o.Key}'";
        if (!KeyPattern().IsMatch(o.Key ?? ""))
            throw Bad($"{where}: key must start with a letter and use letters, digits or '_' (max 40).");
        if (!keys.Add(o.Key!))
            throw Bad($"{where}: key appears twice.");
        o.Label = Text(o.Label, $"{where} label", 60);
        if (o.Label.Length == 0)
            o.Label = o.Key!;
        o.Help = Text(o.Help, $"{where} help", 300) is { Length: > 0 } h ? h : null;
        o.Type = (o.Type ?? "").ToLowerInvariant()!;
        if (!OptionTypes.Contains(o.Type))
            throw Bad($"{where}: type must be one of {string.Join(", ", OptionTypes)}.");
        if (o.Min > o.Max)
            throw Bad($"{where}: min is larger than max.");
        if (o.Choices is { Count: > MaxChoices })
            throw Bad($"{where}: at most {MaxChoices} choices.");
        if (o.Type == "choice")
        {
            if ((o.Choices is null || o.Choices.Count == 0) && string.IsNullOrEmpty(o.ChoicesFrom))
                throw Bad($"{where}: a choice needs 'choices' or 'choicesFrom'.");
            foreach (var c in o.Choices ?? [])
            {
                c.Value = Text(c.Value, $"{where} choice value", 120, required: true);
                c.Label = Text(c.Label, $"{where} choice label", 60) is { Length: > 0 } l ? l : null;
                c.Icon = Text(c.Icon, $"{where} choice icon", 120) is { Length: > 0 } i ? i : null;
            }
        }
        if (o.ChoicesFrom is not null && !KeyPattern().IsMatch(o.ChoicesFrom))
            throw Bad($"{where}: list name must start with a letter and use letters, digits or '_'.");
        if (o.Default is { } d && d.ValueKind != JsonValueKind.Null && Fit(o, d) is null)
            throw Bad($"{where}: default does not match the type '{o.Type}'.");
    }

    public static List<ConnectChoice> CheckList(List<ConnectChoice> items)
    {
        if (items.Count > MaxChoices)
            throw Bad($"At most {MaxChoices} items.");
        foreach (var c in items)
        {
            c.Value = Text(c.Value, "Item value", 120, required: true);
            c.Label = Text(c.Label, "Item label", 60) is { Length: > 0 } l ? l : null;
            c.Icon = Text(c.Icon, "Item icon", 120) is { Length: > 0 } i ? i : null;
        }
        return items;
    }

    public static string ListName(string name) =>
        KeyPattern().IsMatch(name) ? name : throw Bad("List name must start with a letter and use letters, digits or '_' (max 40).");

    /// <summary>The value fitted to the option's type and limits, or null when it cannot be (wrong type, not a listed choice).</summary>
    public static JsonNode? Fit(ConnectOption o, JsonElement value, IReadOnlyList<ConnectChoice>? list = null)
    {
        switch (o.Type)
        {
            case "text":
            case "multiline":
            case "icon":
                if (value.ValueKind != JsonValueKind.String)
                    return null;
                var s = value.GetString() ?? "";
                var max = o.MaxLength ?? (o.Type == "multiline" ? 4000 : 500);
                return JsonValue.Create(s.Length > max ? s[..max] : s);
            case "integer":
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var i) || double.IsNaN(i) || Math.Abs(i) > 1e15)
                    return null;
                return JsonValue.Create((long)Math.Round(Clamp(o, i)));
            case "number":
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var n) || double.IsNaN(n) || double.IsInfinity(n))
                    return null;
                return JsonValue.Create(Clamp(o, n));
            case "toggle":
                return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? JsonValue.Create(value.GetBoolean()) : null;
            case "color":
                return value.ValueKind == JsonValueKind.String && IsColor(value.GetString()) ? JsonValue.Create(value.GetString()) : null;
            case "choice":
                if (value.ValueKind != JsonValueKind.String)
                    return null;
                var pick = value.GetString();
                var all = o.Choices is { Count: > 0 } ? o.Choices : list;
                return all is null || all.Any(c => c.Value == pick) ? JsonValue.Create(pick) : null;
            case "list":
                if (value.ValueKind != JsonValueKind.Array)
                    return null;
                var items = value.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString() ?? "")
                    .Take(o.MaxItems ?? 100).Select(x => x.Length > 500 ? x[..500] : x);
                return new JsonArray([.. items.Select(x => (JsonNode)JsonValue.Create(x)!)]);
        }
        return null;
    }

    private static double Clamp(ConnectOption o, double v) => Math.Clamp(v, o.Min ?? double.MinValue, o.Max ?? double.MaxValue);

    /// <summary>
    /// The values saved in a profile slot, fitted to the schema: unknown keys and wrong types dropped,
    /// numbers clamped, defaults filled in. What the app receives is always this.
    /// </summary>
    public static JsonObject Normalize(ConnectActionDef def, JsonElement? saved, Func<string, IReadOnlyList<ConnectChoice>?>? lists = null)
    {
        var result = new JsonObject();
        foreach (var o in def.Options)
        {
            var from = o.ChoicesFrom is { } name ? lists?.Invoke(name) : null;
            JsonNode? node = null;
            if (saved is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(o.Key, out var v) && v.ValueKind != JsonValueKind.Null)
                node = Fit(o, v, from);
            if (node is null && o.Default is { } d && d.ValueKind != JsonValueKind.Null)
                node = Fit(o, d, null);
            if (node is not null)
                result[o.Key] = node;
        }
        return result;
    }

    /// <summary>Keys of required options that have no value.</summary>
    public static IReadOnlyList<string> Missing(ConnectActionDef def, JsonObject values) =>
        def.Options.Where(o => o.Required && !values.ContainsKey(o.Key)).Select(o => o.Label).ToList();

    /// <summary>Merges a pushed state into the old one: fields not sent stay, fields sent as null are cleared.</summary>
    public static ConnectState MergeState(ConnectState? old, JsonElement patch)
    {
        if (patch.ValueKind != JsonValueKind.Object)
            throw Bad("State must be a JSON object.");
        var s = new ConnectState
        {
            Title = old?.Title, Value = old?.Value, Progress = old?.Progress, Icon = old?.Icon,
            Color = old?.Color, Badge = old?.Badge, Busy = old?.Busy,
        };
        foreach (var p in patch.EnumerateObject())
        {
            var isNull = p.Value.ValueKind == JsonValueKind.Null;
            switch (p.Name.ToLowerInvariant())
            {
                case "title": s.Title = isNull ? null : Str(p, 64); break;
                case "value": s.Value = isNull ? null : Str(p, 64); break;
                case "badge": s.Badge = isNull ? null : Str(p, 8); break;
                case "icon": s.Icon = isNull ? null : Str(p, 120); break;
                case "color":
                    s.Color = isNull ? null : Str(p, 7);
                    if (s.Color is not null && !IsColor(s.Color))
                        throw Bad("color must look like #rrggbb.");
                    break;
                case "progress":
                    if (isNull) { s.Progress = null; break; }
                    if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetDouble(out var pr) || double.IsNaN(pr))
                        throw Bad("progress must be a number from 0 to 1.");
                    s.Progress = Math.Clamp(pr, 0, 1);
                    break;
                case "busy":
                    if (isNull) { s.Busy = null; break; }
                    if (p.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        throw Bad("busy must be true or false.");
                    s.Busy = p.Value.GetBoolean();
                    break;
            }
        }
        return s;
    }

    private static string Str(JsonProperty p, int max)
    {
        if (p.Value.ValueKind != JsonValueKind.String)
            throw Bad($"{p.Name} must be text.");
        var v = p.Value.GetString() ?? "";
        return v.Length > max ? v[..max] : v;
    }

    public static void CheckRegistration(RegisterRequest r)
    {
        if (!IsAppId(r.App))
            throw Bad("app must be lowercase letters, digits or '-' (max 31), starting with a letter or digit.");
        r.Name = Text(r.Name, "name", 40);
        if (r.Name.Length == 0)
            r.Name = r.App;
        r.Icon = Text(r.Icon, "icon", 120) is { Length: > 0 } i ? i : null;
        r.Launch = Text(r.Launch, "launch", 500) is { Length: > 0 } l ? l : null;
        r.Callback = Text(r.Callback, "callback", 300) is { Length: > 0 } c ? c : null;
        if (r.Callback is not null
            && !(Uri.TryCreate(r.Callback, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp
                 && (uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) && uri.UserInfo.Length == 0))
            throw Bad("callback must be an http URL on this PC (localhost or 127.0.0.1).");
    }
}
