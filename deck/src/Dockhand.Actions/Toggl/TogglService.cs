using Dockhand.Core.Services;

namespace Dockhand.Actions.Toggl;

/// <summary>
/// Shared Toggl state for all Toggl keys. The free plan allows ~30 requests an hour, so the
/// service reads today's entries once at start and then every <see cref="SyncMinutes"/> (one
/// request: running timer, its start, today's total), and otherwise only changes state on presses.
/// Elapsed time is counted locally, so the timer key ticks every second without any request.
/// </summary>
public sealed class TogglService(TogglApi api) : DeckService
{
    /// <summary>Default for picking up timers started or stopped in the Toggl app or website: 12 requests an hour.</summary>
    public const int DefaultSyncMinutes = 5;

    private Timer? _syncTimer;
    private int _syncMinutes = DefaultSyncMinutes;

    /// <summary>Minutes between syncs; 0 = only at start and on presses. Set by the Toggl timer key.</summary>
    public int SyncMinutes => _syncMinutes;

    private readonly SemaphoreSlim _busy = new(1, 1);
    private long? _workspaceId;
    private TimeSpan _todayDone;
    private Dictionary<long, TogglProject> _projects = [];
    private Dictionary<long, TimeSpan> _todayByProject = [];

    public TogglEntry? Running { get; private set; }

    /// <summary>The most recent stopped entry today, for "resume".</summary>
    public TogglEntry? Last { get; private set; }

    public string? LastError { get; private set; }

    public IReadOnlyDictionary<long, TogglProject> Projects => _projects;

    /// <summary>Active projects, the ones used today first.</summary>
    public IReadOnlyList<TogglProject> RecentProjects { get; private set; } = [];

    /// <summary>Time tracked today, the running entry included.</summary>
    public TimeSpan Today(DateTimeOffset now) => _todayDone + (Running?.Elapsed(now) ?? TimeSpan.Zero);

    /// <summary>Time tracked today on one project, the running entry included.</summary>
    public TimeSpan Today(long projectId, DateTimeOffset now) =>
        _todayByProject.GetValueOrDefault(projectId) + (Running is { } r && r.ProjectId == projectId ? r.Elapsed(now) : TimeSpan.Zero);

    protected override async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!api.HasToken)
        {
            // Not a crash: stay up, show the reason on the keys, and work once the token is set.
            Unhealthy("No Toggl token. Run: Dockhand secret set toggl");
            LastError = StatusMessage;
            Every(TimeSpan.FromMinutes(1), _ => { if (api.HasToken) Fail(new Exception("Token added")); return Task.CompletedTask; });
            return;
        }
        try
        {
            _projects = (await api.ProjectsAsync(cancellationToken)).ToDictionary(p => p.Id);
        }
        catch (InvalidOperationException ex)
        {
            LastError = ex.Message;
        }
        await SyncAsync(cancellationToken);
        Ready();
        lock (_busy)
            _syncTimer = new Timer(_ => _ = SyncAsync(Stopping), null, Period(_syncMinutes), Period(_syncMinutes));
    }

    protected override Task StopAsync()
    {
        _syncTimer?.Dispose();
        return Task.CompletedTask;
    }

    private static TimeSpan Period(int minutes) => minutes > 0 ? TimeSpan.FromMinutes(minutes) : Timeout.InfiniteTimeSpan;

    /// <summary>Changes how often the service syncs (0 = never); takes effect at once.</summary>
    public void SetSyncMinutes(int minutes)
    {
        minutes = Math.Clamp(minutes, 0, 120);
        lock (_busy)
        {
            if (minutes == _syncMinutes)
                return;
            _syncMinutes = minutes;
            _syncTimer?.Change(Period(minutes), Period(minutes));
        }
    }

    /// <summary>Reads today's entries (one request) and updates every Toggl key.</summary>
    public async Task SyncAsync(CancellationToken ct = default)
    {
        await _busy.WaitAsync(ct);
        try
        {
            Apply(await api.TodayAsync(DateTimeOffset.Now, ct));
            LastError = null;
        }
        catch (InvalidOperationException ex)
        {
            LastError = ex.Message; // keys still work; state is just unknown until the next sync or press
        }
        finally
        {
            _busy.Release();
            NotifyChanged();
        }
    }

    /// <summary>Takes a list of today's entries (newest first) as the current state.</summary>
    internal void Apply(IReadOnlyList<TogglEntry> today)
    {
        Running = today.FirstOrDefault(e => e.IsRunning);
        Last = today.Where(e => !e.IsRunning).MaxBy(e => e.Start ?? DateTimeOffset.MinValue);
        _todayDone = TimeSpan.FromSeconds(today.Where(e => !e.IsRunning).Sum(e => Math.Max(0, e.Duration)));
        _todayByProject = today.Where(e => !e.IsRunning && e.ProjectId is not null).GroupBy(e => e.ProjectId!.Value)
            .ToDictionary(g => g.Key, g => TimeSpan.FromSeconds(g.Sum(e => Math.Max(0, e.Duration))));
        if (Running is not null)
            _workspaceId ??= Running.WorkspaceId;
        var usedToday = today.Where(e => e.ProjectId is not null).Select(e => e.ProjectId!.Value).Distinct().ToList();
        RecentProjects = [.. _projects.Values.Where(p => p.Active)
            .OrderBy(p => usedToday.IndexOf(p.Id) is var i && i < 0 ? int.MaxValue : i)
            .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    internal void SetProjects(IEnumerable<TogglProject> projects) => _projects = projects.ToDictionary(p => p.Id);

    /// <summary>
    /// Stops what is running and starts <paramref name="projectId"/>, or only stops when it is
    /// already running (toggle) or when <paramref name="projectId"/> is null (stop key).
    /// Up to three API calls, matching the original plugin.
    /// </summary>
    public Task SwitchAsync(long? projectId, long? workspaceId, string? description, CancellationToken ct = default) =>
        ChangeAsync(async running =>
        {
            var alreadyThere = running is not null && projectId is not null && running.ProjectId == projectId;
            if (projectId is { } project && !alreadyThere)
                return await api.StartAsync(workspaceId ?? await WorkspaceAsync(ct), project, description, ct);
            return null;
        }, ct);

    /// <summary>Stops the running entry, or starts the last one again (same project and description).</summary>
    public Task StopOrResumeAsync(CancellationToken ct = default) =>
        ChangeAsync(async running =>
        {
            if (running is not null || Last is not { } last)
                return null;
            return await api.StartAsync(last.WorkspaceId, last.ProjectId, last.Description, ct);
        }, ct);

    private async Task ChangeAsync(Func<TogglEntry?, Task<TogglEntry?>> next, CancellationToken ct)
    {
        await _busy.WaitAsync(ct);
        try
        {
            LastError = null;
            var running = await api.CurrentAsync(ct);
            if (running is not null)
            {
                await api.StopAsync(running, ct);
                var stopped = running with { Duration = (long)running.Elapsed(DateTimeOffset.UtcNow).TotalSeconds };
                _todayDone += stopped.Elapsed(DateTimeOffset.UtcNow);
                if (stopped.ProjectId is { } project)
                    _todayByProject = new(_todayByProject) { [project] = _todayByProject.GetValueOrDefault(project) + stopped.Elapsed(DateTimeOffset.UtcNow) };
                Last = stopped;
            }
            Running = null;
            Running = await next(running);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LastError = ex.Message;
            throw;
        }
        finally
        {
            _busy.Release();
            NotifyChanged();
        }
    }

    // ---- project picker (a Toggl knob turns it, the timer key shows it) ----

    private static readonly TimeSpan PickTimeout = TimeSpan.FromSeconds(5);
    private int? _pick;
    private long _pickedAt;

    /// <summary>The project picked with a knob, while the pick is fresh (5 s).</summary>
    public TogglProject? Picked
    {
        get
        {
            var list = RecentProjects;
            if (_pick is not { } i || list.Count == 0 || Environment.TickCount64 - _pickedAt > PickTimeout.TotalMilliseconds)
                return null;
            return list[((i % list.Count) + list.Count) % list.Count];
        }
    }

    /// <summary>Moves the pick; the first turn starts next to the running project.</summary>
    public void MovePick(int ticks)
    {
        if (RecentProjects.Count == 0)
            return;
        var start = Picked is null
            ? Math.Max(0, RecentProjects.ToList().FindIndex(p => p.Id == Running?.ProjectId))
            : _pick!.Value;
        _pick = start + ticks;
        _pickedAt = Environment.TickCount64;
        NotifyChanged();
    }

    /// <summary>Starts the picked project if there is one, else stops or resumes.</summary>
    public Task PressAsync(CancellationToken ct = default)
    {
        var picked = Picked;
        _pick = null;
        return picked is not null ? SwitchAsync(picked.Id, picked.WorkspaceId, null, ct) : StopOrResumeAsync(ct);
    }

    private async Task<long> WorkspaceAsync(CancellationToken ct) => _workspaceId ??= await api.DefaultWorkspaceAsync(ct);
}
