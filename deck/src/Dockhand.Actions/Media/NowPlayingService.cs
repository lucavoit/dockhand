using System.Diagnostics;
using Dockhand.Core.Services;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Dockhand.Actions.Media;

/// <summary>What one app is playing (or has paused).</summary>
public sealed record MediaTrack(string App, string Title, string Artist, bool Playing)
{
    public SKImage? Cover { get; init; }

    /// <summary>Position at <see cref="ReadAt"/>; the key counts on from there by itself.</summary>
    public TimeSpan Position { get; init; }

    /// <summary>Zero when the app doesn't report it (many websites, live streams).</summary>
    public TimeSpan Length { get; init; }

    /// <summary>A <see cref="Stopwatch"/> timestamp.</summary>
    public long ReadAt { get; init; } = Stopwatch.GetTimestamp();

    public TimeSpan PositionNow
    {
        get
        {
            var now = Playing ? Position + Stopwatch.GetElapsedTime(ReadAt) : Position;
            return now > Length ? Length : now < TimeSpan.Zero ? TimeSpan.Zero : now;
        }
    }

    /// <summary>0–1, or null without a length.</summary>
    public float? Progress => Length > TimeSpan.Zero ? (float)(PositionNow / Length) : null;
}

/// <summary>Where the tracks come from: Windows, or a stand-in in tests.</summary>
public interface IMediaSource : IDisposable
{
    /// <summary>Raised on any thread when something changed and <see cref="ReadAsync"/> is worth calling.</summary>
    event Action? Changed;

    /// <summary>All apps with something loaded, the one Windows considers current first.</summary>
    Task<IReadOnlyList<MediaTrack>> ReadAsync(CancellationToken ct);

    /// <summary>Asks an app for the next or previous song. False if it can't be asked this way.</summary>
    Task<bool> SkipAsync(string app, bool next) => Task.FromResult(false);
}

/// <summary>
/// Knows what is playing, from the same Windows interface as the media flyout: Spotify, browsers,
/// VLC and others report there, so no account or API key is needed.
/// Starts with the first now playing key, so nothing is loaded on decks without one.
/// </summary>
public sealed class NowPlayingService : DeckService
{
    private readonly Func<IMediaSource?> _connect;
    private readonly SemaphoreSlim _reading = new(1, 1);
    private IMediaSource? _source;
    private int _pending;

    [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
    public NowPlayingService() : this(Windows) { }

    public NowPlayingService(Func<IMediaSource?> connect) => _connect = connect;

    private static IMediaSource? Windows() =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) ? new WindowsMediaSource() : null;

    public override bool StartOnFirstUse => true;

    public IReadOnlyList<MediaTrack> Tracks { get; private set; } = [];

    /// <summary>
    /// The track to show for an app (any of its names, e.g. "spotify"), or for any app when null: a playing one first,
    /// then a paused one.
    /// </summary>
    public MediaTrack? Find(IReadOnlyList<string>? apps)
    {
        var tracks = Tracks.Where(t => apps is null || apps.Any(a => t.App.Contains(a, StringComparison.OrdinalIgnoreCase))).ToList();
        return tracks.Find(t => t.Playing) ?? tracks.FirstOrDefault();
    }

    /// <summary>
    /// Next or previous song in the app that <see cref="Find"/> shows. Asks that app, so another
    /// player doesn't react; false if it doesn't take the request.
    /// </summary>
    public async Task<bool> SkipAsync(bool next)
    {
        if (_source is not { } source || Find(null) is not { } track)
            return false;
        try
        {
            return await source.SkipAsync(track.App, next);
        }
        catch (Exception ex)
        {
            Log.LogInformation("{App} can't skip: {Message}", track.App, ex.Message);
            return false;
        }
    }

    protected override Task StartAsync(CancellationToken cancellationToken)
    {
        // Ready at once: a key must open its app even when Windows has no media information.
        Ready();
        // Changes arrive as events. The slow repeat catches a missed one, and a failed first connection.
        Every(TimeSpan.FromSeconds(20), RefreshAsync, runNow: true);
        return Task.CompletedTask;
    }

    protected override Task StopAsync()
    {
        _source?.Dispose();
        _source = null;
        return Task.CompletedTask;
    }

    private void OnSourceChanged()
    {
        // One song change raises several events in a row; read once shortly after the first.
        if (Interlocked.Exchange(ref _pending, 1) == 1)
            return;
        var stopping = Stopping;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(120, stopping);
                Interlocked.Exchange(ref _pending, 0);
                await RefreshAsync(stopping);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Exchange(ref _pending, 0);
            }
        }, CancellationToken.None);
    }

    internal async Task RefreshAsync(CancellationToken ct)
    {
        await _reading.WaitAsync(ct);
        try
        {
            if (_source is null)
            {
                _source = _connect();
                if (_source is null)
                    return;
                _source.Changed += OnSourceChanged;
            }
            Tracks = await _source.ReadAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Not a reason to mark the key as broken: it shows the logo and still opens the app.
            Log.LogWarning("Can't read what is playing: {Message}", ex.Message);
            Tracks = [];
        }
        finally
        {
            _reading.Release();
        }
        NotifyChanged();
    }
}
