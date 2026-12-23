using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dockhand.Core.Configuration;
using Dockhand.Core.Runtime;
using Dockhand.Device;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dockhand.Core.Remote;

/// <summary>
/// The deck in a phone or desktop browser on the local network. Off unless <c>remote.enabled</c>.
/// A tiny HTTP server on a plain socket (no web framework, no URL reservation, no admin rights).
/// Every API call needs the secret token, which travels in the link's #fragment, so it never
/// shows up in server logs or browser history sent anywhere; only private network addresses
/// are answered.
/// </summary>
public sealed class RemoteServer(DeckRuntime runtime, ProfileStore profiles, DeckPaths paths, ILogger<RemoteServer> log) : BackgroundService
{
    private const int MaxRequestBytes = 16 * 1024;
    private const int MaxConnections = 32;
    private readonly SemaphoreSlim _connections = new(MaxConnections);

    /// <summary>How long one request may take in total, so a silent client can't hold a connection.</summary>
    internal TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(10);
    private TcpListener? _listener;
    private int _port;
    private CancellationTokenSource? _listening;

    /// <summary>The secret in the remote link; created once and kept in the data folder.</summary>
    public string Token => LoadOrCreateToken(paths.DataDirectory);

    /// <summary>The link to open on a phone, or null when the remote is off.</summary>
    public string? Link => profiles.Current.Remote is { Enabled: true } r ? $"http://{LanAddress() ?? "localhost"}:{r.Port}/#{Token}" : null;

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
        var settings = profiles.Current.Remote;
        var want = settings is { Enabled: true } ? settings.Port : 0;
        if (want == _port)
            return;
        Stop();
        if (want == 0)
            return;
        try
        {
            _listener = new TcpListener(IPAddress.Any, want); // the link is always an IPv4 address; also works with IPv6 disabled
            _listener.Start();
            _port = want;
            _listening = new CancellationTokenSource();
            _ = AcceptLoopAsync(_listener, _listening.Token);
            log.LogInformation("Phone remote on port {Port}", want);
        }
        catch (SocketException ex)
        {
            log.LogWarning("Phone remote could not use port {Port}: {Message}", want, ex.Message);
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
                client.Dispose(); // far more than a phone or two needs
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
            if (client.Client.RemoteEndPoint is not IPEndPoint remote || !IsLocalNetwork(remote.Address))
                return; // say nothing to the internet
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); // socket timeouts don't apply to async reads
            timeout.CancelAfter(RequestTimeout);
            ct = timeout.Token;
            var stream = client.GetStream();
            var request = await ReadRequestAsync(stream, ct);
            if (request is null)
                return;
            var (status, type, body) = Handle(request);
            var head = $"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\n" +
                       "X-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
            await stream.WriteAsync(body, ct);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    public sealed record Request(string Method, string Path, IReadOnlyDictionary<string, string> Query, IReadOnlyDictionary<string, string> Headers, string Body);

    private static async Task<Request?> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxRequestBytes];
        var length = 0;
        int headerEnd;
        while ((headerEnd = IndexOf(buffer, length, "\r\n\r\n"u8)) < 0)
        {
            if (length == buffer.Length)
                return null;
            var read = await stream.ReadAsync(buffer.AsMemory(length), ct);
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
        var contentLength = headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var n) ? n : 0;
        if (contentLength < 0 || headerEnd + 4 + contentLength > buffer.Length)
            return null;
        while (length < headerEnd + 4 + contentLength)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), ct);
            if (read == 0)
                return null;
            length += read;
        }
        var target = first[1];
        var q = target.IndexOf('?');
        var path = q < 0 ? target : target[..q];
        var query = (q < 0 ? "" : target[(q + 1)..]).Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)).GroupBy(p => Uri.UnescapeDataString(p[0]))
            .ToDictionary(g => g.Key, g => g.First() is { Length: > 1 } p ? Uri.UnescapeDataString(p[1]) : "");
        return new Request(first[0], path, query, headers, Encoding.UTF8.GetString(buffer, headerEnd + 4, contentLength));
    }

    private static int IndexOf(byte[] buffer, int length, ReadOnlySpan<byte> needle) =>
        buffer.AsSpan(0, length).IndexOf(needle);

    /// <summary>Routes one request. Public for tests.</summary>
    public (string Status, string Type, byte[] Body) Handle(Request request)
    {
        if (request.Method == "GET" && request.Path is "/" or "/index.html")
            return ("200 OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(RemotePage.Html));
        if (!request.Path.StartsWith("/api/", StringComparison.Ordinal))
            return ("404 Not Found", "text/plain", "Not found"u8.ToArray());
        if (!request.Headers.TryGetValue("X-Dockhand-Token", out var token) || !TokenMatches(token))
            return ("401 Unauthorized", "text/plain", "Open the link from Dockhand, including the part after #."u8.ToArray());
        try
        {
            switch (request.Method, request.Path)
            {
                case ("GET", "/api/snapshot"):
                    var since = request.Query.TryGetValue("since", out var s) && long.TryParse(s, out var v) ? v : -1;
                    return Json(SnapshotJson(runtime.Snapshot(since)));
                case ("POST", "/api/input"):
                    using (var doc = JsonDocument.Parse(request.Body))
                    {
                        var r = doc.RootElement;
                        var control = new Control(r.GetProperty("control").GetString() switch
                        {
                            "button" => ControlType.Button,
                            "knob" => ControlType.Knob,
                            _ => ControlType.Key,
                        }, r.GetProperty("index").GetInt32());
                        switch (r.GetProperty("kind").GetString())
                        {
                            case "turn":
                                runtime.Simulate(new InputEvent(control, InputKind.Turn, Math.Clamp(r.TryGetProperty("delta", out var d) ? d.GetInt32() : 1, -10, 10)));
                                break;
                            case "down":
                                runtime.Simulate(new InputEvent(control, InputKind.Down));
                                break;
                            case "up":
                                runtime.Simulate(new InputEvent(control, InputKind.Up));
                                break;
                            default:
                                runtime.Simulate(new InputEvent(control, InputKind.Down));
                                runtime.Simulate(new InputEvent(control, InputKind.Up));
                                break;
                        }
                    }
                    return Json(new { ok = true });
                case ("POST", "/api/page"):
                    using (var doc = JsonDocument.Parse(request.Body))
                        runtime.GoToPage(doc.RootElement.GetProperty("name").GetString() ?? "");
                    return Json(new { ok = true });
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return ("400 Bad Request", "text/plain", Encoding.UTF8.GetBytes(ex.Message));
        }
        return ("404 Not Found", "text/plain", "Not found"u8.ToArray());
    }

    private static object SnapshotJson(DeckSnapshot s) => new
    {
        version = s.Version,
        page = s.Page,
        pages = s.Pages,
        device = s.Device,
        keys = s.Keys,
        buttons = s.Buttons,
        knobs = s.Knobs,
        frames = s.Frames?.ToDictionary(f => f.Key.ToString(), f => f.Value is null ? null : Convert.ToBase64String(f.Value)),
    };

    private static (string, string, byte[]) Json(object value) =>
        ("200 OK", "application/json", JsonSerializer.SerializeToUtf8Bytes(value, DeckProtocol.Json));

    private bool TokenMatches(string token) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(Token));

    public static string LoadOrCreateToken(string dataDirectory)
    {
        var path = Path.Combine(dataDirectory, "remote-token");
        try
        {
            if (File.Exists(path) && File.ReadAllText(path).Trim() is { Length: >= 20 } existing)
                return existing;
        }
        catch (IOException)
        {
        }
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)).Replace('+', '-').Replace('/', '_');
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(path, token);
        return token;
    }

    /// <summary>Loopback, private (10/8, 172.16/12, 192.168/16), link-local and IPv6 unique-local addresses.</summary>
    public static bool IsLocalNetwork(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address))
            return true;
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
        }
        return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal;
    }

    /// <summary>This PC's address on the home network, for the link.</summary>
    public static string? LanAddress()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Count > 0)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && IsLocalNetwork(a))?.ToString();
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }
}
