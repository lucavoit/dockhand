using Dockhand.Core.Configuration;
using Dockhand.Device;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dockhand.Core.Runtime;

/// <summary>A live connection plus what is on its screen right now (page and per-key frame hashes).</summary>
public sealed class DeckSession(DeckConnection connection, string page, Dictionary<int, string> sentHashes)
{
    public DeckConnection Connection { get; } = connection;
    public DeviceModel Model => Connection.Model;

    /// <summary>The page whose cached frames were pushed on connect.</summary>
    public string InitialPage { get; } = page;

    /// <summary>Hash of the frame currently shown on each key, so unchanged frames are never re-sent.</summary>
    internal Dictionary<int, string> SentHashes { get; } = sentHashes;

    /// <summary>
    /// Keys still showing a frame from the cache. A placeholder never replaces one of these: the
    /// last real image stays until the live render is ready (or a service the key needs fails).
    /// </summary>
    internal HashSet<int> CachedKeys { get; } = [.. sentHashes.Keys];
}

/// <summary>
/// Finds the deck, opens it and lights it up from the frame cache in the same call, before any
/// action or service exists. Reconnects after unplugging, USB resets and failed opens (e.g. while
/// the vendor software still holds the device). Register it as the first hosted service.
/// </summary>
public sealed class DeviceWatcher : IHostedService, IDisposable
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);

    private readonly IHidDeviceSource _source;
    private readonly FrameCache _cache;
    private readonly ProfileStore _profile;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private readonly Timer _retry;
    private bool _stopped;
    private bool _waitingLogged;

    public DeviceWatcher(IHidDeviceSource source, FrameCache cache, ProfileStore profile, ILoggerFactory loggers)
    {
        _source = source;
        _cache = cache;
        _profile = profile;
        _loggers = loggers;
        _log = loggers.CreateLogger<DeviceWatcher>();
        _retry = new Timer(_ => TryConnect());
    }

    public DeckSession? Current { get; private set; }

    public event Action<DeckSession>? Connected;
    public event Action<DeckSession>? Disconnected;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _source.Changed += OnDevicesChanged;
        TryConnect();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _stopped = true;
            _source.Changed -= OnDevicesChanged;
            _retry.Change(Timeout.Infinite, Timeout.Infinite);
            Current?.Connection.Dispose();
            Current = null;
        }
        return Task.CompletedTask;
    }

    private void OnDevicesChanged(object? sender, EventArgs e) => TryConnect();

    /// <summary>
    /// Closes the deck and opens it afresh. After standby the old connection can be half dead: presses
    /// arrive, pictures are accepted but never shown, and nothing reports an error.
    /// </summary>
    /// <param name="showCached">False while something else than the keys should show (screensaver, screen off).</param>
    public void Reconnect(bool showCached = true)
    {
        DeckSession? old;
        lock (_gate)
        {
            if (_stopped)
                return;
            old = Current;
            Current = null;
            old?.Connection.Dispose(); // inside the lock: nobody may open the deck before it is closed
        }
        if (old is not null)
            Disconnected?.Invoke(old);
        TryConnect(showCached);
    }

    public void TryConnect() => TryConnect(showCached: true);

    private void TryConnect(bool showCached)
    {
        DeckSession? session = null;
        lock (_gate)
        {
            if (_stopped || Current is { Connection.IsFaulted: false })
                return;

            var profile = _profile.Current;
            var candidates = _source.Enumerate();
            var candidate = profile.Model is { } forced
                ? candidates.FirstOrDefault(c => string.Equals(c.Model.Id, forced, StringComparison.OrdinalIgnoreCase))
                : candidates.FirstOrDefault();
            if (candidate is null)
            {
                if (candidates.Count > 0)
                    _log.LogWarning("Found {Count} deck(s) but none matches the profile's model '{Model}'", candidates.Count, profile.Model);
                else if (!_waitingLogged)
                    _log.LogInformation("No deck connected; waiting for one to be plugged in");
                _waitingLogged = true;
                return; // wait for a Changed event
            }

            try
            {
                var stream = _source.Open(candidate);
                var connection = new DeckConnection(stream, candidate, _loggers.CreateLogger<DeckConnection>());
                // Instant-on: whatever the keys showed last time, before anything else loads.
                var page = _cache.LoadLastPage(candidate.Model) is { } last && profile.Pages.ContainsKey(last) ? last : profile.FirstPage;
                var hashes = new Dictionary<int, string>();
                var frames = showCached ? _cache.Load(candidate.Model, page) : new Dictionary<int, byte[]>();
                foreach (var (key, jpeg) in frames)
                    hashes[key] = FrameCache.Hash(jpeg);

                // Listen before starting: a deck that isn't ready yet (just woken) can fail on the first write.
                session = new DeckSession(connection, page, hashes);
                var opened = session;
                connection.Faulted += _ => OnFaulted(opened);
                Current = session;
                connection.Start(profile.Brightness);
                foreach (var (key, jpeg) in frames)
                    connection.QueueFrame(key, jpeg);
                _waitingLogged = false;
                _log.LogInformation("Connected to {Model}, pushed {Frames} cached frame(s) for page '{Page}'", candidate.Model, hashes.Count, page);
            }
            catch (Exception ex)
            {
                _log.LogWarning("Could not open {Model}: {Message}. Is the Stream Dock software still running? Retrying in {Seconds}s.",
                    candidate.Model.Name, ex.Message, RetryInterval.TotalSeconds);
                _retry.Change(RetryInterval, Timeout.InfiniteTimeSpan);
                return;
            }
        }
        Connected?.Invoke(session);
    }

    private void OnFaulted(DeckSession session)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(Current, session))
                return;
            Current = null;
        }
        session.Connection.Dispose();
        Disconnected?.Invoke(session);
        _retry.Change(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan); // a USB reset re-enumerates quickly
    }

    public void Dispose() => _retry.Dispose();
}
