using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dockhand.Core.Runtime;

namespace Dockhand.Core.Remote;

/// <summary>
/// The local control pipe: a named pipe only the current user can open (no network port).
/// Plain-text lines are the "Dockhand ctl" commands; lines starting with "{" are JSON requests
/// from the editor, answered with one JSON line each on a connection that stays open.
/// </summary>
public static class DeckProtocol
{
    public const string PipeName = "Dockhand.Control";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

/// <summary>One editor request. <see cref="Cmd"/>: snapshot, input, page, brightness, screensaver (Value 1 = show, 0 = end), test (light every key for a moment), reconnect, connect.list, connect.revoke (Name = app).</summary>
public sealed record DeckRequest(
    string Cmd,
    long? Since = null,
    string? Control = null,
    int? Index = null,
    string? Kind = null,
    int? Delta = null,
    string? Name = null,
    int? Value = null);

public sealed record DeckReply(bool Ok, string? Error = null, DeckSnapshot? Snapshot = null, IReadOnlyList<Connect.ConnectAppInfo>? Apps = null,
    DeckSpeed? Speed = null);

/// <summary>Client side of the pipe, used by the editor. One request at a time; reconnects on demand.</summary>
public sealed class DeckClient(string pipeName = DeckProtocol.PipeName) : IDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private NamedPipeClientStream? _pipe;
    private StreamReader? _reader;
    private StreamWriter? _writer;

    public bool IsConnected => _pipe?.IsConnected == true;

    private volatile bool _disposed;

    public async Task<DeckReply?> SendAsync(DeckRequest request, int connectTimeoutMs = 300, CancellationToken ct = default)
    {
        if (_disposed)
            return null;
        try
        {
            await _lock.WaitAsync(ct);
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
        try
        {
            for (var attempt = 0; attempt < 2 && !_disposed; attempt++)
            {
                try
                {
                    if (!IsConnected && !await ConnectAsync(connectTimeoutMs, ct))
                        return null;
                    await _writer!.WriteLineAsync(JsonSerializer.Serialize(request, DeckProtocol.Json).AsMemory(), ct);
                    var line = await _reader!.ReadLineAsync(ct);
                    if (line is null)
                        throw new IOException("Pipe closed");
                    return JsonSerializer.Deserialize<DeckReply>(line, DeckProtocol.Json);
                }
                catch (IOException)
                {
                    Close(); // Dockhand restarted: reconnect once
                }
                catch (Exception) when (_disposed)
                {
                    return null;
                }
            }
            return null;
        }
        finally
        {
            if (!_disposed)
                _lock.Release();
        }
    }

    private async Task<bool> ConnectAsync(int timeoutMs, CancellationToken ct)
    {
        Close();
        NamedPipeClientStream pipe;
        try
        {
            pipe = await DeckPipe.ConnectAsync(pipeName, timeoutMs, ct);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
        if (_disposed)
        {
            pipe.Dispose();
            return false;
        }
        _pipe = pipe;
        _reader = new StreamReader(pipe, leaveOpen: true);
        _writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
        return true;
    }

    private void Close()
    {
        // Only the pipe: the writer refuses to be disposed while a request is being written, and holds nothing back anyway.
        _pipe?.Dispose();
        _pipe = null;
        _reader = null;
        _writer = null;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Close(); // the semaphore is left to the GC: a request in flight may still release it
    }
}
