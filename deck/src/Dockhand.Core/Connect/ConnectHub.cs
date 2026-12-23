using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Microsoft.Extensions.Logging;

namespace Dockhand.Core.Connect;

/// <summary>Asks the person whether an app may connect. The host shows a dialog; tests answer directly.</summary>
public interface IConnectApproval
{
    Task<bool> AskAsync(ConnectApprovalRequest request, CancellationToken ct);
}

public sealed record ConnectApprovalRequest(string App, string Name, string? Launch, string? Callback, bool Replacing);

/// <summary>Used when nothing can ask (no UI): every new app is refused.</summary>
public sealed class DenyConnectApproval : IConnectApproval
{
    public Task<bool> AskAsync(ConnectApprovalRequest request, CancellationToken ct) => Task.FromResult(false);
}

/// <summary>An app that has been allowed. The token itself is never stored, only its hash.</summary>
public sealed class ConnectGrant
{
    public string App { get; set; } = "";
    public string TokenHash { get; set; } = "";

    /// <summary>What the person agreed to: launch command and callback. A change asks again.</summary>
    public string Approved { get; set; } = "";
}

/// <summary>
/// The state of Dockhand Connect: which apps are allowed, what they offer, what they pushed to
/// their keys, who is listening. The HTTP server (<see cref="ConnectServer"/>) is a thin layer on top.
/// </summary>
public sealed class ConnectHub : IExternalActionSource, IDisposable
{
    private static readonly TimeSpan DenyCooldown = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ApprovalTimeout = TimeSpan.FromSeconds(60);
    private const int MaxSubscribers = 8;

    private readonly DeckPaths _paths;
    private readonly IConnectApproval _approval;
    private readonly ILogger<ConnectHub> _log;
    private readonly object _gate = new();
    private readonly Dictionary<string, ConnectGrant> _grants = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AppEntry> _apps = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _asking = new(1, 1);
    private readonly Dictionary<string, DateTime> _deniedUntil = new(StringComparer.OrdinalIgnoreCase);
    private readonly HttpClient _http;
    private IReadOnlyList<DeckActionRegistration> _registrations = [];

    public ConnectHub(DeckPaths paths, IConnectApproval approval, ILogger<ConnectHub> log, HttpMessageHandler? handler = null)
    {
        _paths = paths;
        _approval = approval;
        _log = log;
        // Callbacks go to localhost only (checked on registration); never follow a redirect elsewhere.
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
        Load();
    }

    /// <summary>An app's actions or lists changed (app id).</summary>
    public event Action<string>? ActionsChanged;

    /// <summary>Some app's actions changed: the registry is different now.</summary>
    public event Action? Changed;

    /// <summary>A key's pushed content changed (app id, instance id or null for every key of the app).</summary>
    public event Action<string, string?>? StateChanged;

    public IReadOnlyList<DeckActionRegistration> Actions
    {
        get
        {
            lock (_gate)
                return _registrations;
        }
    }

    private void RaiseActionsChanged(string app)
    {
        ActionsChanged?.Invoke(app);
        Changed?.Invoke();
    }

    // ---- registration ----

    private static string Fingerprint(string? launch, string? callback) => $"{launch}\n{callback}";

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>
    /// Introduces an app. A known app that sends its token only updates its details (and is asked
    /// about again if its launch command or callback changed). Anything else asks the person.
    /// Returns the new token, or null when the app keeps the token it has.
    /// </summary>
    public async Task<string?> RegisterAsync(RegisterRequest request, string? presentedToken, CancellationToken ct)
    {
        ConnectValidator.CheckRegistration(request);
        var fingerprint = Fingerprint(request.Launch, request.Callback);
        bool known, sameDeal;
        lock (_gate)
        {
            _grants.TryGetValue(request.App, out var grant);
            known = grant is not null && presentedToken is not null && TokenMatches(grant, presentedToken);
            sameDeal = known && grant!.Approved == fingerprint;
            if (!known && _deniedUntil.TryGetValue(request.App, out var until) && until > DateTime.UtcNow)
                throw new ConnectException(403, "denied", "This app was refused a moment ago. Try again later.");
        }
        if (sameDeal)
        {
            lock (_gate)
                UpdateMeta(request);
            Persist(request.App);
            return null;
        }

        bool replacing;
        lock (_gate)
            replacing = _grants.ContainsKey(request.App);
        if (!await _asking.WaitAsync(ApprovalTimeout, ct))
            throw new ConnectException(429, "busy", "Another app is waiting for approval.");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ApprovalTimeout);
            bool allowed;
            try
            {
                allowed = await _approval.AskAsync(new ConnectApprovalRequest(request.App, request.Name!, request.Launch, request.Callback, replacing), timeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                allowed = false;
            }
            if (!allowed)
            {
                lock (_gate)
                    _deniedUntil[request.App] = DateTime.UtcNow + DenyCooldown;
                throw new ConnectException(403, "denied", "The person did not allow this app to connect.");
            }
        }
        finally
        {
            _asking.Release();
        }

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        lock (_gate)
        {
            _grants[request.App] = new ConnectGrant { App = request.App, TokenHash = Hash(token), Approved = fingerprint };
            _deniedUntil.Remove(request.App);
            UpdateMeta(request);
        }
        SaveGrants();
        Persist(request.App);
        _log.LogInformation("App {App} connected", request.App);
        return token;
    }

    private void UpdateMeta(RegisterRequest request)
    {
        var entry = Entry(request.App);
        entry.File.Name = request.Name!;
        entry.File.Icon = request.Icon;
        entry.File.Launch = request.Launch;
        entry.Callback = request.Callback;
        entry.CallbackFailed = false;
    }

    private static bool TokenMatches(ConnectGrant grant, string token) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(grant.TokenHash), Encoding.ASCII.GetBytes(Hash(token)));

    /// <summary>True if the token belongs to the app.</summary>
    public bool Authenticate(string app, string? token)
    {
        lock (_gate)
            return token is { Length: > 0 } && _grants.TryGetValue(app, out var grant) && TokenMatches(grant, token);
    }

    /// <summary>Takes an app's permission away and forgets what it offered. Keys of the app stay in profiles and show as unknown.</summary>
    public bool Revoke(string app)
    {
        bool had;
        lock (_gate)
        {
            had = _grants.Remove(app);
            if (_apps.Remove(app, out var entry))
                entry.CloseAll();
            RebuildRegistrations();
        }
        if (had)
        {
            SaveGrants();
            try
            {
                File.Delete(AppFile(app));
            }
            catch (IOException)
            {
            }
            RaiseActionsChanged(app);
        }
        return had;
    }

    /// <summary>Allowed apps and whether they are connected right now.</summary>
    public IReadOnlyList<ConnectAppInfo> Connected()
    {
        lock (_gate)
            return _grants.Keys.Order().Select(a =>
            {
                var e = _apps.GetValueOrDefault(a);
                return new ConnectAppInfo(a, e?.File.Name ?? a, IsOnlineLocked(e), e?.File.Actions.Count ?? 0, e?.Placed.Count ?? 0);
            }).ToList();
    }

    public IReadOnlyList<ConnectAppFile> Apps
    {
        get
        {
            lock (_gate)
                return [.. _apps.Values.Select(e => e.File)];
        }
    }

    // ---- what apps declare ----

    public void SetActions(string app, List<ConnectActionDef> actions)
    {
        ConnectValidator.CheckActions(actions);
        lock (_gate)
        {
            Entry(app).File.Actions = actions;
            RebuildRegistrations();
        }
        Persist(app);
        RaiseActionsChanged(app);
    }

    public void SetList(string app, string name, List<ConnectChoice> items)
    {
        ConnectValidator.ListName(name);
        ConnectValidator.CheckList(items);
        lock (_gate)
        {
            var lists = Entry(app).File.Lists;
            if (!lists.ContainsKey(name) && lists.Count >= ConnectValidator.MaxLists)
                throw new ConnectException(400, "invalid", $"At most {ConnectValidator.MaxLists} lists.");
            lists[name] = items;
            RebuildRegistrations();
        }
        Persist(app);
        RaiseActionsChanged(app);
    }

    public IReadOnlyList<ConnectChoice>? List(string app, string name)
    {
        lock (_gate)
            return _apps.GetValueOrDefault(app)?.File.Lists.GetValueOrDefault(name);
    }

    public ConnectActionDef? FindAction(string app, string action)
    {
        lock (_gate)
            return _apps.GetValueOrDefault(app)?.File.Actions.FirstOrDefault(a => string.Equals(a.Id, action, StringComparison.OrdinalIgnoreCase));
    }

    public string? LaunchOf(string app)
    {
        lock (_gate)
            return _apps.GetValueOrDefault(app)?.File.Launch;
    }

    // ---- live key content ----

    /// <summary>Merges pushed content into one key (or every key of the app when <paramref name="instance"/> is null).</summary>
    public void PushState(string app, string? instance, JsonElement patch)
    {
        lock (_gate)
        {
            var entry = Entry(app);
            if (instance is null)
            {
                entry.AppState = ConnectValidator.MergeState(entry.AppState, patch);
            }
            else
            {
                if (entry.InstanceState.Count >= 200 && !entry.InstanceState.ContainsKey(instance))
                    throw new ConnectException(400, "invalid", "Too many keys.");
                entry.InstanceState[instance] = ConnectValidator.MergeState(entry.InstanceState.GetValueOrDefault(instance), patch);
            }
        }
        StateChanged?.Invoke(app, instance);
    }

    /// <summary>What to draw for a key: the app-wide content with the key's own on top.</summary>
    public ConnectState? StateOf(string app, string instance)
    {
        lock (_gate)
        {
            var entry = _apps.GetValueOrDefault(app);
            if (entry is null)
                return null;
            var own = entry.InstanceState.GetValueOrDefault(instance);
            var shared = entry.AppState;
            if (own is null || shared is null)
                return own ?? shared;
            return new ConnectState
            {
                Title = own.Title ?? shared.Title, Value = own.Value ?? shared.Value, Progress = own.Progress ?? shared.Progress,
                Icon = own.Icon ?? shared.Icon, Color = own.Color ?? shared.Color, Badge = own.Badge ?? shared.Badge, Busy = own.Busy ?? shared.Busy,
            };
        }
    }

    // ---- keys on the deck ----

    public sealed record Placed(string Action, string Instance, Func<JsonObject> Options, string ControlType, int ControlIndex);

    public void KeyAppeared(string app, Placed placed)
    {
        lock (_gate)
        {
            if (!_grants.ContainsKey(app))
                return;
            Entry(app).Placed[placed.Instance] = placed;
        }
        Emit(app, EventFor("appear", placed));
    }

    public void KeyLeft(string app, string instance)
    {
        Placed? placed = null;
        lock (_gate)
        {
            if (_apps.GetValueOrDefault(app) is { } entry)
                entry.Placed.TryRemove(instance, out placed);
        }
        if (placed is not null)
            Emit(app, EventFor("disappear", placed));
    }

    public static JsonObject EventFor(string kind, Placed placed, int? ticks = null)
    {
        var e = new JsonObject
        {
            ["event"] = kind,
            ["action"] = placed.Action,
            ["instance"] = placed.Instance,
            ["control"] = new JsonObject { ["type"] = placed.ControlType, ["index"] = placed.ControlIndex },
            ["options"] = placed.Options(),
        };
        if (ticks is { } t)
            e["ticks"] = t;
        return e;
    }

    /// <summary>The person picked an item of one of the app's lists in a menu on the deck.</summary>
    public void Pick(string app, string list, ConnectChoice item, string menu) =>
        Emit(app, new JsonObject
        {
            ["event"] = "pick", ["list"] = list, ["value"] = item.Value, ["label"] = item.Label ?? item.Value, ["menu"] = menu,
        });

    // ---- delivery ----

    /// <summary>Sends an event to every open event stream of the app and to its callback.</summary>
    public void Emit(string app, JsonObject evt)
    {
        string? callback;
        List<Channel<string>> streams;
        var json = evt.ToJsonString();
        lock (_gate)
        {
            var entry = _apps.GetValueOrDefault(app);
            if (entry is null)
                return;
            callback = entry.Callback;
            streams = [.. entry.Streams];
        }
        foreach (var s in streams)
            s.Writer.TryWrite(json);
        if (callback is not null)
            _ = DeliverAsync(app, callback, json);
    }

    private async Task DeliverAsync(string app, string callback, string json)
    {
        try
        {
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await _http.PostAsync(callback, content);
            lock (_gate)
                if (_apps.GetValueOrDefault(app) is { } entry)
                    entry.CallbackFailed = !response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            lock (_gate)
                if (_apps.GetValueOrDefault(app) is { } entry)
                    entry.CallbackFailed = true;
            _log.LogDebug("Callback of {App} did not answer: {Message}", app, ex.Message);
        }
    }

    /// <summary>Opens an event stream. Everything the app needs to know about keys already on the deck is queued first.</summary>
    public ChannelReader<string> Subscribe(string app, out Action unsubscribe)
    {
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.DropOldest });
        List<Placed> placed;
        lock (_gate)
        {
            var entry = Entry(app);
            if (entry.Streams.Count >= MaxSubscribers)
                throw new ConnectException(429, "too_many_streams", "Too many open event streams for this app.");
            entry.Streams.Add(channel);
            placed = [.. entry.Placed.Values];
        }
        channel.Writer.TryWrite(new JsonObject { ["event"] = "hello", ["version"] = "1.0" }.ToJsonString());
        foreach (var p in placed)
            channel.Writer.TryWrite(EventFor("appear", p).ToJsonString());
        unsubscribe = () =>
        {
            lock (_gate)
                _apps.GetValueOrDefault(app)?.Streams.Remove(channel);
            channel.Writer.TryComplete();
        };
        return channel.Reader;
    }

    private bool IsOnlineLocked(AppEntry? e) => e is not null && (e.Streams.Count > 0 || (e.Callback is not null && !e.CallbackFailed));

    public bool IsOnline(string app)
    {
        lock (_gate)
            return IsOnlineLocked(_apps.GetValueOrDefault(app));
    }

    /// <summary>
    /// Makes sure the app is listening: starts it with its launch command if it is not, and waits
    /// up to <paramref name="wait"/> for it to connect. Returns false if it never did.
    /// </summary>
    public async Task<bool> EnsureOnlineAsync(string app, TimeSpan wait, CancellationToken ct = default)
    {
        if (IsOnline(app))
            return true;
        if (LaunchOf(app) is { } launch)
            TryLaunch(launch);
        var until = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < until && !ct.IsCancellationRequested)
        {
            if (IsOnline(app))
                return true;
            await Task.Delay(150, ct);
        }
        return IsOnline(app);
    }

    private DateTime _lastLaunch = DateTime.MinValue;

    private void TryLaunch(string commandLine)
    {
        lock (_gate)
        {
            if ((DateTime.UtcNow - _lastLaunch).TotalSeconds < 10)
                return; // already started, give it time
            _lastLaunch = DateTime.UtcNow;
        }
        try
        {
            var (file, args) = SplitCommand(commandLine);
            if (!File.Exists(file))
            {
                _log.LogWarning("Launch target {File} does not exist", file);
                return;
            }
            Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(file) ?? "" })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _log.LogWarning("Could not start {Command}: {Message}", commandLine, ex.Message);
        }
    }

    /// <summary>Splits a launch command into program and arguments (a quoted path may contain spaces).</summary>
    public static (string File, string Args) SplitCommand(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            if (end > 0)
                return (command[1..end], command[(end + 1)..].Trim());
        }
        if (File.Exists(command))
            return (command, "");
        var space = command.IndexOf(' ');
        return space < 0 ? (command, "") : (command[..space], command[(space + 1)..].Trim());
    }

    // ---- storage ----

    private AppEntry Entry(string app)
    {
        if (!_apps.TryGetValue(app, out var entry))
            _apps[app] = entry = new AppEntry { File = new ConnectAppFile { Id = app, Name = app } };
        return entry;
    }

    private void RebuildRegistrations() =>
        _registrations = [.. _apps.Values.SelectMany(e => ConnectCatalog.Registrations(e.File))];

    private string AppFile(string app) => Path.Combine(_paths.ConnectAppsDirectory, app + ".json");
    private string GrantsFile => Path.Combine(_paths.ConnectDirectory, "tokens.json");

    private void Load()
    {
        try
        {
            if (File.Exists(GrantsFile))
                foreach (var g in JsonSerializer.Deserialize<List<ConnectGrant>>(File.ReadAllText(GrantsFile), ConnectJson.Options) ?? [])
                    if (ConnectValidator.IsAppId(g.App))
                        _grants[g.App] = g;
            foreach (var app in _grants.Keys)
            {
                if (!File.Exists(AppFile(app)))
                    continue;
                try
                {
                    if (JsonSerializer.Deserialize<ConnectAppFile>(File.ReadAllText(AppFile(app)), ConnectJson.Options) is { } file)
                    {
                        file.Id = app;
                        _apps[app] = new AppEntry { File = file };
                    }
                }
                catch (JsonException ex)
                {
                    _log.LogWarning("Could not read the saved actions of {App}: {Message}", app, ex.Message);
                }
            }
            RebuildRegistrations();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            _log.LogWarning("Could not read connected apps: {Message}", ex.Message);
        }
    }

    private void SaveGrants()
    {
        List<ConnectGrant> grants;
        lock (_gate)
            grants = [.. _grants.Values];
        WriteAtomic(GrantsFile, JsonSerializer.Serialize(grants, ConnectJson.Options));
    }

    private void Persist(string app)
    {
        string json;
        lock (_gate)
        {
            if (!_apps.TryGetValue(app, out var entry))
                return;
            RebuildRegistrations();
            json = JsonSerializer.Serialize(entry.File, ConnectJson.Options);
        }
        WriteAtomic(AppFile(app), json);
    }

    private void WriteAtomic(string path, string content)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, content);
            File.Move(temp, path, overwrite: true);
        }
        catch (IOException ex)
        {
            _log.LogWarning("Could not save {File}: {Message}", path, ex.Message);
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _asking.Dispose();
    }

    private sealed class AppEntry
    {
        public required ConnectAppFile File { get; init; }
        public string? Callback { get; set; }
        public bool CallbackFailed { get; set; }
        public ConnectState? AppState { get; set; }
        public Dictionary<string, ConnectState> InstanceState { get; } = [];
        public ConcurrentDictionary<string, Placed> Placed { get; } = [];
        public List<Channel<string>> Streams { get; } = [];

        public void CloseAll()
        {
            foreach (var s in Streams)
                s.Writer.TryComplete();
            Streams.Clear();
        }
    }
}
