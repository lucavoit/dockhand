using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dockhand.Core.Runtime;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Dockhand.Core.Configuration;

namespace Dockhand.Core.Connect;

/// <summary>
/// The HTTP side of Dockhand Connect (docs/CONNECT.md): JSON over a plain socket on 127.0.0.1
/// only, like the phone remote but never reachable from the network. Browsers are kept out: a
/// request carrying an Origin header, or a Host that is not this PC's own address, is refused
/// (a web page cannot talk to it, not even by DNS tricks).
/// </summary>
public sealed class ConnectServer(ConnectHub hub, ProfileStore profiles, ILogger<ConnectServer> log) : BackgroundService
{
    public const string ApiVersion = "1.0";
    private const int MaxHeaderBytes = 16 * 1024;
    private const int MaxBodyBytes = 256 * 1024;
    private const int MaxConnections = 32;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(15);

    private readonly SemaphoreSlim _connections = new(MaxConnections);
    private TcpListener? _listener;
    private int _port;
    private CancellationTokenSource? _listening;

    /// <summary>The port in use, 0 when off.</summary>
    public int Port => _port;

    public sealed record Request(string Method, string Path, IReadOnlyDictionary<string, string> Headers, string Body);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        profiles.Changed += _ => Reconfigure();
        Reconfigure();
        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
        }
        Stop();
    }

    private void Reconfigure()
    {
        var settings = profiles.Current.Connect ?? new ConnectSettings();
        var want = settings.Enabled ? settings.Port : 0;
        if (want == _port)
            return;
        Stop();
        if (want == 0)
            return;
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, want);
            _listener.Start();
            _port = want;
            _listening = new CancellationTokenSource();
            _ = AcceptLoopAsync(_listener, _listening.Token);
            log.LogInformation("Dockhand Connect on 127.0.0.1:{Port}", want);
        }
        catch (SocketException ex)
        {
            log.LogWarning("Dockhand Connect could not use port {Port}: {Message}", want, ex.Message);
            Stop();
        }
    }

    private void Stop()
    {
        _listening?.Cancel();
        _listener?.Stop();
        _listener = null;
        _port = 0;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }
            if (!_connections.Wait(0))
            {
                client.Dispose();
                continue;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    await ServeAsync(client, ct);
                }
                finally
                {
                    _connections.Release();
                }
            }, CancellationToken.None);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        try
        {
            if (client.Client.RemoteEndPoint is not IPEndPoint remote || !IPAddress.IsLoopback(remote.Address))
                return;
            Request? request;
            var stream = client.GetStream();
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(RequestTimeout);
                request = await ReadRequestAsync(stream, timeout.Token);
            }
            if (request is null)
                return;
            var events = TryEventStream(request, out var stream1) ? stream1 : null;
            if (events is not null)
            {
                await StreamEventsAsync(stream, events, ct);
                return;
            }
            var (status, body) = await HandleAsync(request, _port, ct);
            await WriteAsync(stream, status, "application/json", body, ct);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
        {
        }
    }

    private sealed record EventStream(string App, System.Threading.Channels.ChannelReader<string> Reader, Action Close);

    private bool TryEventStream(Request request, out EventStream? stream)
    {
        stream = null;
        var segments = Segments(request.Path);
        if (request.Method != "GET" || segments is not ["v1", "apps", var app, "events"] || Gate(request, _port) is not null
            || !hub.Authenticate(app, Bearer(request)))
            return false;
        try
        {
            var reader = hub.Subscribe(app, out var close);
            stream = new EventStream(app, reader, close);
            return true;
        }
        catch (ConnectException)
        {
            return false; // falls through to the normal handler, which reports the reason
        }
    }

    private static async Task StreamEventsAsync(NetworkStream stream, EventStream events, CancellationToken ct)
    {
        try
        {
            var head = "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n"u8.ToArray();
            await stream.WriteAsync(head, ct);
            while (!ct.IsCancellationRequested)
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                wait.CancelAfter(Heartbeat);
                string line;
                try
                {
                    if (!await events.Reader.WaitToReadAsync(wait.Token))
                        return; // completed: the app was revoked
                    if (!events.Reader.TryRead(out line!))
                        continue;
                    line = $"data: {line}\n\n";
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    line = ": keep-alive\n\n";
                }
                await stream.WriteAsync(Encoding.UTF8.GetBytes(line), ct); // fails once the app has gone
                await stream.FlushAsync(ct);
            }
        }
        finally
        {
            events.Close();
        }
    }

    private static async Task<Request?> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxHeaderBytes + MaxBodyBytes];
        var length = 0;
        int headerEnd;
        while ((headerEnd = buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8)) < 0)
        {
            if (length >= MaxHeaderBytes)
                return null;
            var read = await stream.ReadAsync(buffer.AsMemory(length, MaxHeaderBytes - length), ct);
            if (read == 0)
                return null;
            length += read;
        }
        var lines = Encoding.ASCII.GetString(buffer, 0, headerEnd).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length < 2)
            return null;
        var headers = lines.Skip(1).Select(l => l.Split(':', 2)).Where(p => p.Length == 2)
            .GroupBy(p => p[0].Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First()[1].Trim(), StringComparer.OrdinalIgnoreCase);
        var bodyStart = headerEnd + 4;
        string body;
        if (headers.TryGetValue("Transfer-Encoding", out var te) && te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            // .NET's HttpClient (and others) send JSON without a length: in chunks.
            if (await ReadChunkedAsync(stream, buffer.AsSpan(bodyStart, length - bodyStart).ToArray(), ct) is not { } decoded)
                return null;
            body = Encoding.UTF8.GetString(decoded);
        }
        else
        {
            var contentLength = headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var n) ? n : 0;
            if (contentLength < 0 || contentLength > MaxBodyBytes)
                return null;
            while (length < bodyStart + contentLength)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(length, bodyStart + contentLength - length), ct);
                if (read == 0)
                    return null;
                length += read;
            }
            body = Encoding.UTF8.GetString(buffer, bodyStart, contentLength);
        }
        var target = first[1];
        var q = target.IndexOf('?');
        return new Request(first[0].ToUpperInvariant(), q < 0 ? target : target[..q], headers, body);
    }

    /// <summary>Decodes a chunked body that started with <paramref name="already"/>; null if it is malformed or too big.</summary>
    private static async Task<byte[]?> ReadChunkedAsync(NetworkStream stream, byte[] already, CancellationToken ct)
    {
        var raw = new List<byte>(already);
        var body = new List<byte>();
        var pos = 0;
        var chunk = new byte[4096];

        async Task<bool> Have(int count)
        {
            while (raw.Count - pos < count)
            {
                if (raw.Count > 2 * MaxBodyBytes)
                    return false;
                var read = await stream.ReadAsync(chunk, ct);
                if (read == 0)
                    return false;
                raw.AddRange(chunk.AsSpan(0, read).ToArray());
            }
            return true;
        }

        while (true)
        {
            // size line: hex digits, optional ";extension", CRLF
            int eol;
            while ((eol = IndexOfCrLf(raw, pos)) < 0)
            {
                if (raw.Count - pos > 64 || !await Have(raw.Count - pos + 1))
                    return null;
            }
            var line = Encoding.ASCII.GetString(raw.GetRange(pos, eol - pos).ToArray());
            var size = line.Split(';')[0].Trim();
            if (!int.TryParse(size, System.Globalization.NumberStyles.HexNumber, null, out var n) || n < 0 || body.Count + n > MaxBodyBytes)
                return null;
            pos = eol + 2;
            if (n == 0)
                return [.. body]; // trailers, if any, are left unread
            if (!await Have(n + 2))
                return null;
            body.AddRange(raw.GetRange(pos, n));
            pos += n + 2;
        }
    }

    private static int IndexOfCrLf(List<byte> bytes, int from)
    {
        for (var i = from; i + 1 < bytes.Count; i++)
            if (bytes[i] == (byte)'\r' && bytes[i + 1] == (byte)'\n')
                return i;
        return -1;
    }

    private static async Task WriteAsync(NetworkStream stream, int status, string type, byte[] body, CancellationToken ct)
    {
        var reason = status switch
        {
            200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found",
            409 => "Conflict", 413 => "Payload Too Large", 429 => "Too Many Requests", _ => "Error",
        };
        var head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
        await stream.WriteAsync(body, ct);
    }

    // ---- routing (public for tests) ----

    private static string[] Segments(string path) =>
        path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();

    private static string? Bearer(Request r) =>
        r.Headers.TryGetValue("Authorization", out var h) && h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? h[7..].Trim() : null;

    /// <summary>Refuses browsers and anything not addressed to this PC's own loopback name.</summary>
    private static (int, byte[])? Gate(Request r, int port)
    {
        if (r.Headers.ContainsKey("Origin"))
            return Error(403, "browser", "Web pages may not use this interface.");
        if (!r.Headers.TryGetValue("Host", out var host)
            || !(host.Equals($"127.0.0.1:{port}", StringComparison.OrdinalIgnoreCase) || host.Equals($"localhost:{port}", StringComparison.OrdinalIgnoreCase)
                 || host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)))
            return Error(403, "host", "Use 127.0.0.1 or localhost.");
        return null;
    }

    private static (int, byte[]) Error(int status, string code, string message) =>
        (status, JsonSerializer.SerializeToUtf8Bytes(new { error = new { code, message } }, ConnectJson.Options));

    private static (int, byte[]) Ok(object? value = null) =>
        (200, JsonSerializer.SerializeToUtf8Bytes(value ?? new { ok = true }, ConnectJson.Options));

    public async Task<(int Status, byte[] Body)> HandleAsync(Request request, int port, CancellationToken ct)
    {
        if (Gate(request, port) is { } refused)
            return refused;
        var segments = Segments(request.Path);
        try
        {
            switch (request.Method, segments)
            {
                case ("GET", ["v1"]):
                    return Ok(new { version = ApiVersion, maxUpdatesPerSecond = 10 });
                case ("POST", ["v1", "apps"]):
                    return await RegisterAsync(request, ct);
            }
            if (segments is not ["v1", "apps", var app, ..var rest])
                return Error(404, "not_found", "Unknown path.");
            if (!ConnectValidator.IsAppId(app) || !hub.Authenticate(app, Bearer(request)))
                return Error(401, "unauthorized", "Missing or wrong token. Register first (POST /v1/apps).");
            switch (request.Method, rest)
            {
                case ("GET", []):
                    return Ok(new { app, online = hub.IsOnline(app) });
                case ("DELETE", []):
                    hub.Revoke(app);
                    return Ok();
                case ("PUT", ["actions"]):
                    var actions = JsonSerializer.Deserialize<ActionsBody>(request.Body, ConnectJson.Options)?.Actions
                        ?? throw new ConnectException(400, "invalid", "Expected {\"actions\": [...]}.");
                    hub.SetActions(app, actions);
                    return Ok(new { ok = true, actions = actions.Count });
                case ("PUT", ["lists", var name]):
                    var items = JsonSerializer.Deserialize<ListBody>(request.Body, ConnectJson.Options)?.Items
                        ?? throw new ConnectException(400, "invalid", "Expected {\"items\": [...]}.");
                    hub.SetList(app, name, items);
                    return Ok();
                case ("PUT", ["state"]):
                    hub.PushState(app, null, ParseObject(request.Body));
                    return Ok();
                case ("PUT", ["instances", var instance, "state"]):
                    if (instance.Length is 0 or > 200)
                        throw new ConnectException(400, "invalid", "Bad instance id.");
                    hub.PushState(app, instance, ParseObject(request.Body));
                    return Ok();
                case ("GET", ["events"]):
                    return Error(429, "too_many_streams", "Too many open event streams for this app.");
            }
            return Error(404, "not_found", "Unknown path.");
        }
        catch (ConnectException ex)
        {
            return Error(ex.Status, ex.Code, ex.Message);
        }
        catch (JsonException ex)
        {
            return Error(400, "invalid_json", ex.Message);
        }
    }

    private async Task<(int, byte[])> RegisterAsync(Request request, CancellationToken ct)
    {
        var body = JsonSerializer.Deserialize<RegisterRequest>(request.Body, ConnectJson.Options)
            ?? throw new ConnectException(400, "invalid", "Expected a JSON object.");
        var token = await hub.RegisterAsync(body, Bearer(request), ct);
        return token is null
            ? Ok(new { ok = true, status = "approved" })
            : Ok(new { ok = true, status = "approved", token });
    }

    private static JsonElement ParseObject(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private sealed class ActionsBody
    {
        public List<ConnectActionDef>? Actions { get; set; }
    }

    private sealed class ListBody
    {
        public List<ConnectChoice>? Items { get; set; }
    }
}
