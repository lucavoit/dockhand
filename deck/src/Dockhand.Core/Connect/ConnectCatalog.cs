using System.Text.Json;
using Dockhand.Core.Actions;
using Microsoft.Extensions.Logging;

namespace Dockhand.Core.Connect;

/// <summary>Where the actions of connected apps come from; the registry asks it every time.</summary>
public interface IExternalActionSource
{
    IReadOnlyList<DeckActionRegistration> Actions { get; }

    /// <summary>The apps with what they offer, for the editor's menus.</summary>
    IReadOnlyList<ConnectAppFile> Apps { get; }

    /// <summary>The list changed: an app declared, changed or lost actions.</summary>
    event Action? Changed;
}

/// <summary>Turns an app's declared actions into registrations the editor and runtime understand.</summary>
public static class ConnectCatalog
{
    public const string Prefix = "app.";

    public static string ActionId(string app, string action) => $"{Prefix}{app}.{action}";

    /// <summary>Splits "app.mytool.start" into ("mytool", "start"), or null.</summary>
    public static (string App, string Action)? Split(string id)
    {
        if (!id.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            return null;
        var rest = id[Prefix.Length..];
        var dot = rest.IndexOf('.');
        return dot <= 0 || dot == rest.Length - 1 ? null : (rest[..dot], rest[(dot + 1)..]);
    }

    /// <summary>
    /// The picture of a key whose app was removed, or whose app no longer offers the action. The key
    /// keeps its settings and works again once the app is back.
    /// </summary>
    public static void DrawRemoved(Rendering.KeyCanvas canvas, string? title)
    {
        canvas.Surface();
        canvas.IconAndLabel((x, y, size) => canvas.Icon("unplug", x, y, size, Theme.Dim), string.IsNullOrWhiteSpace(title) ? "Removed" : $"{title}: removed", Theme.Dim);
    }

    public static IEnumerable<DeckActionRegistration> Registrations(ConnectAppFile app) =>
        app.Actions.Select(a => new DeckActionRegistration(
            ActionId(app.Id, a.Id),
            typeof(ExternalAction),
            a.Name,
            a.Group ?? app.Name,
            a.Description,
            a.Placement switch { "knob" => ActionPlacement.Knob, "screen" => ActionPlacement.Screen, _ => ActionPlacement.Press },
            Fields: Fields(a, app),
            External: a,
            AppId: app.Id));

    public static IReadOnlyList<SettingField> Fields(ConnectActionDef action, ConnectAppFile app) =>
        action.Options.Select(o => new SettingField(
            o.Key,
            o.Label,
            o.Type switch
            {
                "multiline" => SettingKind.Multiline,
                "integer" => SettingKind.Integer,
                "number" => SettingKind.Number,
                "toggle" => SettingKind.Toggle,
                "choice" => SettingKind.Choice,
                "color" => SettingKind.Color,
                "icon" => SettingKind.Icon,
                "list" => SettingKind.List,
                _ => SettingKind.Text,
            },
            o.Help,
            o.Type != "choice" ? [] : o.Choices is { Count: > 0 } ? o.Choices.Select(c => c.Value).ToList()
                : o.ChoicesFrom is { } from && app.Lists.TryGetValue(from, out var items) ? items.Select(c => c.Value).ToList() : [],
            o.Default is { ValueKind: not JsonValueKind.Null } d ? d.Clone() : null)).ToList();
}

/// <summary>
/// Reads the apps' saved action lists from a folder, for the editor (a separate process that cannot
/// ask the running deck). Re-reads when a file changed, at most once a second.
/// </summary>
public sealed class FileExternalActions(string directory, ILogger? log = null) : IExternalActionSource
{
    private readonly object _gate = new();
    private IReadOnlyList<DeckActionRegistration> _cached = [];
    private IReadOnlyList<ConnectAppFile> _apps = [];
    private long _stamp = -1;
    private long _checkedAt;

    public event Action? Changed
    {
        add { }
        remove { }
    }

    public IReadOnlyList<ConnectAppFile> Apps
    {
        get
        {
            _ = Actions; // refreshes
            lock (_gate)
                return _apps;
        }
    }

    public IReadOnlyList<DeckActionRegistration> Actions
    {
        get
        {
            lock (_gate)
            {
                var now = Environment.TickCount64;
                if (_stamp >= 0 && now - _checkedAt < 1000)
                    return _cached;
                _checkedAt = now;
                try
                {
                    var files = Directory.Exists(directory) ? Directory.GetFiles(directory, "*.json").Where(f => !Path.GetFileName(f).StartsWith('_')).Order().ToArray() : [];
                    var stamp = files.Sum(f => File.GetLastWriteTimeUtc(f).Ticks / 1000 + new FileInfo(f).Length) + files.Length;
                    if (stamp == _stamp)
                        return _cached;
                    var all = new List<DeckActionRegistration>();
                    var apps = new List<ConnectAppFile>();
                    foreach (var file in files)
                    {
                        try
                        {
                            if (JsonSerializer.Deserialize<ConnectAppFile>(File.ReadAllText(file), ConnectJson.Options) is { } app && ConnectValidator.IsAppId(app.Id))
                            {
                                all.AddRange(ConnectCatalog.Registrations(app));
                                apps.Add(app);
                            }
                        }
                        catch (Exception ex) when (ex is JsonException or IOException)
                        {
                            log?.LogWarning("Could not read {File}: {Message}", file, ex.Message);
                        }
                    }
                    _cached = all;
                    _apps = apps;
                    _stamp = stamp;
                }
                catch (IOException)
                {
                    // keep what we had
                }
                return _cached;
            }
        }
    }
}
