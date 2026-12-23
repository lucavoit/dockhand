using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dockhand.Device;

/// <summary>
/// One open device. Owns a reader thread (blocking HID reads, no polling), a writer thread that
/// drains commands and coalesced key frames, and the keep-alive timer.
/// </summary>
public sealed class DeckConnection : IDisposable
{
    public static readonly TimeSpan DefaultKeepAliveInterval = TimeSpan.FromSeconds(15); // as opendeck-akp03

    private readonly IHidStream _stream;
    private readonly ILogger _log;
    private readonly TimeSpan _keepAliveInterval;
    private readonly object _gate = new();
    private readonly Queue<byte[]> _commands = new();
    private readonly Dictionary<int, byte[]> _pendingFrames = new();
    private readonly SemaphoreSlim _work = new(0);
    private readonly CancellationTokenSource _cts = new();
    private Thread? _reader;
    private Thread? _writer;
    private Timer? _keepAlive;
    private long _lastKeepAliveTicks;
    private int _faulted;
    private bool _writing;

    public DeckConnection(IHidStream stream, HidCandidate candidate, ILogger? log = null, TimeSpan? keepAliveInterval = null)
    {
        _stream = stream;
        Candidate = candidate;
        _log = log ?? NullLogger.Instance;
        _keepAliveInterval = keepAliveInterval ?? DefaultKeepAliveInterval;
    }

    public HidCandidate Candidate { get; }
    public DeviceModel Model => Candidate.Model;

    /// <summary>Raised on the reader thread for every decoded input.</summary>
    public event Action<InputEvent>? Input;

    /// <summary>Raised once when a read or write fails (unplugged, USB reset). The connection is dead afterwards.</summary>
    public event Action<Exception>? Faulted;

    /// <summary>
    /// Raised when the keep-alive timer fires much later than scheduled, which means the PC slept.
    /// The connection is often half dead by then, so the runtime opens the device afresh.
    /// </summary>
    public event Action? Resumed;

    public bool IsFaulted => Volatile.Read(ref _faulted) != 0;

    /// <summary>Sends DIS + brightness and starts the threads. Queue frames right after to light the keys.</summary>
    public void Start(int brightness)
    {
        Enqueue(Protocol.Initialize(Model.PacketSize));
        Enqueue(Protocol.Brightness(Model.PacketSize, brightness));

        _writer = new Thread(WriterLoop) { IsBackground = true, Name = "deck-writer", Priority = ThreadPriority.AboveNormal };
        _reader = new Thread(ReaderLoop) { IsBackground = true, Name = "deck-reader", Priority = ThreadPriority.AboveNormal };
        _writer.Start();
        _reader.Start();

        _lastKeepAliveTicks = Environment.TickCount64;
        _keepAlive = new Timer(_ => KeepAliveTick(), null, _keepAliveInterval, _keepAliveInterval);
    }

    public void SetBrightness(int percent) => Enqueue(Protocol.Brightness(Model.PacketSize, percent));

    public void Sleep() => Enqueue(Protocol.Sleep(Model.PacketSize));

    /// <summary>Wakes the screen again after <see cref="Sleep"/> or a resume.</summary>
    public void Wake(int brightness)
    {
        Enqueue(Protocol.Initialize(Model.PacketSize));
        Enqueue(Protocol.Brightness(Model.PacketSize, brightness));
    }

    /// <summary>Clears every key (CLE FF + STP).</summary>
    public void ClearAll()
    {
        lock (_gate)
        {
            _pendingFrames.Clear();
            _commands.Enqueue(Protocol.ClearKey(Model.PacketSize, null));
            _commands.Enqueue(Protocol.Flush(Model.PacketSize));
        }
        _work.Release();
    }

    /// <summary>
    /// Queues a device-ready JPEG for a key. A newer frame for the same key replaces an older one
    /// that has not been sent yet, so fast-changing keys never build a backlog.
    /// </summary>
    public void QueueFrame(int keyIndex, byte[] jpeg)
    {
        if ((uint)keyIndex >= (uint)Model.DisplayKeys)
            throw new ArgumentOutOfRangeException(nameof(keyIndex));
        lock (_gate)
            _pendingFrames[keyIndex] = jpeg;
        _work.Release();
    }

    /// <summary>True while key pictures wait to be sent or are being sent.</summary>
    public bool IsBusy
    {
        get
        {
            lock (_gate)
                return _writing || _pendingFrames.Count > 0;
        }
    }

    /// <summary>Uploads a boot logo (320×240 JPEG, already rotated for the model).</summary>
    public void SetBootLogo(byte[] jpeg)
    {
        lock (_gate)
        {
            _commands.Enqueue(Protocol.LogoAnnounce(Model.PacketSize, jpeg.Length));
            foreach (var report in Protocol.DataReports(Model.PacketSize, jpeg))
                _commands.Enqueue(report);
        }
        _work.Release();
    }

    private void Enqueue(byte[] report)
    {
        lock (_gate)
            _commands.Enqueue(report);
        _work.Release();
    }

    private void WriterLoop()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                _work.Wait(_cts.Token);

                List<byte[]> commands;
                List<KeyValuePair<int, byte[]>> frames;
                lock (_gate)
                {
                    commands = [.. _commands];
                    _commands.Clear();
                    frames = [.. _pendingFrames];
                    _pendingFrames.Clear();
                    _writing = frames.Count > 0;
                }

                foreach (var report in commands)
                    _stream.Write(report);

                if (frames.Count == 0)
                    continue;

                foreach (var (key, jpeg) in frames)
                {
                    _stream.Write(Protocol.ImageAnnounce(Model.PacketSize, key, jpeg.Length));
                    foreach (var report in Protocol.DataReports(Model.PacketSize, jpeg))
                        _stream.Write(report);
                }
                _stream.Write(Protocol.Flush(Model.PacketSize));
                lock (_gate)
                    _writing = false;
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Fault(ex);
        }
    }

    private void ReaderLoop()
    {
        var buffer = new byte[Model.PacketSize + 1];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var length = _stream.Read(buffer);
                if (length <= 0)
                    continue;
                if (Protocol.ParseInput(buffer.AsSpan(0, length), Model) is { } input)
                {
                    try { Input?.Invoke(input); }
                    catch (Exception ex) { _log.LogError(ex, "Input handler failed for {Input}", input); }
                }
            }
        }
        catch (Exception ex) when (!_cts.IsCancellationRequested)
        {
            Fault(ex);
        }
        catch
        {
            // disposing: the read was interrupted on purpose
        }
    }

    private void KeepAliveTick()
    {
        var now = Environment.TickCount64;
        var elapsed = TimeSpan.FromMilliseconds(now - Interlocked.Exchange(ref _lastKeepAliveTicks, now));
        Enqueue(Protocol.KeepAlive(Model.PacketSize));
        if (elapsed > _keepAliveInterval * 3)
        {
            _log.LogInformation("Keep-alive was {Elapsed:g} late; assuming the PC slept", elapsed);
            Resumed?.Invoke();
        }
    }

    private void Fault(Exception ex)
    {
        if (Interlocked.Exchange(ref _faulted, 1) != 0)
            return;
        _log.LogWarning(ex, "Lost connection to {Model}", Model.Name);
        _cts.Cancel();
        Faulted?.Invoke(ex);
    }

    public void Dispose()
    {
        _keepAlive?.Dispose();
        if (!IsFaulted)
        {
            // best effort clean shutdown so the device shows its own idle screen
            try
            {
                _cts.Cancel();
                _writer?.Join(TimeSpan.FromSeconds(1));
                _stream.Write(Protocol.Disconnect(Model.PacketSize));
                _stream.Write(Protocol.Sleep(Model.PacketSize));
            }
            catch
            {
            }
        }
        _cts.Cancel();
        _stream.Dispose(); // unblocks the reader
        _reader?.Join(TimeSpan.FromSeconds(1));
        _cts.Dispose();
    }
}
