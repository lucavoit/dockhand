using System.Runtime.Versioning;
using SkiaSharp;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Dockhand.Actions.Media;

/// <summary>Reads Windows' media sessions (GlobalSystemMediaTransportControls).</summary>
[SupportedOSPlatform("windows10.0.17763.0")]
internal sealed class WindowsMediaSource : IMediaSource
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (string Key, SKImage? Cover, int Tries)> _covers = [];
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private List<Session> _watched = [];
    private bool _disposed;

    public event Action? Changed;

    public async Task<IReadOnlyList<MediaTrack>> ReadAsync(CancellationToken ct)
    {
        if (_manager is null)
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(ct);
            _manager.SessionsChanged += OnSessionsChanged;
            Watch();
        }

        var current = _manager.GetCurrentSession()?.SourceAppUserModelId;
        var tracks = new List<MediaTrack>();
        foreach (var session in _manager.GetSessions())
        {
            try
            {
                if (await ReadAsync(session, ct) is { } track)
                    tracks.Add(track);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The app closed or is between two songs; the next event reads it again.
            }
        }
        return [.. tracks.OrderByDescending(t => t.App == current)];
    }

    public async Task<bool> SkipAsync(string app, bool next)
    {
        if (_manager?.GetSessions().FirstOrDefault(s => s.SourceAppUserModelId == app) is not { } session)
            return false;
        return next ? await session.TrySkipNextAsync() : await session.TrySkipPreviousAsync();
    }

    private async Task<MediaTrack?> ReadAsync(Session session, CancellationToken ct)
    {
        var status = session.GetPlaybackInfo().PlaybackStatus;
        if (status is Status.Closed or Status.Stopped)
            return null;
        var info = await session.TryGetMediaPropertiesAsync().AsTask(ct);
        if (string.IsNullOrWhiteSpace(info?.Title))
            return null;
        var app = session.SourceAppUserModelId ?? "";
        var time = session.GetTimelineProperties();
        var length = time.EndTime - time.StartTime;
        var position = time.Position - time.StartTime;
        // The position was true at LastUpdatedTime, which can be a few seconds ago.
        var age = DateTimeOffset.Now - time.LastUpdatedTime;
        if (status == Status.Playing && age > TimeSpan.Zero && age < TimeSpan.FromHours(12))
            position += age;
        return new MediaTrack(app, info.Title, info.Artist ?? "", status is Status.Playing or Status.Changing)
        {
            Cover = await CoverAsync(app, info, ct),
            Position = position,
            Length = length > TimeSpan.Zero ? length : TimeSpan.Zero,
        };
    }

    /// <summary>
    /// The cover, decoded once per song. Apps often announce the title before the cover, so a
    /// missing one is asked for again a few times.
    /// </summary>
    private async Task<SKImage?> CoverAsync(string app, GlobalSystemMediaTransportControlsSessionMediaProperties info, CancellationToken ct)
    {
        var key = $"{info.Title}\n{info.Artist}\n{info.AlbumTitle}";
        var known = _covers.GetValueOrDefault(app);
        var tries = known.Key == key ? known.Tries : 0;
        if (known.Key == key && (known.Cover is not null || tries >= 5))
            return known.Cover;
        SKImage? cover = null;
        if (info.Thumbnail is { } thumbnail)
        {
            try
            {
                using var stream = await thumbnail.OpenReadAsync().AsTask(ct);
                using var memory = new MemoryStream();
                await stream.AsStreamForRead().CopyToAsync(memory, ct);
                cover = CoverArt.Decode(memory.ToArray(), app);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
            }
        }
        _covers[app] = (key, cover, tries + 1);
        return cover;
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        try
        {
            Watch();
        }
        catch (Exception)
        {
            // Called by Windows: an exception must not leave this method. The slow repeat still reads.
        }
        Changed?.Invoke();
    }

    /// <summary>Listens to every current session, and stops listening to the previous ones.</summary>
    private void Watch()
    {
        lock (_gate)
        {
            foreach (var old in _watched)
                Unwatch(old);
            _watched = [];
            if (_disposed || _manager is null)
                return;
            foreach (var session in _manager.GetSessions())
            {
                session.MediaPropertiesChanged += OnMedia;
                session.PlaybackInfoChanged += OnPlayback;
                session.TimelinePropertiesChanged += OnTimeline;
                _watched.Add(session);
            }
        }
    }

    private void Unwatch(Session session)
    {
        try
        {
            session.MediaPropertiesChanged -= OnMedia;
            session.PlaybackInfoChanged -= OnPlayback;
            session.TimelinePropertiesChanged -= OnTimeline;
        }
        catch (Exception)
        {
            // The app is gone, and its events with it.
        }
    }

    private void OnMedia(Session s, MediaPropertiesChangedEventArgs e) => Changed?.Invoke();
    private void OnPlayback(Session s, PlaybackInfoChangedEventArgs e) => Changed?.Invoke();
    private void OnTimeline(Session s, TimelinePropertiesChangedEventArgs e) => Changed?.Invoke();

    public void Dispose()
    {
        lock (_gate)
            _disposed = true;
        if (_manager is not null)
        {
            _manager.SessionsChanged -= OnSessionsChanged;
            Watch(); // disposed: only stops listening
        }
        Changed = null;
    }
}
