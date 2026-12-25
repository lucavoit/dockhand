using System.Diagnostics;
using Dockhand.Core.Rendering;
using Dockhand.Core.Rendering.Scenes;
using Dockhand.Device;
using SkiaSharp;

namespace Dockhand.Core.Runtime;

/// <summary>A key's picture at rest. <paramref name="Final"/> is false for one from the last visit that a live one should replace.</summary>
internal sealed record KeyFace(SKPicture Picture, string? State = null, bool Cache = false, bool Final = true)
{
    /// <summary>In a holiday theme: the key over its piece of the scene, which goes on moving while the key rests.</summary>
    public SceneFace? Scene { get; init; }

    public static KeyFace On(SceneFace scene, string? state, bool cache) => new(scene.At(SceneFace.Now), state, cache) { Scene = scene };
}

/// <summary>
/// Moves key pictures: a pressed key, a page change, a key that changes state. It always ends on the newest
/// picture of each key, and never queues more than the deck has taken: a movement lasts as long on a slow
/// deck, with fewer pictures. Between movements it keeps the scene of a holiday theme going. Its lock is taken before the runtime's, never the other way round.
/// </summary>
internal sealed class KeyAnimator : IDisposable
{
    public const int FrameMs = AnimatedImage.MinFrameMs;
    public const int PressPictures = 5;

    /// <summary>Time between two pictures of a scene: calmer than a movement, as it never ends.</summary>
    public const int SceneMs = 125;

    /// <summary>How often to look whether something passes by, while nothing else moves.</summary>
    private const int LookMs = 500;

    /// <summary>A page change starts when all its keys are drawn, or after this long.</summary>
    private const int PatienceMs = 150;

    private readonly object _gate = new();
    private readonly Func<DeckConnection?> _deck;
    private readonly Action<int, byte[]> _frame;
    private readonly Action<int, KeyFace, byte[]> _rest;
    private readonly Timer _timer;
    private readonly Dictionary<int, KeyFace> _faces = new();
    private readonly Dictionary<int, Move> _moves = new();
    private readonly Dictionary<int, long> _pokes = new();
    private Change? _change;
    private int _period; // 0 = the timer rests
    private long _sceneDrawn;
    private double _now;
    private readonly Dictionary<int, SKPicture> _moment = new();

    /// <summary>One key: pressed (<see cref="From"/> is null) or changing from another picture.</summary>
    private sealed record Move(string Kind, SKPicture? From, long Start);

    private sealed class Change(string kind, int pictures, int direction, Dictionary<int, SKPicture> before)
    {
        public string Kind => kind;
        public int Pictures => pictures;
        public int Direction => direction;
        public Dictionary<int, SKPicture> Before => before;
        public HashSet<int> Drawn { get; } = [];
        public long Asked { get; } = Stopwatch.GetTimestamp();
        public long? Start { get; set; }
    }

    /// <param name="deck">The deck to move keys on, or null while nothing may move (asleep, screensaver, none connected).</param>
    /// <param name="frame">Takes a picture on the way.</param>
    /// <param name="rest">Takes the picture a key ends on.</param>
    public KeyAnimator(Func<DeckConnection?> deck, Action<int, byte[]> frame, Action<int, KeyFace, byte[]> rest)
    {
        _deck = deck;
        _frame = frame;
        _rest = rest;
        _timer = new Timer(_ => Tick());
    }

    /// <summary>Remembers a key's newest picture. True if a movement will bring it to the deck; false if the caller should.</summary>
    public bool Show(int key, KeyFace face)
    {
        lock (_gate)
        {
            var before = _faces.GetValueOrDefault(key);
            _faces[key] = face;
            if (_change is { } change)
            {
                change.Drawn.Add(key);
                return true;
            }
            if (_moves.ContainsKey(key))
                return true;
            if (face.Scene is { Reacts: true })
                Run();
            if (_pokes.ContainsKey(key) && face.Scene is not null)
                return _deck() is not null;
            if (before?.State is null || face.State is null || before.State == face.State || _deck() is null)
                return false;
            Begin(key, new Move("fade", Still(before), Stopwatch.GetTimestamp()));
            return true;
        }
    }

    public void Press(int key, string kind)
    {
        lock (_gate)
        {
            if (_change is not null || !_faces.ContainsKey(key) || _deck() is null)
                return;
            if (_faces[key].Scene is { Reacts: true })
            {
                _pokes[key] = Stopwatch.GetTimestamp();
                Run();
                return;
            }
            Begin(key, new Move(kind, null, Stopwatch.GetTimestamp()));
        }
    }

    /// <summary>Call before the keys of the new page are drawn. Everything shown from now on belongs to it.</summary>
    public void ChangeAll(string kind, int pictures, int direction = 1)
    {
        lock (_gate)
        {
            if (_deck() is null || _faces.Count == 0)
                return;
            _moves.Clear();
            _pokes.Clear();
            _change = new Change(kind, pictures, direction, _faces.ToDictionary(f => f.Key, f => Still(f.Value)));
            Run();
        }
    }

    /// <summary>Stops everything where it is; no picture is sent after this returns. The caller draws the keys afresh.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _moves.Clear();
            _pokes.Clear();
            _change = null;
            Pause();
        }
    }

    private void Begin(int key, Move move)
    {
        _moves[key] = move;
        Run();
    }

    private void Run()
    {
        if (_period == FrameMs)
            return;
        _period = FrameMs;
        _timer.Change(0, FrameMs);
    }

    /// <summary>Slows down to what is left to do.</summary>
    private void Calm()
    {
        var scenes = _faces.Values.Where(f => f.Scene is { Reacts: true }).Select(f => f.Scene!.Key).ToList();
        if (_change is not null || _moves.Count > 0 || _pokes.Count > 0)
            Run();
        else if (scenes.Count == 0)
            Pause();
        else if ((scenes.Exists(s => s.Moves(SceneFace.Now)) ? SceneMs : LookMs) is var wanted && wanted != _period)
        {
            _period = wanted;
            _timer.Change(wanted, wanted);
        }
    }

    /// <summary>A key as it looks at this moment. Within one round of pictures it is drawn once.</summary>
    private SKPicture Still(KeyFace face) => face.Scene?.At(SceneFace.Now) ?? face.Picture;

    private SKPicture? Moment(int key)
    {
        if (_faces.GetValueOrDefault(key) is not { } face)
            return null;
        if (face.Scene is not { } scene)
            return face.Picture;
        if (!_moment.TryGetValue(key, out var picture))
            _moment[key] = picture = scene.At(_now);
        return picture;
    }

    private void Pause()
    {
        _period = 0;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
    }

    private static float Progress(long start, int pictures) =>
        Math.Min(1, (float)(Stopwatch.GetElapsedTime(start).TotalMilliseconds / (pictures * FrameMs)));

    private void Tick()
    {
        if (!Monitor.TryEnter(_gate))
            return; // the last tick still draws
        try
        {
            if (_period == 0)
                return;
            if (_deck() is not { } deck)
            {
                Stop();
                return;
            }
            if (deck.IsBusy)
                return; // it hasn't taken the last pictures yet: skip one, so all keys stay in step
            _now = SceneFace.Now;
            _moment.Clear();
            if (_change is { } change)
                Draw(deck.Model, change);
            else
            {
                foreach (var (key, move) in _moves.ToList())
                    Draw(deck.Model, key, move);
                DrawScenes(deck.Model);
            }
            _moment.Clear();
            Calm();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            Monitor.Exit(_gate);
        }
    }

    private void DrawScenes(DeviceModel model)
    {
        var due = Stopwatch.GetElapsedTime(_sceneDrawn).TotalMilliseconds > SceneMs - FrameMs / 2.0;
        if (due)
            _sceneDrawn = Stopwatch.GetTimestamp();
        foreach (var (key, face) in _faces)
        {
            if (face.Scene is not { Reacts: true } scene || key >= model.DisplayKeys || _moves.ContainsKey(key))
                continue;
            var poke = -1.0;
            if (_pokes.TryGetValue(key, out var start) && (poke = Stopwatch.GetElapsedTime(start).TotalSeconds / SceneFace.PokeSeconds) >= 1)
            {
                _pokes.Remove(key);
                poke = -1;
            }
            else if (poke < 0 && !(due && scene.Key.Moves(_now)))
            {
                continue;
            }
            _frame(key, KeyRenderer.Render(model, c => scene.Draw(c.Canvas, _now, poke)));
        }
    }

    private void Draw(DeviceModel model, Change change)
    {
        var keys = model.DisplayKeys;
        if (change.Start is null)
        {
            if (change.Drawn.Count < keys && Stopwatch.GetElapsedTime(change.Asked).TotalMilliseconds < PatienceMs)
                return;
            change.Start = Stopwatch.GetTimestamp();
            return;
        }
        var p = Progress(change.Start.Value, change.Pictures);
        if (p >= 1)
        {
            _change = null;
            for (var key = 0; key < keys; key++)
                Rest(model, key);
            return;
        }
        SKPicture? After(int k) => change.Drawn.Contains(k) ? Moment(k) : change.Before.GetValueOrDefault(k);
        for (var key = 0; key < keys; key++)
        {
            var k = key;
            _frame(k, KeyRenderer.Render(model, c => KeyMotion.Change(c.Canvas, change.Kind, change.Before.GetValueOrDefault, After, p, k, DeckRuntime.ColumnsOf(keys), keys, change.Direction)));
        }
    }

    private void Draw(DeviceModel model, int key, Move move)
    {
        var p = Progress(move.Start, PressPictures);
        if (p >= 1)
        {
            _moves.Remove(key);
            Rest(model, key);
            return;
        }
        var now = Moment(key)!;
        _frame(key, KeyRenderer.Render(model, c =>
        {
            if (move.From is { } from)
                KeyMotion.Change(c.Canvas, move.Kind, _ => from, _ => now, p, 0, 1, 1, 1);
            else
                KeyMotion.Press(c.Canvas, move.Kind, now, p);
        }));
    }

    private void Rest(DeviceModel model, int key)
    {
        if (_faces.GetValueOrDefault(key) is { } face)
            _rest(key, face, Draw(model, Moment(key)!));
    }

    public static byte[] Draw(DeviceModel model, SKPicture picture) => KeyRenderer.Render(model, c => c.Canvas.DrawPicture(picture));

    public void Dispose() => _timer.Dispose();
}
