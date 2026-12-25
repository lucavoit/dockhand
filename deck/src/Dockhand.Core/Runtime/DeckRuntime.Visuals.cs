using System.Diagnostics;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using Dockhand.Core.Rendering.Scenes;
using Dockhand.Device;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiaSharp;

namespace Dockhand.Core.Runtime;

/// <summary>What <see cref="DeckRuntime.MeasureSpeedAsync"/> found: how often a second the deck took a new picture on every key.</summary>
public sealed record DeckSpeed(int Keys, double PicturesPerSecond, double KilobytesPerKey)
{
    /// <summary>False if page changes will show fewer pictures than planned.</summary>
    public bool IsFull => PicturesPerSecond >= 1000.0 / KeyAnimator.FrameMs;
}

/// <summary>Live states, day and night, album colours and movement (see <see cref="VisualSettings"/>).</summary>
public sealed partial class DeckRuntime
{
    private static readonly TimeSpan VisualTick = TimeSpan.FromMilliseconds(500);
    private const int CrossfadePictures = 5;

    private readonly KeyAnimator _animator;
    private readonly Timer _visualTimer;
    private bool _night = true;
    private string? _holiday; // on by date
    private PageStyle? _pageStyle;
    private (SKImage Cover, AlbumColors Colors)? _album;

    /// <summary>For tests: what Windows says about dark mode.</summary>
    internal Func<bool?> WindowsIsDark { get; set; } = ReadWindowsIsDark;

    /// <summary>For tests: the time of day.</summary>
    internal Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    private MotionSettings Motion => _profile.Visuals?.Motion ?? new MotionSettings();

    /// <summary>What the profile says the brightness should be now.</summary>
    private int PlannedBrightness => _profile.Visuals?.Theme is { TakesTurns: true } times ? _night ? times.NightBrightness : times.DayBrightness : _profile.Brightness;

    /// <summary>The last answer of <see cref="DeckStyle"/>, in one piece as several threads draw.</summary>
    private sealed record PageStyle(Profile Profile, string Page, bool Night, string? Holiday, KeyStyle? Style);

    private DeckConnection? MovingDeck() =>
        IsAsleep || IsScreensaverOn || _testing || _session is not { Connection.IsFaulted: false } session ? null : session.Connection;

    private void SendFrame(int key, byte[] jpeg)
    {
        if (_session is not { } session || key >= session.Model.DisplayKeys)
            return;
        var hash = FrameCache.Hash(jpeg);
        lock (_gate)
        {
            if (session.SentHashes.GetValueOrDefault(key) == hash)
                return;
            session.SentHashes[key] = hash;
        }
        session.Connection.QueueFrame(key, jpeg);
    }

    private void SendFace(int key, KeyFace face, byte[] jpeg)
    {
        SendFrame(key, jpeg);
        if (!face.Final || _session is not { } session)
            return;
        lock (_gate)
            session.CachedKeys.Remove(key);
        if (face.Cache)
            _cache.Save(session.Model, CurrentPage, key, jpeg);
    }

    /// <summary>Sends a key's new picture, or leaves that to the movement it is in.</summary>
    private void Present(DeckSession session, string page, int key, SKPicture picture, bool cache, string? state = null, SceneFace? scene = null)
    {
        var face = scene is null ? new KeyFace(picture, state, cache) : KeyFace.On(scene, state, cache);
        if (!_animator.Show(key, face))
            Upload(session, page, key, KeyAnimator.Draw(session.Model, face.Picture), cache);
    }

    /// <summary>The look of the current page's theme, for keys without an own style.</summary>
    private KeyStyle? DeckStyle
    {
        get
        {
            var (profile, page, night, holiday) = (_profile, _page, _night, _holiday);
            if (_pageStyle is { } known && ReferenceEquals(known.Profile, profile) && known.Page == page && known.Night == night && known.Holiday == holiday)
                return known.Style;
            var style = Themes.StyleOf(profile, page, night, holiday);
            _pageStyle = new PageStyle(profile, page, night, holiday, style);
            return style;
        }
    }

    /// <summary>
    /// How a key looks right now: the page's theme, the key's own style, the album's
    /// colours, and its states. What the user set on the key itself always wins.
    /// </summary>
    private KeyStyle? StyleOf(Slot slot, DeckAction shown, int key, int keys)
    {
        var style = Themes.ForKey(DeckStyle, slot, key, keys);
        var states = _profile.Visuals?.LiveStates == false ? [] : LiveStateAttribute.Of(shown.GetType());
        var album = slot.Style?.Background is null && style?.Scene is null && AlbumFor(shown) is { } a
            ? new AlbumKey(a.Colors, a.Cover, _profile.Visuals!.Album!.Strength, key % ColumnsOf(keys), key / ColumnsOf(keys), ColumnsOf(keys), (keys + ColumnsOf(keys) - 1) / ColumnsOf(keys)) : null;
        return states.Count == 0 && album is null ? style
            : KeyStyle.Merge(style, new KeyStyle { Album = album, Live = states.Count == 0 ? null : new LiveKey(states, slot.Live) });
    }

    private (SKImage Cover, AlbumColors Colors)? AlbumFor(DeckAction shown) => _profile.Visuals?.Album?.Keys switch
    {
        AlbumSettings.All => _album,
        AlbumSettings.Music when shown is IMusicKey => _album,
        _ => null,
    };

    /// <summary>Twice a second: is it night now, did a holiday begin or end, and did the song change?</summary>
    private void TickVisuals()
    {
        try
        {
            var visuals = _profile.Visuals;
            var night = (visuals?.Theme ?? new ThemeSettings()).NightAt(Clock(), WindowsIsDark);
            var holiday = HolidayNow(_profile);
            var themeChanged = night != _night;
            var holidayChanged = holiday != _holiday;
            var album = AlbumNow(visuals?.Album);
            var albumChanged = !ReferenceEquals(album?.Cover, _album?.Cover);
            if (!themeChanged && !albumChanged && !holidayChanged)
                return;
            _night = night;
            _holiday = holiday;
            _album = album;
            if (themeChanged)
                SetBrightness(PlannedBrightness);
            RedrawSoftly();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Changing the look failed");
        }
    }

    private string? HolidayNow(Profile profile) => Holiday.On(profile.Visuals?.Holidays, DateOnly.FromDateTime(Clock()))?.Holiday.Name;

    private void RedrawSoftly()
    {
        _animator.ChangeAll(MotionSettings.Fade, CrossfadePictures);
        lock (_groupStamps)
            _groupStamps.Clear();
        RedrawAll();
        RenderEmptyKeys();
    }

    private (SKImage Cover, AlbumColors Colors)? AlbumNow(AlbumSettings? settings)
    {
        if (settings is null or { Keys: AlbumSettings.None } || Groups is not { } data)
            return null;
        data.Prepare(GroupOptions.MediaKind);
        if (data.Track() is not { Cover: { } cover } track || (!track.Playing && settings.BackWhenPaused))
            return null;
        return ReferenceEquals(cover, _album?.Cover) ? _album : (cover, AlbumColors.From(cover));
    }

    /// <summary>Which way a page slides: to the left for a later page.</summary>
    private int DirectionTo(string page)
    {
        var pages = Pages.ToList();
        int At(string name) => pages.FindIndex(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
        return At(page) >= At(CurrentPage) ? 1 : -1;
    }

    internal static bool? ReadWindowsIsDark()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int light ? light == 0 : null;
    }

    /// <summary>
    /// Sends new pictures to every key as fast as the deck takes them for a moment, and counts. The keys show
    /// a moving bar, so the eye can judge as well: a deck may accept pictures faster than it shows them.
    /// </summary>
    public async Task<DeckSpeed?> MeasureSpeedAsync(TimeSpan? time = null)
    {
        if (_session is not { } session || _testing || LockCovers)
            return null;
        StopScreensaver(resync: false);
        if (IsAsleep)
            Wake();
        _testing = true; // what the actions draw meanwhile is dropped; Resync draws it all again
        _animator.Stop();
        try
        {
            return await DeckSpeedTest.RunAsync(session.Connection, time ?? TimeSpan.FromSeconds(3));
        }
        finally
        {
            _testing = false;
            Resync("speed check");
        }
    }
}

/// <summary>Counts how many pictures a deck takes.</summary>
public static class DeckSpeedTest
{
    private const int Steps = 12;

    public static async Task<DeckSpeed?> RunAsync(DeckConnection deck, TimeSpan time)
    {
        var keys = deck.Model.DisplayKeys;
        // Drawn before the clock starts, so that only the deck is measured.
        var frames = Enumerable.Range(0, Steps).Select(s => Enumerable.Range(0, keys).Select(k => KeyRenderer.Render(deck.Model, c => Draw(c, k, s))).ToArray()).ToArray();
        var clock = Stopwatch.StartNew();
        var rounds = 0;
        while (clock.Elapsed < time && !deck.IsFaulted)
        {
            for (var key = 0; key < keys; key++)
                deck.QueueFrame(key, frames[rounds % Steps][key]);
            while (deck.IsBusy && !deck.IsFaulted && clock.Elapsed < time * 2)
                await Task.Delay(1);
            rounds++;
        }
        return deck.IsFaulted ? null : new DeckSpeed(keys, rounds / clock.Elapsed.TotalSeconds, frames.Sum(f => f.Sum(j => j.Length)) / 1024.0 / Steps / keys);
    }

    private static void Draw(KeyCanvas canvas, int key, int step)
    {
        canvas.Surface();
        canvas.Rect(step * KeyCanvas.Size / Steps, 0, KeyCanvas.Size / Steps, KeyCanvas.Size, KeyCanvas.Mix(Theme.Accent, Theme.Error, key / 6f));
        canvas.Text($"{step + 1}", KeyCanvas.Center, 92, 56, Theme.Text, FontWeight.Bold);
    }
}
