// Dockhand Connect client: one file, no packages (net8.0 or newer). Copy it into your app.
// Protocol and field reference: deck/docs/CONNECT.md
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace DockhandConnectSample;

/// <summary>One action your app offers. Build it with the helpers below, e.g. <c>new ActionDef("start", "Start build") with { Icon = "play" }</c>.</summary>
public sealed record ActionDef(string Id, string Name)
{
    public string? Description { get; init; }
    public string? Group { get; init; }

    /// <summary>"press" (any control), "knob" (also gets turns) or "screen" (only shows something).</summary>
    public string Placement { get; init; } = "press";

    public bool Live { get; init; }
    public string? Icon { get; init; }

    /// <summary>
    /// Id of another action of yours whose picture keys with this action show by default (usually a
    /// "screen" action). The person can change the press and the picture separately. Options the
    /// picture has under the same name as this action's get this key's values.
    /// </summary>
    public string? Display { get; init; }

    public IReadOnlyList<OptionDef> Options { get; init; } = [];
}

/// <summary>One setting of a key. The editor draws a form field for it; you get the value back in every event.</summary>
public sealed record OptionDef(string Key, string Label, string Type)
{
    public string? Help { get; init; }
    public object? Default { get; init; }
    public bool Required { get; init; }
    public int? MaxLength { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public IReadOnlyList<ListItem>? Choices { get; init; }

    /// <summary>Name of a list you serve with <see cref="DockhandConnection.SetListAsync"/>.</summary>
    public string? ChoicesFrom { get; init; }

    public static OptionDef Text(string key, string label, string? @default = null) => new(key, label, "text") { Default = @default };
    public static OptionDef Integer(string key, string label, int min, int max, int @default) => new(key, label, "integer") { Min = min, Max = max, Default = @default };
    public static OptionDef Toggle(string key, string label, bool @default = false) => new(key, label, "toggle") { Default = @default };
    public static OptionDef Color(string key, string label, string? @default = null) => new(key, label, "color") { Default = @default };
    public static OptionDef Icon(string key, string label) => new(key, label, "icon");
    public static OptionDef Choice(string key, string label, params ListItem[] choices) =>
        new(key, label, "choice") { Choices = choices, Default = choices.Length > 0 ? choices[0].Value : null };
    public static OptionDef ChoiceFrom(string key, string label, string list) => new(key, label, "choice") { ChoicesFrom = list };
}

/// <summary>A choice or a list entry: <c>Value</c> is what you receive, <c>Label</c> what the person sees.</summary>
public sealed record ListItem(string Value, string? Label = null, string? Icon = null);

/// <summary>What a key shows. Every property is optional; only the ones you set change.</summary>
public sealed class KeyState
{
    public string? Title { get; set; }
    public string? Value { get; set; }

    /// <summary>0 to 1: a ring around the value.</summary>
    public double? Progress { get; set; }

    public string? Icon { get; set; }
    public string? Color { get; set; }
    public string? Badge { get; set; }
    public bool? Busy { get; set; }

    /// <summary>Property names to clear on the key (send as null).</summary>
    [JsonIgnore]
    public HashSet<string> Clear { get; } = [];

    internal JsonObject ToJson()
    {
        var o = new JsonObject();
        void Put(string name, JsonNode? value)
        {
            if (value is not null)
                o[name] = value;
            else if (Clear.Contains(name))
                o[name] = null;
        }
        Put("title", Title is null ? null : JsonValue.Create(Title));
        Put("value", Value is null ? null : JsonValue.Create(Value));
        Put("progress", Progress is null ? null : JsonValue.Create(Progress.Value));
        Put("icon", Icon is null ? null : JsonValue.Create(Icon));
        Put("color", Color is null ? null : JsonValue.Create(Color));
        Put("badge", Badge is null ? null : JsonValue.Create(Badge));
        Put("busy", Busy is null ? null : JsonValue.Create(Busy.Value));
        return o;
    }
}

/// <summary>
/// An event from Dockhand. <see cref="Kind"/> is hello, appear, disappear, press, turn or pick.
/// <see cref="Options"/> are the key's settings, already fitted to your schema.
/// </summary>
public sealed class DockhandEvent(JsonElement json)
{
    public JsonElement Json { get; } = json;
    public string Kind => Text("event") ?? "";
    public string? Action => Text("action");

    /// <summary>Names one key; use it to push state for that key only.</summary>
    public string? Instance => Text("instance");

    public int Ticks => Json.TryGetProperty("ticks", out var t) && t.TryGetInt32(out var n) ? n : 0;

    /// <summary>For <c>pick</c>: the list and the chosen item.</summary>
    public string? List => Text("list");
    public string? Value => Text("value");
    public string? Label => Text("label");

    public string? Text(string name) => Json.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public string? Option(string key) =>
        Json.TryGetProperty("options", out var o) && o.TryGetProperty(key, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString() : null;

    public int OptionInt(string key, int fallback = 0) => int.TryParse(Option(key), out var n) ? n : fallback;
    public bool OptionBool(string key) => Option(key) == "true" || Option(key) == "True";

    public override string ToString() => Json.GetRawText();
}

/// <summary>An error Dockhand answered with: <c>Code</c> is e.g. "invalid", "denied" or "unauthorized".</summary>
public sealed class DockhandException(HttpStatusCode status, string code, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
    public string Code { get; } = code;
}

/// <summary>
/// Your app's connection to Dockhand. Typical use:
/// <code>
/// using var dock = new DockhandConnection("mytool", "My Tool", tokenFile: "dockhand-token.txt");
/// await dock.RegisterAsync();                   // asks the person once; the token is kept in the file
/// await dock.DeclareActionsAsync(actions);
/// await foreach (var e in dock.EventsAsync(ct)) { /* press, turn, pick, ... */ }
/// </code>
/// </summary>
public sealed class DockhandConnection : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly HttpClient _http;
    private readonly string _app;
    private readonly string _name;
    private readonly string? _tokenFile;
    private string? _token;

    /// <param name="app">Stable id: lowercase letters, digits and '-'.</param>
    /// <param name="name">What the person sees in the allow dialog and the editor.</param>
    /// <param name="tokenFile">Where to keep the token between runs. Keep it where only you can read it (your app's settings folder).</param>
    /// <param name="port">Dockhand's Connect port (settings: "connect" in profile.json).</param>
    public DockhandConnection(string app, string name, string? tokenFile = null, int port = 8766, HttpMessageHandler? handler = null)
    {
        (_app, _name, _tokenFile) = (app, name, tokenFile);
        _http = new HttpClient(handler ?? new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri($"http://127.0.0.1:{port}/v1/"), Timeout = Timeout.InfiniteTimeSpan };
        if (tokenFile is not null && File.Exists(tokenFile))
            _token = File.ReadAllText(tokenFile).Trim();
    }

    /// <summary>Command that starts your app; Dockhand runs it when a key is pressed while you are not listening.</summary>
    public string? Launch { get; set; }

    /// <summary>Optional webhook (http://127.0.0.1:…) instead of, or besides, <see cref="EventsAsync"/>.</summary>
    public string? Callback { get; set; }

    /// <summary>
    /// Introduces the app. The first time (or after the person removed it) Dockhand shows a dialog
    /// and this waits for the answer, up to a minute; a refusal throws <see cref="DockhandException"/> "denied".
    /// </summary>
    public async Task RegisterAsync(CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(70));
        var body = new { app = _app, name = _name, launch = Launch, callback = Callback };
        using var response = await Send(HttpMethod.Post, "apps", body, auth: true, cts.Token);
        var reply = await Read(response, cts.Token);
        if (reply?["token"]?.GetValue<string>() is { } token)
        {
            _token = token;
            if (_tokenFile is not null)
                await File.WriteAllTextAsync(_tokenFile, token, ct);
        }
    }

    /// <summary>Replaces what you offer. Call again whenever it changes.</summary>
    public Task DeclareActionsAsync(IEnumerable<ActionDef> actions, CancellationToken ct = default) =>
        Put($"apps/{_app}/actions", new { actions }, ct);

    /// <summary>Serves a list for options with <c>ChoicesFrom</c> and for menus on the deck.</summary>
    public Task SetListAsync(string name, IEnumerable<ListItem> items, CancellationToken ct = default) =>
        Put($"apps/{_app}/lists/{name}", new { items }, ct);

    /// <summary>Shows content on one key (<paramref name="instance"/> from an event), or on every key of the app when null.</summary>
    public Task PushStateAsync(string? instance, KeyState state, CancellationToken ct = default) =>
        Put(instance is null ? $"apps/{_app}/state" : $"apps/{_app}/instances/{Uri.EscapeDataString(instance)}/state", state.ToJson(), ct);

    /// <summary>Takes the app off the deck for good (the token stops working).</summary>
    public async Task ForgetAsync(CancellationToken ct = default)
    {
        using var response = await Send(HttpMethod.Delete, $"apps/{_app}", null, auth: true, ct);
        await Read(response, ct);
        if (_tokenFile is not null)
            File.Delete(_tokenFile);
        _token = null;
    }

    /// <summary>
    /// Events as they happen. Connects (registering first if needed) and, when the connection drops
    /// because Dockhand restarted, connects again after a moment, until <paramref name="ct"/> is cancelled.
    /// </summary>
    public async IAsyncEnumerable<DockhandEvent> EventsAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        while (!ct.IsCancellationRequested)
        {
            StreamReader? reader = null;
            HttpResponseMessage? response = null;
            try
            {
                var request = new HttpRequestMessage(HttpMethod.Get, $"apps/{_app}/events");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
                response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    await RegisterAsync(ct); // token lost or removed: ask again
                    continue;
                }
                response.EnsureSuccessStatusCode();
                reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct), Encoding.UTF8);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                response?.Dispose();
                await Task.Delay(TimeSpan.FromSeconds(2), ct); // Dockhand not running (yet)
                continue;
            }

            using (response)
            using (reader)
            {
                while (!ct.IsCancellationRequested)
                {
                    string? line;
                    try
                    {
                        line = await reader.ReadLineAsync(ct);
                    }
                    catch (IOException)
                    {
                        break;
                    }
                    if (line is null)
                        break; // closed
                    if (!line.StartsWith("data: ", StringComparison.Ordinal))
                        continue; // blank line or ": keep-alive"
                    using var doc = JsonDocument.Parse(line.AsSpan(6).ToString());
                    yield return new DockhandEvent(doc.RootElement.Clone());
                }
            }
            if (!ct.IsCancellationRequested)
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
    }

    private async Task Put(string path, object body, CancellationToken ct)
    {
        using var response = await Send(HttpMethod.Put, path, body, auth: true, ct);
        await Read(response, ct);
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body, bool auth, CancellationToken ct)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = JsonContent.Create(body, options: Json);
        if (auth && _token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        return _http.SendAsync(request, ct);
    }

    private static async Task<JsonNode?> Read(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        var node = text.Length > 0 ? JsonNode.Parse(text) : null;
        if (!response.IsSuccessStatusCode)
        {
            var error = node?["error"];
            throw new DockhandException(response.StatusCode, error?["code"]?.GetValue<string>() ?? "error", error?["message"]?.GetValue<string>() ?? response.ReasonPhrase ?? "Request failed");
        }
        return node;
    }

    public void Dispose() => _http.Dispose();
}
