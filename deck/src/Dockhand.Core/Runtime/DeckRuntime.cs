using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Popups;
using Dockhand.Core.Rendering;
using Dockhand.Core.Rendering.Scenes;
using Dockhand.Core.Services;
using Dockhand.Device;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Dockhand.Core.Runtime;

/// <summary>
/// The router: binds the current page's actions to controls, delivers input, renders keys and
/// uploads only frames that changed. Also implements page switching, brightness and sleep.
/// </summary>
public sealed partial class DeckRuntime : IHostedService, IDeckController, IDeckPages, IDisposable
{
    private static readonly TimeSpan PressWaitLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan FlashDuration = TimeSpan.FromMilliseconds(600);
    private const int KeysWithoutModel = 6;

    private readonly DeviceWatcher _watcher;
    private readonly ProfileStore _profiles;
    private readonly ActionRegistry _registry;
    private readonly ServiceSupervisor _supervisor;
    private readonly FrameCache _cache;
    private readonly IServiceProvider _provider;
    private readonly ILoggerFactory _loggers;
    private readonly PopupMenus? _popups;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private readonly Dictionary<Control, Binding> _bindings = new();
    private readonly Stack<string> _history = new();
    private readonly Timer _idleTimer;
    private Profile _profile;
    private DeckSession? _session;
    private string _page;
    private long _lastInputTicks = Environment.TickCount64;
    private readonly Dictionary<int, byte[]?> _previews = new();
    private long _version;
    private long _previewLeaseUntil;
    private static readonly TimeSpan PreviewLease = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan IdleCheck = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan GroupTick = TimeSpan.FromMilliseconds(200); // a GIF in a group moves at up to 5 frames a second
    private readonly object _saverGate = new();
    private readonly Stopwatch _saverClock = new();
    private Timer? _saverTimer;
    private volatile bool _locked;
    private bool _sleptWhileLocked;
    private readonly Timer _resumeTimer;
    private volatile bool _resuming;
    private string? _frontApp;
    private string? _autoPage;   // the page shown because of the app in front
    private string? _returnPage; // the page before that
    private readonly Timer _groupTimer;
    private readonly Dictionary<string, string> _groupStamps = new();
    private IGroupData? _groupData;
    private readonly object _pressGate = new();
    private readonly PressSorter<Binding> _presses = new();
    private readonly Timer _pressTimer;
    private const long HoldShownAfterMs = 140; // a normal press never shows the frame
    private static readonly TimeSpan HoldFrame = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan RanDuration = TimeSpan.FromSeconds(1);

    public DeckRuntime(DeviceWatcher watcher, ProfileStore profiles, ActionRegistry registry, ServiceSupervisor supervisor,
        FrameCache cache, IServiceProvider provider, ILoggerFactory loggers, PressStats? stats = null, PopupMenus? popups = null)
    {
        _popups = popups;
        Stats = stats ?? new PressStats(null);
        _watcher = watcher;
        _profiles = profiles;
        _registry = registry;
        _supervisor = supervisor;
        _cache = cache;
        _provider = provider;
        _loggers = loggers;
        _log = loggers.CreateLogger<DeckRuntime>();
        _profile = profiles.Current;
        _page = _profile.FirstPage;
        _idleTimer = new Timer(_ => CheckIdle(), null, IdleCheck, IdleCheck);
        _resumeTimer = new Timer(_ => ReconnectDeck());
        _groupTimer = new Timer(_ => TickGroups(), null, GroupTick, GroupTick);
        _animator = new KeyAnimator(MovingDeck, SendFrame, SendFace);
        _visualTimer = new Timer(_ => TickVisuals());
        _pressTimer = new Timer(_ => TickPresses());
    }

    public string CurrentPage { get { lock (_gate) return _page; } }

    /// <summary>Press counts per key, for finding keys that are never used.</summary>
    public PressStats Stats { get; }
    public IReadOnlyList<string> Pages => [.. _profile.Pages.Where(p => p.Value.Pad is null).Select(p => p.Key)];
    public Page? FindPage(string name) => _profile.Pages.GetValueOrDefault(name) is { Pad: null } page ? page : null;
    public int Brightness { get; private set; }
    public bool IsAsleep { get; private set; }

    /// <summary>True while the screensaver covers the keys; the next input only ends it.</summary>
    public bool IsScreensaverOn { get; private set; }

    /// <summary>The connected model, or null while no deck is plugged in (the virtual deck still runs).</summary>
    public DeviceModel? Model => _session?.Model;

    /// <summary>Raised when the page, device, brightness or sleep state changes (tray, editor).</summary>
    public event Action? StateChanged;

    private void Changed()
    {
        Interlocked.Increment(ref _version);
        StateChanged?.Invoke();
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _night = (_profile.Visuals?.Theme ?? new ThemeSettings()).NightAt(Clock(), WindowsIsDark);
        _holiday = HolidayNow(_profile);
        Brightness = PlannedBrightness;
        _visualTimer.Change(VisualTick, VisualTick);
        _watcher.Connected += OnConnected;
        _watcher.Disconnected += OnDisconnected;
        _profiles.Changed += OnProfileChanged;
        _registry.Changed += OnRegistryChanged;
        foreach (var service in _supervisor.Services)
            service.StateChanged += OnServiceStateChanged;

        SyncPads();
        if (_watcher.Current is { } session)
            OnConnected(session);
        else
            ShowPage(_page, pushCached: false);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _watcher.Connected -= OnConnected;
        _watcher.Disconnected -= OnDisconnected;
        _profiles.Changed -= OnProfileChanged;
        _registry.Changed -= OnRegistryChanged;
        foreach (var service in _supervisor.Services)
            service.StateChanged -= OnServiceStateChanged;
        _resumeTimer.Change(Timeout.Infinite, Timeout.Infinite);
        _visualTimer.Change(Timeout.Infinite, Timeout.Infinite);
        _animator.Stop();
        _popups?.Cancel();
        List<Binding> bindings;
        lock (_gate)
        {
            bindings = [.. _bindings.Values];
            _bindings.Clear();
        }
        await Task.WhenAll(bindings.Select(b => b.DisappearAsync())).WaitAsync(cancellationToken);
        Stats.Save();
    }

    // ---- device ----

    private void OnConnected(DeckSession session)
    {
        var knobs = new KnobFilter();
        session.Connection.Input += input =>
        {
            if (knobs.Accept(input, Environment.TickCount64))
                OnInput(input, releases: session.Model.SupportsKeyUp);
            else
                _log.LogInformation("Ignored {Control} {Kind}: too close to the last press", input.Control, input.Kind);
        };
        session.Connection.Resumed += OnPcResumed;
        bool stayOff;
        lock (_gate)
        {
            stayOff = _resuming && IsAsleep; // same deck, reopened: a screen that was off stays off
            _resuming = false;
            _session = session;
            IsAsleep = stayOff;
            IsScreensaverOn = false;
            if (_page != session.InitialPage && _profile.Pages.ContainsKey(session.InitialPage) && _bindings.Count == 0)
                _page = session.InitialPage;
        }
        if (Brightness != _profile.Brightness)
            session.Connection.SetBrightness(Brightness);
        CoverWhileLocked(); // first, so the keys never show in between
        // Cached frames were pushed by the watcher already. Actions that run keep running (timers, toggles).
        ShowPage(_page, pushCached: false, onlyChanged: true);
        RedrawAll();
        if (stayOff)
            session.Connection.Sleep();
        Changed();
        if (session.Connection.IsFaulted)
            OnDisconnected(session); // failed while this ran, so its own event came too early
    }

    private void OnDisconnected(DeckSession session)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_session, session))
                _session = null;
        }
        _animator.Stop();
        _popups?.Cancel(); // nobody can turn its knob any more
        Changed();
    }

    /// <summary>How long to wait after the PC or its display woke, so several signals cause one reconnect.</summary>
    internal TimeSpan ResumeDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Called when the PC or its display wakes. Sending the pictures again is not enough after standby
    /// (see <see cref="DeviceWatcher.Reconnect"/>), so the deck is opened afresh.
    /// </summary>
    public void OnPcResumed()
    {
        Interlocked.Exchange(ref _lastInputTicks, Environment.TickCount64); // the time asleep was not idle time
        _resumeTimer.Change(ResumeDelay, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Opens the deck afresh and draws everything again.</summary>
    public void ReconnectDeck()
    {
        _log.LogInformation("Reopening the deck");
        try
        {
            _resuming = true;
            _watcher.Reconnect(showCached: !IsAsleep && !IsScreensaverOn);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Reopening the deck failed");
        }
    }

    /// <summary>Re-sends everything (after the screensaver, or when the screen was woken).</summary>
    private void Resync(string reason)
    {
        var session = _session;
        if (session is null)
            return;
        _log.LogInformation("Re-syncing deck ({Reason})", reason);
        session.Connection.Wake(Brightness);
        lock (_gate)
        {
            session.SentHashes.Clear();
            session.CachedKeys.Clear();
        }
        foreach (var binding in SnapshotBindings())
            binding.RequestRedraw();
        RenderEmptyKeys();
        RenderScreensaver(); // does nothing unless it is on
    }

    /// <summary>Asks every action to draw again; only images that changed are uploaded.</summary>
    public void RedrawAll()
    {
        foreach (var binding in SnapshotBindings())
            binding.RequestRedraw();
    }

    // ---- profile & pages ----

    /// <summary>An app declared or dropped actions: keys that were unknown (or are now) are created again.</summary>
    private void OnRegistryChanged() => ShowPage(CurrentPage, pushCached: false, onlyChanged: true);

    /// <summary>True if a key's action was created without knowing the action (or an app's action that is gone since).</summary>
    private bool IsStale(Binding? existing, Slot? slot) =>
        existing is not null && slot is not null
        && (existing.Action is MissingAction ? _registry.Find(slot.Action) is not null
            : existing.Action is Connect.ExternalAction && _registry.Find(slot.Action) is null);

    private void OnProfileChanged(Profile profile)
    {
        var covered = IsScreensaverOn;
        StopScreensaver(resync: false);
        bool styleChanged;
        lock (_gate)
        {
            styleChanged = Themes.KeyOf(_profile) != Themes.KeyOf(profile)
                || (_profile.Visuals?.LiveStates ?? true) != (profile.Visuals?.LiveStates ?? true)
                || _profile.Visuals?.Album?.Keys != profile.Visuals?.Album?.Keys || _profile.Visuals?.Album?.Strength != profile.Visuals?.Album?.Strength;
            _profile = profile;
        }
        TickVisuals(); // it may be night now
        if (PlannedBrightness != Brightness)
            SetBrightness(PlannedBrightness);
        SyncPads();
        var page = profile.Pages.ContainsKey(CurrentPage) ? CurrentPage : profile.FirstPage;
        ShowPage(page, pushCached: false, onlyChanged: page == CurrentPage);
        if (styleChanged)
            RedrawSoftly();
        CoverWhileLocked();
        if (covered)
            StartScreensaver(); // so that the editor can change it while it shows
    }

    public void GoToPage(string page)
    {
        if (_profile.Pages.GetValueOrDefault(page) is not { Pad: null })
        {
            _log.LogWarning("No page named '{Page}'", page);
            return;
        }
        lock (_gate)
        {
            if (_page == page)
                return;
            _history.Push(_page);
        }
        ShowPage(page, pushCached: true);
    }

    /// <summary>
    /// Called when another program comes to the front: shows the page that belongs to it, or goes
    /// back to the page from before once a program without one is in front. A page picked by hand
    /// stays until the next program with a page.
    /// </summary>
    public void SetFrontApp(string? program)
    {
        if (string.IsNullOrWhiteSpace(program) || _locked)
            return;
        string show;
        lock (_gate)
        {
            var app = AppKey(program);
            if (app == _frontApp)
                return;
            _frontApp = app;
            var match = _profile.Pages.FirstOrDefault(p => p.Value.Pad is null && p.Value.Apps?.Any(a => AppKey(a) == app) == true).Key;
            var onAutoPage = _autoPage is not null && string.Equals(_page, _autoPage, StringComparison.OrdinalIgnoreCase);
            if (match is not null)
            {
                if (string.Equals(match, _page, StringComparison.OrdinalIgnoreCase))
                    return;
                if (!onAutoPage)
                    _returnPage = _page;
                _autoPage = show = match;
            }
            else
            {
                _autoPage = null;
                if (!onAutoPage)
                    return;
                show = _returnPage is { } back && _profile.Pages.ContainsKey(back) ? back : _profile.FirstPage;
            }
        }
        _log.LogDebug("{App} is in front: page '{Page}'", program, show);
        ShowPage(show, pushCached: true);
    }

    /// <summary>"C:\…\Code.exe", "code.exe" and "Code" are the same program.</summary>
    public static string AppKey(string program)
    {
        var name = program.Trim().Trim('"');
        name = name[(name.LastIndexOfAny(['\\', '/']) + 1)..];
        return (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name).ToLowerInvariant();
    }

    public string HomePage
    {
        get
        {
            lock (_gate)
                return _profile.FirstPage;
        }
    }

    public void NextPage() => StepPage(+1);
    public void PreviousPage() => StepPage(-1);

    private void StepPage(int step)
    {
        var pages = Pages;
        if (pages.Count == 0)
            return;
        var index = Math.Max(0, pages.ToList().FindIndex(p => string.Equals(p, CurrentPage, StringComparison.OrdinalIgnoreCase)));
        GoToPage(pages[(index + step + pages.Count) % pages.Count]);
    }

    public void Back()
    {
        string? previous;
        lock (_gate)
            previous = _history.Count > 0 ? _history.Pop() : null;
        if (previous is not null)
            ShowPage(previous, pushCached: true);
    }

    private void ShowPage(string page, bool pushCached, bool onlyChanged = false)
    {
        var definition = _profile.Pages.GetValueOrDefault(page) ?? new Page();
        var session = _session;
        var model = session?.Model;
        List<Binding> removed = [];
        List<Binding> added = [];
        _popups?.Cancel(); // it belongs to a control of the page before
        if (!onlyChanged || !string.Equals(page, CurrentPage, StringComparison.OrdinalIgnoreCase))
            DropPress();
        lock (_groupStamps)
            _groupStamps.Clear();
        foreach (var kind in definition.Groups?.Select(g => g.Show).Distinct() ?? [])
            Groups?.Prepare(kind);

        var moves = pushCached && page != CurrentPage && !IsScreensaverOn && Motion.Page != MotionSettings.None && MovingDeck() is not null;
        if (moves)
            _animator.ChangeAll(Motion.Page, Motion.Pictures, DirectionTo(page));
        List<(int Key, byte[] Jpeg)> cached = [];

        lock (_gate)
        {
            var switching = _page != page;
            _page = page;

            // Instant page switch: last frames of the new page go out before actions are created.
            if (pushCached && session is not null && !IsScreensaverOn)
            {
                foreach (var (key, jpeg) in _cache.Load(session.Model, page))
                {
                    if (moves)
                    {
                        cached.Add((key, jpeg));
                        session.CachedKeys.Add(key);
                        continue;
                    }
                    var hash = FrameCache.Hash(jpeg);
                    if (session.SentHashes.GetValueOrDefault(key) == hash)
                        continue;
                    session.Connection.QueueFrame(key, jpeg);
                    session.SentHashes[key] = hash;
                    session.CachedKeys.Add(key);
                }
            }
            if (session is not null && switching)
                _cache.SaveLastPage(session.Model, page);

            foreach (var control in ControlsOf(model))
            {
                var slot = definition.Get(control);
                _bindings.TryGetValue(control, out var existing);
                if (onlyChanged && !switching && existing?.Fingerprint == FingerprintOf(slot) && !IsStale(existing, slot))
                    continue;
                if (existing is not null)
                {
                    _bindings.Remove(control);
                    removed.Add(existing);
                }
                if (slot is null)
                    continue;
                var binding = CreateBinding(control, slot);
                _bindings[control] = binding;
                added.Add(binding);
            }
        }

        foreach (var (key, jpeg) in cached)
        {
            // Not drawn live yet, so it may be out of date: it moves in, and the live picture replaces it.
            if (KeyRenderer.FromDevice(session!.Model, jpeg) is { } picture && !_animator.Show(key, new KeyFace(picture, Final: false)))
                SendFrame(key, jpeg);
        }
        foreach (var binding in removed)
            _ = binding.DisappearAsync();
        Changed();
        foreach (var binding in added)
        {
            binding.RequestRedraw();
            binding.Enqueue(binding.AppearAsync);
        }
        RenderEmptyKeys();
    }

    /// <summary>
    /// The keys of extra pads. They exist whatever page shows: each has a control number from
    /// <see cref="InputBinding.PadBase"/> up, so nothing draws them on the deck, and a shortcut sent by the
    /// pad presses them (<see cref="Trigger"/>) like a key of the deck.
    /// </summary>
    private void SyncPads()
    {
        List<Binding> removed = [], added = [];
        lock (_gate)
        {
            var wanted = _profile.PadSlots().Where(p => p.Slot.Action.Length > 0 || p.Slot.Menu is not null || p.Slot.Extras.Any())
                .ToDictionary(p => Control.Key(p.Index), p => p.Slot);
            foreach (var control in _bindings.Keys.Where(c => c.Index >= InputBinding.PadBase).ToList())
            {
                if (wanted.TryGetValue(control, out var slot) && _bindings[control].Fingerprint == FingerprintOf(slot))
                    continue;
                removed.Add(_bindings[control]);
                _bindings.Remove(control);
            }
            foreach (var (control, slot) in wanted)
            {
                if (_bindings.ContainsKey(control))
                    continue;
                var binding = CreateBinding(control, slot);
                _bindings[control] = binding;
                added.Add(binding);
            }
        }
        foreach (var binding in removed)
            _ = binding.DisappearAsync();
        foreach (var binding in added)
            binding.Enqueue(binding.AppearAsync);
    }

    private static IEnumerable<Control> ControlsOf(DeviceModel? model)
    {
        for (var i = 0; i < (model?.DisplayKeys ?? KeysWithoutModel); i++)
            yield return Control.Key(i);
        for (var i = 0; i < (model?.Buttons ?? 3); i++)
            yield return Control.Button(i);
        for (var i = 0; i < (model?.Knobs ?? 3); i++)
            yield return Control.Knob(i);
    }

    /// <summary>A key that only opens a menu shows the menu's icon, so it changes with the menu.</summary>
    private string? FingerprintOf(Slot? slot) => slot is null ? null
        : slot.Fingerprint + (_registry.DisplayOf(slot) is { } shown ? $"\u0001shows {shown.Fingerprint}" : "") + (slot.Action.Length == 0 && _profile.FindMenu(slot.Menu) is { } menu ? $"\u0001{menu.Show}|{menu.Icon}|{menu.Color}" : "")
        + (PressMarks.Shows(slot, _profile.Presses) ? "\u0001marks" : "") + PageLookOf(slot.Action, slot.Settings) + PageLookOf(slot.Display?.Action, slot.Display?.Settings);

    /// <summary>A "Go to page" key takes on the page's icon and color, so it changes with them.</summary>
    private string PageLookOf(string? action, JsonElement? settings) =>
        action == "deck.page" && settings is { ValueKind: JsonValueKind.Object } s && s.TryGetProperty("page", out var name) && name.ValueKind == JsonValueKind.String
            && FindPage(name.GetString()!) is { } page ? $"\u0001page {page.Icon}|{page.Color}" : "";

    private Binding CreateBinding(Control control, Slot slot)
    {
        Binding binding;
        if (slot is { Action.Length: 0, Menu: { } name })
        {
            var menu = _profile.FindMenu(name);
            var kind = _popups?.Kind(menu?.Show);
            var state = kind?.KeyState is { } type ? (IMenuKeyState)ActivatorUtilities.CreateInstance(_provider, type) : null;
            binding = new Binding(this, control, slot, new MenuKeyAction(name, menu, kind, state) { Title = slot.Title }, [], _log) { Fingerprint = FingerprintOf(slot) };
        }
        else if (slot.Action.Length == 0 && (_registry.DisplayOf(slot) is not null || slot.Extras.Any()))
            binding = new Binding(this, control, slot, new DisplayOnlyAction(), [], _log) { Fingerprint = FingerprintOf(slot) };
        else
        {
            var (action, type, deps) = MakeAction(control, slot.Action, slot.Settings, slot.Title);
            binding = new Binding(this, control, slot, action, deps, _loggers.CreateLogger(type ?? typeof(MissingAction))) { Fingerprint = FingerprintOf(slot) };
        }
        if (_registry.DisplayOf(slot) is { } display)
        {
            var (shown, _, deps) = MakeAction(control, display.Action, display.Settings, slot.Title);
            binding.ShowWith(shown, deps);
        }
        return binding;
    }

    /// <summary>An action instance for an id, or a stand-in that tells what is wrong; with the services it needs.</summary>
    private (DeckAction Action, Type? Type, DeckService[] Services) MakeAction(Control control, string id, JsonElement? settings, string? title)
    {
        var type = _registry.Find(id);
        DeckAction action;
        try
        {
            action = type is null
                ? new MissingAction($"Unknown action '{id}'", Connect.ConnectCatalog.Split(id) is not null)
                : (DeckAction)ActivatorUtilities.CreateInstance(_provider, type);
            action.Title = title;
            action.BindSettings(settings);
            if (action is Connect.ExternalAction external)
                external.Bind(id, _registry.Get(id));
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Could not create {Action} on {Control}", id, control);
            action = new MissingAction($"{id}: {ex.GetBaseException().Message}");
        }
        DeckService[] deps = type is null ? [] : [.. Dependencies.ServiceTypes(type)
            .Select(t => _supervisor.Services.FirstOrDefault(s => s.GetType() == t))
            .OfType<DeckService>()];
        return (action, type, deps);
    }

    /// <summary>Keys with nothing on them are drawn black, so stale cached images never linger.</summary>
    private void RenderEmptyKeys()
    {
        var session = _session;
        string page;
        lock (_gate)
            page = _page;
        for (var key = 0; key < (session?.Model.DisplayKeys ?? KeysWithoutModel); key++)
        {
            if (IsScreensaverOn)
                return;
            bool empty;
            lock (_gate)
                empty = !_bindings.ContainsKey(Control.Key(key));
            if (!empty)
                continue;
            if (session is not null && GroupOf(key, session.Model.DisplayKeys) is { } member)
            {
                RenderGroupKey(session, page, key, member);
                continue;
            }
            SetPreview(key, null);
            if (session is null)
                continue;
            var scene = Themes.ForKey(DeckStyle, null, key, session.Model.DisplayKeys)?.Scene;
            Present(session, page, key, KeyRenderer.Record(c => c.Clear(SKColors.Black), null, out _), cache: false, scene: scene is null ? null : new SceneFace(scene, null));
            _cache.Delete(session.Model, page, key);
        }
    }

    // ---- input ----

    /// <summary><paramref name="releases"/> is false for decks that never say when a key is let go; they have no long press.</summary>
    private void OnInput(InputEvent input, bool releases = true)
    {
        Interlocked.Exchange(ref _lastInputTicks, Environment.TickCount64);
        if (LockCovers)
        {
            // Nobody has unlocked the PC: keys must not type, launch or show anything.
            if (IsAsleep && input.Kind == InputKind.Down)
                Wake();
            return;
        }
        if (IsAsleep)
        {
            if (input.Kind == InputKind.Down)
                Wake();
            return; // the press that wakes the deck does nothing else
        }
        if (IsScreensaverOn)
        {
            if (input.Kind is InputKind.Down or InputKind.Turn)
                StopScreensaver(resync: true);
            return; // likewise for the press that ends the screensaver
        }

        Binding? binding;
        lock (_gate)
            _bindings.TryGetValue(input.Control, out binding);
        if (input.Kind == InputKind.Down && input.Control.HasDisplay && binding is not null && Motion.Press != MotionSettings.None)
            _animator.Press(input.Control.Index, Motion.Press);
        if (input.Kind != InputKind.Turn && SortPress(input, binding, releases))
            return;
        Deliver(input, binding, releases);
    }

    // ---- double and long press ----

    /// <summary>
    /// Holds a press back while it can still become a double or long one. False = the input does what
    /// it always did, at once: controls without extra presses, and everything an open menu takes.
    /// </summary>
    private bool SortPress(InputEvent input, Binding? binding, bool releases)
    {
        var now = Environment.TickCount64;
        if (input.Kind == InputKind.Up)
        {
            IReadOnlyList<(PressKind, Binding)> ended;
            bool mine;
            lock (_pressGate)
                ended = _presses.Up(input.Control, now, out mine);
            RunPresses(ended);
            if (mine)
                binding?.RequestRedraw(); // takes the frame off
            return mine;
        }

        // An open menu comes first: its knob chooses at once, and its opener closes it. Unless this is the
        // second half of a double press whose first half opened the menu.
        bool second;
        lock (_pressGate)
            second = _presses.ExpectsSecond(input.Control, now);
        if (binding?.HasExtras != true || (!second && _popups?.Handle(input, null, null) == true))
        {
            IReadOnlyList<(PressKind, Binding)> before;
            lock (_pressGate)
                before = _presses.Settle();
            RunPresses(before);
            return binding?.HasExtras == true;
        }

        var (slot, settings) = (binding.Slot, _profile.Presses ?? new PressSettings());
        var own = binding.Action.OwnExtraPress is not null;
        var plan = new PressPlan(slot.Double is not null || own, releases && (slot.Long is not null || own), slot.PressAtOnce || !slot.Extras.Any(),
            settings.DoubleWindow, settings.LongHold);
        IReadOnlyList<(PressKind, Binding)> run;
        lock (_pressGate)
            run = _presses.Down(input.Control, plan, binding, now);
        RunPresses(run);
        return true;
    }

    private void TickPresses()
    {
        try
        {
            IReadOnlyList<(PressKind, Binding)> run;
            lock (_pressGate)
                run = _presses.Tick(Environment.TickCount64);
            RunPresses(run);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "A double or long press failed");
        }
    }

    /// <summary>Runs what has been decided, outside the lock, and sets the clock for the next decision.</summary>
    private void RunPresses(IReadOnlyList<(PressKind Kind, Binding Binding)> presses)
    {
        lock (_pressGate)
        {
            var now = Environment.TickCount64;
            var due = _presses.DueAt(now);
            var wait = due is { } at ? TimeSpan.FromMilliseconds(Math.Max(1, at - now)) : Timeout.InfiniteTimeSpan;
            if (_presses.Holding is { } hold && _profile.Presses?.Progress != false && hold.Control.HasDisplay)
            {
                if (now - hold.Since >= HoldShownAfterMs)
                    BindingOf(hold.Control)?.RequestRedraw();
                if (wait == Timeout.InfiniteTimeSpan || wait > HoldFrame)
                    wait = HoldFrame;
            }
            _pressTimer.Change(wait, Timeout.InfiniteTimeSpan);
        }
        foreach (var (kind, binding) in presses)
        {
            var control = binding.Control;
            switch (kind)
            {
                case PressKind.Press:
                    Deliver(new InputEvent(control, InputKind.Down), binding, releases: true);
                    Deliver(new InputEvent(control, InputKind.Up), binding, releases: true);
                    break;
                case PressKind.Double:
                    RunExtra(binding, binding.Slot.Double, "Double press");
                    break;
                default:
                    RunExtra(binding, binding.Slot.Long, "Long press");
                    break;
            }
        }
    }

    private void RunExtra(Binding binding, ExtraPress? press, string how)
    {
        var control = binding.Control;
        var style = KeyStyle.Merge(DeckStyle, binding.Slot.Style);
        _log.LogInformation("{How} on {Control}: {What}", how, control, press is null ? binding.Action.OwnExtraPress : press.Menu ?? press.Action);
        Stats.Count(CurrentPage, control, binding.Slot.Action);
        if (press is null)
        {
            binding.Enqueue(() => binding.Action.OnOwnExtraPressAsync());
            return;
        }
        // An action can bring a menu along, as it does on a key.
        var (menu, shown) = press.Menu is { } set ? (set, _profile.FindMenu(set))
            : _popups is not null && _registry.Get(press.Action) is { Menu: { } kind, Placement: not ActionPlacement.Knob } action ? MenuOfKind(kind, action.DisplayName) : (null, null);
        if (menu is not null)
        {
            // Sorted presses never leave a release behind, so the menu gets it here.
            var opened = _popups?.Handle(new InputEvent(control, InputKind.Down), menu, shown, style);
            _popups?.Handle(new InputEvent(control, InputKind.Up), null, null);
            if (opened != true)
                ((IActionHost)binding).Flash(success: false);
            return;
        }
        if (press.Action.Length == 0)
            return;
        if (_profile.Presses?.ShowRan != false)
        {
            try
            {
                var (face, _) = ActionFaces.Of(press, _profile, _registry, _provider);
                if (control.HasDisplay && control.Index < InputBinding.PadBase)
                    binding.ShowRan(face, RanDuration);
                else
                    _popups?.Note(face, control.Index >= InputBinding.PadBase ? $"{how} on a pad" : $"{how}, {control.Type.ToString().ToLowerInvariant()} {control.Index + 1}", DeckStyle);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Can't show what the {How} on {Control} runs", how, control); // the press still counts
            }
        }
        binding.Enqueue(() => PressAsync(press.Action, press.Settings, ok => ((IActionHost)binding).Flash(ok)));
    }

    private Binding? BindingOf(Control control)
    {
        lock (_gate)
            return _bindings.GetValueOrDefault(control);
    }

    /// <summary>Forgets a press that isn't decided yet: another page, or nothing may run now.</summary>
    private void DropPress()
    {
        lock (_pressGate)
            _presses.Drop();
    }

    /// <summary>How far the hold is that a key shows, from 0 to 1, or null.</summary>
    private float? HoldPart(Binding binding)
    {
        if (_profile.Presses?.Progress == false)
            return null;
        lock (_pressGate)
        {
            if (_presses.Holding is not { } hold || hold.Control != binding.Control)
                return null;
            var held = Environment.TickCount64 - hold.Since;
            return held < HoldShownAfterMs ? null : Math.Clamp((float)held / hold.LongMs, 0, 1);
        }
    }

    /// <summary>Does a normal input at once: opens the control's menu, or passes it to the action.</summary>
    private void Deliver(InputEvent input, Binding? binding, bool releases)
    {
        var wasOpen = _popups?.IsOpen == true;
        var (menuName, menu, onTurn) = MenuFor(input, binding?.Slot);
        if (_popups?.Handle(input, menuName, menu, KeyStyle.Merge(DeckStyle, binding?.Slot.Style), onTurn) == true)
        {
            if (!wasOpen && input.Kind == InputKind.Down && binding is not null)
                Stats.Count(CurrentPage, input.Control, binding.Slot.Action);
            return;
        }
        if (binding is null)
            return;

        switch (input.Kind)
        {
            case InputKind.Down:
                Stats.Count(CurrentPage, input.Control, binding.Slot.Action);
                binding.Enqueue(() => binding.PressAsync(synthesiseUp: !releases));
                break;
            case InputKind.Up:
                binding.Enqueue(() => binding.Action.OnKeyUpAsync());
                break;
            case InputKind.Turn:
                if (binding.DependenciesReady)
                    binding.Enqueue(() => binding.Action.OnTurnAsync(input.Delta));
                break;
        }
    }

    /// <summary>
    /// The menu an input opens: the one set on the control, or the one a knob's action brings along
    /// (<see cref="DeckActionRegistration.Menu"/>). A knob turns that one itself. It looks and
    /// offers what the profile's menu of this kind says, if there is one.
    /// </summary>
    private (string? Name, DeckMenu? Menu, bool OnTurn) MenuFor(InputEvent input, Slot? slot)
    {
        var set = (slot?.Menu, _profile.FindMenu(slot?.Menu), false);
        if (slot is null || input.Kind == InputKind.Up || (input.Control.Type != ControlType.Knob && input.Kind != InputKind.Down)
            || (input.Kind == InputKind.Down && slot.Menu is not null)
            || _registry.Get(slot.Action) is not { Menu: { } kind } action
            || (action.Placement == ActionPlacement.Knob) != (input.Control.Type == ControlType.Knob))
            return set;
        var (name, menu) = string.Equals(set.Item2?.Show, kind, StringComparison.OrdinalIgnoreCase) ? (slot.Menu!, set.Item2!) : MenuOfKind(kind, action.DisplayName);
        return input.Control.Type == ControlType.Knob ? (name, menu with { Knob = input.Control.Index }, true) : (name, menu, false);
    }

    /// <summary>The profile's first menu of a kind, or a plain one if it has none.</summary>
    private (string Name, DeckMenu Menu) MenuOfKind(string kind, string name) =>
        _profile.Menus.FirstOrDefault(m => string.Equals(m.Value?.Show, kind, StringComparison.OrdinalIgnoreCase)) is { Value: { } own } found ? (found.Key, own)
        : (name, new DeckMenu { Show = kind });

    public Task PressAsync(string actionId, JsonElement? settings, CancellationToken cancellationToken = default) =>
        PressAsync(actionId, settings, flash: null, cancellationToken);

    /// <summary><paramref name="flash"/> gets what the key would show: true for green, false for red.</summary>
    internal async Task PressAsync(string actionId, JsonElement? settings, Action<bool>? flash, CancellationToken cancellationToken = default)
    {
        var type = _registry.Find(actionId) ?? throw new InvalidOperationException($"Unknown action '{actionId}'");
        var action = (DeckAction)ActivatorUtilities.CreateInstance(_provider, type);
        action.BindSettings(settings);
        if (action is Connect.ExternalAction external)
            external.Bind(actionId, _registry.Get(actionId));
        action.Host = new DetachedHost(this, _loggers.CreateLogger(type), flash);
        var deps = Dependencies.ServiceTypes(type).Select(t => _supervisor.Services.First(s => s.GetType() == t));
        await Task.WhenAll(deps.Select(d => d.EnsureStartedAsync())).WaitAsync(PressWaitLimit, cancellationToken);
        await action.OnKeyDownAsync();
        await action.OnKeyUpAsync();
    }

    // ---- brightness & sleep ----

    public void SetBrightness(int percent)
    {
        Brightness = Math.Clamp(percent, 0, 100);
        _session?.Connection.SetBrightness(Brightness);
        Changed();
    }

    public void Sleep()
    {
        StopScreensaver(resync: false);
        _popups?.Cancel();
        DropPress();
        IsAsleep = true;
        _animator.Stop();
        _sleptWhileLocked = _locked;
        _session?.Connection.Sleep();
        Changed();
    }

    public void Wake()
    {
        if (!IsAsleep)
            return;
        IsAsleep = false;
        CoverWhileLocked(); // first, so the keys never show in between
        Resync("wake");
        Changed();
    }

    // ---- locked PC ----

    /// <summary>True while Windows is locked and the profile wants the screensaver for that.</summary>
    private bool LockCovers => _locked && (_profile.Screen ?? new ScreenSettings()).ScreensaverWhenLocked;

    /// <summary>
    /// Called when Windows locks or unlocks: the screensaver covers the keys until the unlock, which
    /// brings them back at once. A screen turned off before the lock stays off.
    /// </summary>
    public void SetLocked(bool locked)
    {
        if (_locked == locked)
            return;
        var covered = LockCovers;
        _locked = locked;
        if (locked)
        {
            _sleptWhileLocked = false;
            _popups?.Cancel();
            DropPress();
            CoverWhileLocked();
            return;
        }
        Interlocked.Exchange(ref _lastInputTicks, Environment.TickCount64); // someone is here: idle time starts over
        if (!covered)
            return;
        if (IsAsleep && _sleptWhileLocked)
            Wake();
        else
            StopScreensaver(resync: true);
    }

    private void CoverWhileLocked()
    {
        if (LockCovers)
            StartScreensaver();
    }

    private int _idleTicks;

    private void CheckIdle()
    {
        if (++_idleTicks % 4 == 0)
            Stats.Save(); // about once a minute, and only when something was pressed
        if (IsAsleep)
            return;
        var idle = TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _lastInputTicks));
        var sleep = _profile.EffectiveSleepMinutes;
        var saver = _profile.Screen?.ScreensaverAfterMinutes ?? 0;
        if (sleep > 0 && idle >= TimeSpan.FromMinutes(sleep))
            Sleep();
        else if (saver > 0 && idle >= TimeSpan.FromMinutes(saver))
            StartScreensaver();
    }

    // ---- screensaver ----

    /// <summary>Covers the keys with the screensaver now (also used by the idle check).</summary>
    public void StartScreensaver()
    {
        lock (_gate)
        {
            if (IsScreensaverOn || IsAsleep)
                return;
            IsScreensaverOn = true;
        }
        _animator.Stop();
        _popups?.Cancel();
        DropPress();
        var settings = _profile.Screen ?? new ScreenSettings();
        var (columns, rows) = SaverGrid(_session?.Model.DisplayKeys ?? KeysWithoutModel);
        var interval = SaverInterval(settings, settings.Tiles(columns, rows));
        _saverClock.Restart();
        RenderScreensaver();
        lock (_saverGate)
        {
            if (!IsScreensaverOn)
                return; // ended while the first picture was drawn
            _saverTimer?.Dispose();
            _saverTimer = null;
            if (interval != Timeout.InfiniteTimeSpan)
                _saverTimer = new Timer(_ => RenderScreensaver(), null, interval, interval);
        }
        _log.LogInformation("Screensaver on");
        Changed();
    }

    /// <summary>Ends the screensaver; with <paramref name="resync"/> the keys are drawn again.</summary>
    public void StopScreensaver(bool resync = true)
    {
        lock (_gate)
        {
            if (!IsScreensaverOn)
                return;
            IsScreensaverOn = false;
        }
        // Waits for a picture being drawn right now, so it can't land on top of the keys.
        lock (_saverGate)
        {
            _saverTimer?.Dispose();
            _saverTimer = null;
        }
        if (resync)
        {
            if (_session is not null)
                Resync("screensaver");
            else
            {
                RedrawAll();
                RenderEmptyKeys();
            }
        }
        Changed();
    }

    private static (int Columns, int Rows) SaverGrid(int keys)
    {
        var columns = keys <= 6 ? 3 : 5;
        return (columns, (keys + columns - 1) / columns);
    }

    /// <summary>How often the screensaver is drawn: as fast as its fastest GIF, each second for a clock, or once.</summary>
    internal static TimeSpan SaverInterval(ScreenSettings settings, IReadOnlyList<SaverTile?> tiles)
    {
        var intervals = tiles.Select(t => t?.Show switch { SaverTile.Picture => t.Image, SaverTile.Text => t.Icon, _ => null })
            .Append(settings.ScreensaverImage)
            .Where(path => !IconLibrary.Contains(path))
            .Select(AnimatedImage.Load)
            .Where(image => image is { IsAnimated: true })
            .Select(image => image!.FrameInterval).ToList();
        if (tiles.Any(t => t?.Show is SaverTile.Clock or SaverTile.Date))
            intervals.Add(TimeSpan.FromSeconds(1));
        return intervals.Count > 0 ? intervals.Min() : Timeout.InfiniteTimeSpan;
    }

    private void RenderScreensaver()
    {
        lock (_saverGate)
        {
            if (!IsScreensaverOn)
                return;
            var session = _session;
            var preview = PreviewActive;
            if (session is null && !preview)
                return;
            var settings = _profile.Screen ?? new ScreenSettings();
            var keys = session?.Model.DisplayKeys ?? KeysWithoutModel;
            var (columns, rows) = SaverGrid(keys);
            var elapsed = _saverClock.Elapsed;
            var icon = IconLibrary.Contains(settings.ScreensaverImage) ? settings.ScreensaverImage : null;
            var frame = icon is null ? AnimatedImage.Load(settings.ScreensaverImage)?.FrameAt(elapsed) : null;
            var now = DateTime.Now;
            var style = Themes.SaverStyle(_profile, _night, _holiday);
            string page;
            lock (_gate)
                page = _page;
            for (var key = 0; key < keys && IsScreensaverOn; key++)
            {
                var (column, row) = (key % columns, key / columns);
                void Draw(KeyCanvas c) => DrawScreensaver(c, settings, frame, icon, column, row, columns, rows, now, elapsed);
                if (session is not null)
                    Upload(session, page, key, KeyRenderer.Render(session.Model, Draw, style), cache: false);
                if (preview)
                    SetPreview(key, KeyRenderer.RenderPreviewPng(Draw, style: style));
            }
        }
    }

    /// <summary>One key of the screensaver, as a PNG for the editor.</summary>
    public static byte[] ScreensaverKey(ScreenSettings settings, int key, int keys, DateTime now, KeyStyle? style = null)
    {
        var (columns, rows) = SaverGrid(keys);
        var icon = IconLibrary.Contains(settings.ScreensaverImage) ? settings.ScreensaverImage : null;
        var frame = icon is null ? AnimatedImage.Load(settings.ScreensaverImage)?.Frames[0] : null;
        return KeyRenderer.RenderPreviewPng(c => DrawScreensaver(c, settings, frame, icon, key % columns, key / columns, columns, rows, now), style: style);
    }

    /// <summary>The screensaver on a small deck, as one PNG.</summary>
    public static byte[] ScreensaverPreview(ScreenSettings settings, DateTime now, int columns = 3, int rows = 2)
    {
        const int gap = 14;
        const float cell = KeyCanvas.Size;
        var icon = IconLibrary.Contains(settings.ScreensaverImage) ? settings.ScreensaverImage : null;
        var frame = icon is null ? AnimatedImage.Load(settings.ScreensaverImage)?.Frames[0] : null;
        using var surface = SKSurface.Create(new SKImageInfo((int)(columns * (cell + gap)) - gap, (int)(rows * (cell + gap)) - gap));
        for (var i = 0; i < columns * rows; i++)
        {
            var (column, row) = (i % columns, i / columns);
            using var key = SKImage.FromEncodedData(KeyRenderer.RenderPreviewPng(c => DrawScreensaver(c, settings, frame, icon, column, row, columns, rows, now)));
            var place = SKRect.Create(column * (cell + gap), row * (cell + gap), cell, cell);
            surface.Canvas.Save();
            using (var corners = new SKRoundRect(place, 14))
                surface.Canvas.ClipRoundRect(corners, antialias: true);
            surface.Canvas.DrawImage(key, place);
            surface.Canvas.Restore();
        }
        using var picture = surface.Snapshot();
        using var png = picture.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    internal static void DrawScreensaver(KeyCanvas canvas, ScreenSettings settings, SKImage? frame, string? icon,
        int column, int row, int columns, int rows, DateTime now, TimeSpan elapsed = default)
    {
        var back = string.IsNullOrEmpty(settings.ScreensaverBackground) ? SKColors.Black : KeyCanvas.Color(settings.ScreensaverBackground);
        canvas.Canvas.Clear(back);
        canvas.StandOn(back);
        var zoom = Math.Clamp(settings.ScreensaverScale, 10, 1000) / 100f;
        if (frame is not null)
            canvas.Spread(frame, column, row, columns, rows, settings.ScreensaverFit, zoom);
        else if (icon is not null)
        {
            // One large icon across the whole grid.
            var size = rows * KeyCanvas.Size * 0.8f * zoom;
            canvas.Icon(icon, columns * KeyCanvas.Size / 2 - column * KeyCanvas.Size, rows * KeyCanvas.Size / 2 - row * KeyCanvas.Size, size,
                IconLibrary.KeyColor(icon) ?? Theme.Accent);
        }
        if (settings.Tiles(columns, rows)[row * columns + column] is { } tile)
            DrawTile(canvas, tile, covered: frame is not null || icon is not null, elapsed, now);
    }

    /// <summary>
    /// One key's own content on the screensaver. This is the whole list of what can appear while the
    /// PC is locked: no actions, no apps, no live data. Unknown kinds draw nothing.
    /// </summary>
    private static void DrawTile(KeyCanvas canvas, SaverTile tile, bool covered, TimeSpan elapsed, DateTime now)
    {
        const float c = KeyCanvas.Center;
        if (tile.Show == SaverTile.Picture)
        {
            if (IconLibrary.Contains(tile.Image))
                canvas.Icon(tile.Image!, c, c, 104, IconLibrary.KeyColor(tile.Image!) ?? Theme.Accent);
            else if (AnimatedImage.Load(tile.Image)?.FrameAt(elapsed) is { } picture)
                canvas.Spread(picture, 0, 0, 1, 1);
            else
                canvas.Icon("image", c, c, 56, Theme.Dim); // none chosen, or the file is gone
            return;
        }
        if (tile.Show is not (SaverTile.Clock or SaverTile.Date or SaverTile.Text))
            return;
        if (!tile.SeeThrough)
            canvas.Clear(new SKColor(0x16, 0x1B, 0x27));
        else if (covered)
        {
            canvas.Canvas.DrawColor(new SKColor(0, 0, 0, 130), SKBlendMode.SrcOver); // keeps words readable on any picture
            canvas.StandOn(new SKColor(0x20, 0x21, 0x26));
        }
        switch (tile.Show)
        {
            case SaverTile.Clock:
                canvas.Text(now.ToString("HH:mm"), c, tile.WithDate ? 78 : 90, 50, Theme.Text, FontWeight.Bold);
                if (tile.WithDate)
                    canvas.Text(now.ToString("ddd d MMM"), c, 112, 20, Theme.Text, FontWeight.SemiBold);
                break;
            case SaverTile.Date:
                canvas.Text(now.ToString("ddd"), c, 64, 24, Theme.Dim, FontWeight.SemiBold);
                canvas.Text(now.ToString("d MMM"), c, 98, 30, Theme.Text, FontWeight.SemiBold);
                break;
            default:
                var (icon, text) = (tile.Icon, tile.Label ?? "");
                var image = IconLibrary.Contains(icon) ? null : AnimatedImage.Load(icon)?.FrameAt(elapsed);
                if (image is null && !IconLibrary.Contains(icon))
                {
                    const float size = 24, line = 29;
                    var lines = canvas.Wrap(text, KeyCanvas.Size - 16, size, 4, FontWeight.SemiBold);
                    canvas.TextBlock(text, c - lines.Count * line / 2 + size * 0.95f, size, Theme.Text, 4, line, FontWeight.SemiBold, KeyCanvas.Size - 16);
                    break;
                }
                canvas.IconAndLabel((x, y, size) =>
                {
                    if (image is not null)
                        canvas.Image(image, x - size / 2, y - size / 2, size);
                    else
                        canvas.Icon(icon!, x, y, size, IconLibrary.KeyColor(icon!) ?? Theme.Accent);
                }, text, Theme.Text);
                break;
        }
    }

    // ---- services ----

    private void OnServiceStateChanged(DeckService service)
    {
        foreach (var binding in SnapshotBindings().Where(b => b.Dependencies.Contains(service)))
            binding.RequestRedraw();
    }

    // ---- key groups ----

    private IGroupData? Groups => _groupData ??= _provider.GetService<IGroupData>();

    /// <summary>For a group of kind "app": what the connected app's action on the group's first key shows.</summary>
    private GroupAppFace? AppFaceOf(KeyGroup group)
    {
        if (group.Show != GroupOptions.AppKind)
            return null;
        Binding? first;
        lock (_gate)
            _bindings.TryGetValue(Control.Key(group.KeyAt(0, 0, ColumnsOf(_session?.Model.DisplayKeys ?? KeysWithoutModel))), out first);
        return (first?.Shown as Connect.ExternalAction)?.GroupFace();
    }

    internal static int ColumnsOf(int displayKeys) => displayKeys <= 6 ? 3 : 5;

    /// <summary>The group of the current page this key belongs to, with its cell in it.</summary>
    private (KeyGroup Group, int Column, int Row)? GroupOf(int key, int displayKeys)
    {
        string page;
        lock (_gate)
            page = _page;
        return _profile.Pages.GetValueOrDefault(page)?.GroupOf(key, ColumnsOf(displayKeys)) is { } member && member.Group.Keys(ColumnsOf(displayKeys)).All(k => k < displayKeys)
            ? member : null;
    }

    /// <summary>Draws and sends a key of a group that has no action of its own.</summary>
    private void RenderGroupKey(DeckSession session, string page, int key, (KeyGroup Group, int Column, int Row) member)
    {
        var frame = GroupFrame.Take(member.Group, Groups, DateTime.Now, AppFaceOf(member.Group));
        void Draw(KeyCanvas c) => GroupPainter.Draw(c, member.Group, member.Column, member.Row, frame);
        var picture = KeyRenderer.Record(Draw, DeckStyle?.WithScene(null), out _); // a group has a picture of its own
        SetPreview(key, KeyRenderer.RenderPreviewPng(c => c.Canvas.DrawPicture(picture)));
        Present(session, page, key, picture, cache: false);
    }

    /// <summary>Five times a second, which is cheap because nothing is drawn unless it changed: draws a group again when what it shows has changed (the minute, a reading, the song).</summary>
    private void TickGroups()
    {
        try
        {
            var session = _session;
            if (IsAsleep || IsScreensaverOn || _locked || (session is null && !PreviewActive))
                return;
            string page;
            lock (_gate)
                page = _page;
            if (_profile.Pages.GetValueOrDefault(page)?.Groups is not { Count: > 0 } groups)
                return;
            var displayKeys = session?.Model.DisplayKeys ?? KeysWithoutModel;
            var columns = ColumnsOf(displayKeys);
            var now = DateTime.Now;
            for (var i = 0; i < groups.Count; i++)
            {
                var group = groups[i];
                var stamp = GroupFrame.Take(group, Groups, now, AppFaceOf(group)).Stamp(group);
                lock (_groupStamps)
                {
                    if (_groupStamps.TryGetValue($"{page}#{i}", out var known) && known == stamp)
                        continue;
                    _groupStamps[$"{page}#{i}"] = stamp;
                }
                foreach (var key in group.Keys(columns).Where(k => k < displayKeys))
                {
                    Binding? binding;
                    lock (_gate)
                        _bindings.TryGetValue(Control.Key(key), out binding);
                    if (binding is not null)
                        binding.RequestRedraw();
                    else if (session is not null && GroupOf(key, displayKeys) is { } member)
                        RenderGroupKey(session, page, key, member);
                }
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Redrawing key groups failed");
        }
    }

    // ---- rendering ----

    private void Render(Binding binding)
    {
        var session = _session;
        var control = binding.Control;
        var preview = PreviewActive;
        if (!control.HasDisplay || control.Index >= (session?.Model.DisplayKeys ?? KeysWithoutModel) || (session is null && !preview))
            return;
        lock (_gate)
        {
            if (!_bindings.TryGetValue(control, out var current) || !ReferenceEquals(current, binding))
                return; // replaced meanwhile
        }

        // One render at a time per key, so a slow stale render can never overwrite a newer one.
        lock (binding.RenderGate)
            RenderLocked(session, binding, control, preview);
    }

    private void RenderLocked(DeckSession? session, Binding binding, Control control, bool preview)
    {
        if (IsScreensaverOn)
            return; // drawn again when the screensaver ends
        var grouped = GroupOf(control.Index, session?.Model.DisplayKeys ?? KeysWithoutModel);
        var live = binding.ShownReady || grouped is not null;
        var style = grouped is null ? StyleOf(binding.Slot, binding.Shown, control.Index, session?.Model.DisplayKeys ?? KeysWithoutModel)
            : Themes.ForKey(DeckStyle, binding.Slot, control.Index)?.WithScene(null);
        var (hold, ran) = (HoldPart(binding), binding.Ran);
        var marks = PressMarks.Shows(binding.Slot, _profile.Presses, grouped is not null);
        Action<KeyCanvas> draw = canvas =>
        {
            if (ran is not null)
            {
                PressMarks.DrawRan(canvas, ran);
                DrawStatus(canvas, binding, true);
                return;
            }
            if (grouped is { } member)
            {
                // The group draws the picture; the key keeps its action, and can say which one on top.
                GroupPainter.Draw(canvas, member.Group, member.Column, member.Row, GroupFrame.Take(member.Group, Groups, DateTime.Now, AppFaceOf(member.Group)),
                    GroupPainter.IndicatorOf(binding.Slot, member.Group, _registry));
                DrawPresses();
                DrawStatus(canvas, binding, true);
                return;
            }
            if (live)
                binding.Shown.Render(canvas);
            else
                binding.Shown.RenderPlaceholder(canvas);
            if (live && binding.Slot.Menu is not null && binding.Flash is null)
                MenuKeyAction.DrawSign(canvas);
            DrawPresses();
            DrawStatus(canvas, binding, live);

            void DrawPresses()
            {
                if (marks && binding.Flash is null)
                    PressMarks.Draw(canvas, binding.Slot);
                if (hold is { } part)
                    PressMarks.DrawHold(canvas, part);
            }
        };
        SKPicture picture;
        SceneFace? scene = null;
        string? state = null;
        var pulses = false;
        try
        {
            picture = KeyRenderer.Record(draw, style, out var drawn);
            scene = style?.Scene is { } place ? SceneFace.Of(place, picture, drawn) : null;
            (state, pulses) = (binding.Flash is null ? drawn.State : null, drawn.Pulses);
        }
        catch (Exception ex)
        {
            binding.Log.LogError(ex, "Render failed on {Control}", control);
            var message = ex.GetBaseException().Message;
            picture = KeyRenderer.Record(c => ErrorFrame(c, message), null, out _);
            live = false;
        }
        if (preview)
            SetPreview(control.Index, KeyRenderer.RenderPreviewPng(c =>
            {
                if (scene is null)
                    c.Canvas.DrawPicture(picture);
                else
                    scene.Draw(c.Canvas, scene.Key.Scene.Still);
            }));
        if (pulses)
            binding.RedrawAfter(KeyCanvas.PulseFrame);
        lock (_gate)
        {
            if (!ReferenceEquals(_bindings.GetValueOrDefault(control), binding))
                return; // the page changed while this was drawn
        }
        if (session is not null && !IsScreensaverOn && !KeepCachedFrame(session, binding, control.Index, live))
            Present(session, CurrentPage, control.Index, picture, cache: grouped is null && live && !pulses && style?.Album is null && binding.Flash is null && hold is null && ran is null && !binding.Shown.IsAnimated, state, scene);
    }

    private bool KeepCachedFrame(DeckSession session, Binding binding, int key, bool live)
    {
        if (live || binding.Flash is not null || binding.Ran is not null || binding.ShownDependencies.Any(d => d.State == ServiceState.Unhealthy))
            return false;
        lock (_gate)
            return session.CachedKeys.Contains(key);
    }

    // ---- virtual deck (editor preview, simulated input) ----

    private bool PreviewActive => Environment.TickCount64 < Interlocked.Read(ref _previewLeaseUntil);

    private void SetPreview(int key, byte[]? png)
    {
        lock (_gate)
        {
            if (_previews.TryGetValue(key, out var old) && (old == png || (old is not null && png is not null && old.AsSpan().SequenceEqual(png))))
                return;
            _previews[key] = png;
        }
        Interlocked.Increment(ref _version);
    }

    /// <summary>
    /// What the deck shows right now, for the editor's virtual deck. Calling it keeps preview
    /// rendering on for a few seconds; without callers the runtime renders only for the device.
    /// Frames are included only when something changed since <paramref name="since"/>.
    /// </summary>
    public DeckSnapshot Snapshot(long since = -1)
    {
        var wasActive = PreviewActive;
        Interlocked.Exchange(ref _previewLeaseUntil, Environment.TickCount64 + (long)PreviewLease.TotalMilliseconds);
        if (!wasActive)
        {
            RedrawAll();
            RenderEmptyKeys();
            RenderScreensaver();
        }
        var model = _session?.Model;
        var version = Interlocked.Read(ref _version);
        Dictionary<int, byte[]?>? frames = null;
        if (version != since)
        {
            lock (_gate)
                frames = new Dictionary<int, byte[]?>(_previews);
        }
        return new DeckSnapshot(version, CurrentPage, Pages, model?.ToString(), Brightness, IsAsleep,
            model?.DisplayKeys ?? KeysWithoutModel, model?.Buttons ?? 3, model?.Knobs ?? 3, frames, IsScreensaverOn);
    }

    /// <summary>Feeds input as if it came from the deck (virtual deck, tray buttons, tests).</summary>
    public void Simulate(InputEvent input) => OnInput(input);

    /// <summary>An extra pad or knob was used: act as if the deck's control had been.</summary>
    public void Trigger(InputBinding binding)
    {
        foreach (var input in binding.Events())
            OnInput(input);
    }

    private volatile bool _testing;

    /// <summary>
    /// Lights every key of the connected deck with its number for a moment, then shows the page again.
    /// False if no deck is connected.
    /// </summary>
    public bool LightTest(TimeSpan? time = null)
    {
        if (_session is not { } session)
            return false;
        if (_testing)
            return true;
        StopScreensaver(resync: false);
        if (IsAsleep)
            Wake();
        _testing = true; // what the actions draw meanwhile is dropped; Resync draws it all again
        _animator.Stop();
        for (var key = 0; key < session.Model.DisplayKeys; key++)
        {
            var k = key;
            session.Connection.QueueFrame(k, KeyRenderer.Render(session.Model, c => TestPattern.Draw(c, k)));
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(time ?? TimeSpan.FromSeconds(3));
            _testing = false;
            Resync("light test");
        });
        return true;
    }

    private void Upload(DeckSession session, string page, int key, byte[] jpeg, bool cache)
    {
        if (_testing)
            return;
        var hash = FrameCache.Hash(jpeg);
        lock (_gate)
        {
            session.CachedKeys.Remove(key);
            if (session.SentHashes.GetValueOrDefault(key) == hash)
                return;
            session.SentHashes[key] = hash;
        }
        session.Connection.QueueFrame(key, jpeg);
        if (cache)
            _cache.Save(session.Model, page, key, jpeg);
    }

    private static void DrawStatus(KeyCanvas canvas, Binding binding, bool live)
    {
        if (binding.Flash is { } success)
        {
            canvas.RoundRectOutline(4, 4, 136, 136, 14, 8, success ? Theme.Ok : Theme.Error);
            return;
        }
        if (live)
            return;
        var unhealthy = binding.ShownDependencies.Any(d => d.State == ServiceState.Unhealthy);
        canvas.Circle(128, 16, 9, unhealthy ? Theme.Error : Theme.Warn);
    }

    private static void ErrorFrame(KeyCanvas canvas, string message)
    {
        canvas.Surface(Theme.Error);
        canvas.Text("ERROR", KeyCanvas.Center, 50, 26, Theme.Error, FontWeight.Bold);
        canvas.TextBlock(message, 80, 15, Theme.Text, 3, 17);
    }

    private List<Binding> SnapshotBindings()
    {
        lock (_gate)
            return [.. _bindings.Values];
    }

    /// <summary>One line per control and service, for <c>Dockhand ctl status</c>.</summary>
    public string Describe()
    {
        var sb = new StringBuilder();
        var session = _session;
        sb.AppendLine(session is null ? "Device: not connected" : $"Device: {session.Model}");
        sb.AppendLine($"Page: {CurrentPage}   Brightness: {Brightness}%   Asleep: {IsAsleep}");
        foreach (var binding in SnapshotBindings().OrderBy(b => b.Control.Type).ThenBy(b => b.Control.Index))
            sb.AppendLine($"  {binding.Control,-8} {binding.Slot.Action}{(binding.Slot.Menu is { } menu ? $"  opens '{menu}'" : "")}{(binding.Slot.Double is { } twice ? $"  double: {twice.Menu ?? twice.Action}" : "")}{(binding.Slot.Long is { } hold ? $"  long: {hold.Menu ?? hold.Action}" : "")}{(binding.DependenciesReady ? "" : "  (waiting for services)")}");
        sb.AppendLine("Services:");
        foreach (var service in _supervisor.Services)
            sb.AppendLine($"  {service.Name,-24} {service.State}{(service.StatusMessage is { } m ? "  " + m : "")}");
        return sb.ToString();
    }

    public void Dispose()
    {
        _idleTimer.Dispose();
        _visualTimer.Dispose();
        _animator.Dispose();
        _groupTimer.Dispose();
        _pressTimer.Dispose();
        _saverTimer?.Dispose();
    }

    // ---- per-control state ----

    private sealed class Binding : IActionHost
    {
        private readonly DeckRuntime _runtime;
        private readonly object _gate = new();
        private readonly List<Timer> _timers = [];
        private Task _tail = Task.CompletedTask;
        private int _redrawQueued;
        private Timer? _flashTimer, _pulseTimer, _ranTimer;
        private bool _gone;

        public Binding(DeckRuntime runtime, Control control, Slot slot, DeckAction action, DeckService[] dependencies, ILogger log)
        {
            _runtime = runtime;
            Control = control;
            Slot = slot;
            Action = action;
            Dependencies = dependencies;
            Log = log;
            action.Host = this;
            foreach (var dep in dependencies.Where(d => !d.StartOnFirstUse))
                _ = dep.EnsureStartedAsync();
        }

        public Control Control { get; }
        public Slot Slot { get; }
        public string? Fingerprint { get; init; }
        public DeckAction Action { get; }

        /// <summary>The action whose picture the key shows, if it is not <see cref="Action"/>.</summary>
        public DeckAction? Display { get; private set; }

        public DeckService[] DisplayDependencies { get; private set; } = [];

        /// <summary>What draws the key, and the services it needs to be ready.</summary>
        public DeckAction Shown => Display ?? Action;

        public DeckService[] ShownDependencies => Display is null ? Dependencies : DisplayDependencies;
        public bool ShownReady => ShownDependencies.All(d => d.IsReady);

        public void ShowWith(DeckAction display, DeckService[] dependencies)
        {
            Display = display;
            DisplayDependencies = dependencies;
            display.Host = this;
            foreach (var dep in dependencies.Where(d => !d.StartOnFirstUse))
                _ = dep.EnsureStartedAsync();
        }

        public async Task AppearAsync()
        {
            await Action.OnAppearAsync();
            if (Display is not null)
                await Display.OnAppearAsync();
        }

        public DeckService[] Dependencies { get; }
        public ILogger Log { get; }
        public IDeckController Deck => _runtime;
        public bool? Flash { get; private set; }

        /// <summary>True if a double or long press does something here.</summary>
        public bool HasExtras => Slot.Extras.Any() || Action.OwnExtraPress is not null;

        /// <summary>What a double or long press just ran, while the key shows it.</summary>
        public ActionFace? Ran { get; private set; }

        public object RenderGate { get; } = new();
        public bool DependenciesReady => Dependencies.All(d => d.IsReady);

        /// <summary>Runs action callbacks one at a time, in order, off the USB reader thread.</summary>
        public void Enqueue(Func<Task> work)
        {
            lock (_gate)
            {
                if (_gone)
                    return;
                _tail = _tail.ContinueWith(async _ =>
                {
                    try
                    {
                        await work();
                    }
                    catch (Exception ex)
                    {
                        Log.LogError(ex, "{Action} on {Control} failed", Action.GetType().Name, Control);
                        ((IActionHost)this).Flash(success: false);
                    }
                }, TaskScheduler.Default).Unwrap();
            }
        }

        public async Task PressAsync(bool synthesiseUp)
        {
            if (!DependenciesReady)
            {
                var ready = Task.WhenAll(Dependencies.Select(d => d.EnsureStartedAsync()));
                if (Action.WhenNotReady == PressPolicy.Reject)
                {
                    ((IActionHost)this).Flash(success: false);
                    return;
                }
                try
                {
                    await ready.WaitAsync(PressWaitLimit);
                }
                catch (TimeoutException)
                {
                    Log.LogWarning("{Control}: services not ready after {Seconds}s, press dropped", Control, PressWaitLimit.TotalSeconds);
                    ((IActionHost)this).Flash(success: false);
                    return;
                }
            }
            await Action.OnKeyDownAsync();
            if (synthesiseUp)
                await Action.OnKeyUpAsync();
        }

        public void RequestRedraw()
        {
            if (Interlocked.Exchange(ref _redrawQueued, 1) == 1)
                return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Interlocked.Exchange(ref _redrawQueued, 0);
                if (!_gone)
                    _runtime.Render(this);
            });
        }

        /// <summary>One more drawing after a while, for keys that pulse. Asking again moves it.</summary>
        public void RedrawAfter(TimeSpan time)
        {
            lock (_gate)
            {
                if (!_gone)
                    (_pulseTimer ??= new Timer(_ => RequestRedraw())).Change(time, Timeout.InfiniteTimeSpan);
            }
        }

        void IActionHost.Redraw() => RequestRedraw();

        void IActionHost.RedrawEvery(TimeSpan interval)
        {
            lock (_gate)
            {
                if (!_gone)
                    _timers.Add(new Timer(_ => RequestRedraw(), null, interval, interval));
            }
        }

        void IActionHost.Flash(bool success)
        {
            Flash = success;
            RequestRedraw();
            _flashTimer?.Dispose();
            _flashTimer = new Timer(_ =>
            {
                Flash = null;
                RequestRedraw();
            }, null, FlashDuration, Timeout.InfiniteTimeSpan);
        }

        public void ShowRan(ActionFace face, TimeSpan time)
        {
            lock (_gate)
            {
                if (_gone)
                    return;
                Ran = face;
                _ranTimer?.Dispose();
                _ranTimer = new Timer(_ =>
                {
                    Ran = null;
                    RequestRedraw();
                }, null, time, Timeout.InfiniteTimeSpan);
            }
            RequestRedraw();
        }

        public async Task DisappearAsync()
        {
            Task tail;
            lock (_gate)
            {
                if (_gone)
                    return;
                _gone = true;
                foreach (var timer in _timers)
                    timer.Dispose();
                _timers.Clear();
                _flashTimer?.Dispose();
                _pulseTimer?.Dispose();
                _ranTimer?.Dispose();
                tail = _tail;
            }
            try
            {
                await tail;
                await Action.OnDisappearAsync();
                if (Display is not null)
                    await Display.OnDisappearAsync();
            }
            catch (Exception ex)
            {
                Log.LogWarning(ex, "{Action} on {Control} failed to clean up", Action.GetType().Name, Control);
            }
            (Action as IDisposable)?.Dispose();
            (Display as IDisposable)?.Dispose();
        }
    }

    private sealed class DetachedHost(DeckRuntime runtime, ILogger log, Action<bool>? flash) : IActionHost
    {
        public Control Control => default;
        public IDeckController Deck => runtime;
        public ILogger Log => log;
        public void Redraw() { }
        public void RedrawEvery(TimeSpan interval) { }
        public void Flash(bool success) => flash?.Invoke(success);
    }

    /// <summary>A key with a picture of its own and nothing to do when pressed.</summary>
    private sealed class DisplayOnlyAction : DeckAction;

    /// <summary>Stands in for an action id that is not registered or failed to construct.</summary>
    private sealed class MissingAction(string message, bool appRemoved = false) : DeckAction
    {
        public override void RenderPlaceholder(KeyCanvas canvas)
        {
            if (appRemoved)
                Connect.ConnectCatalog.DrawRemoved(canvas, Title);
            else
                ErrorFrame(canvas, message);
        }
    }
}
