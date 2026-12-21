using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AjazzDeck.Core.Services;

public enum ServiceState { NotStarted, Starting, Ready, Unhealthy, Stopped }

/// <summary>
/// A long-lived background part that actions depend on: a data reader, an API client with
/// state, a connection to OBS, an external helper process.
/// <para>
/// Dependencies are declared by constructor parameters: a service that takes another
/// <see cref="DeckService"/> in its constructor is started only after that one is ready, and an
/// action that takes a service shows its placeholder until the service is ready.
/// </para>
/// <para>
/// Implement <see cref="StartAsync"/> and call <see cref="Ready"/> once the service can serve
/// callers. If it throws, or you call <see cref="Fail"/>, the host stops it and starts it again
/// with back-off.
/// </para>
/// </summary>
public abstract class DeckService
{
    private readonly object _gate = new();
    private readonly TaskCompletionSource _firstReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<IDisposable> _runResources = [];
    private CancellationTokenSource? _runCts;
    private TaskCompletionSource<Exception>? _failure;
    private Func<Task>? _requestStart;
    private bool _loopUnhealthy;

    public string Name => GetType().Name;

    public ServiceState State { get; private set; }

    /// <summary>Short human-readable status, e.g. the reason a service is unhealthy.</summary>
    public string? StatusMessage { get; private set; }

    public bool IsReady => State == ServiceState.Ready;

    /// <summary>Completes the first time the service reports <see cref="Ready"/>.</summary>
    public Task WhenReady => _firstReady.Task;

    /// <summary>Raised when <see cref="State"/> changes.</summary>
    public event Action<DeckService>? StateChanged;

    /// <summary>Raised when the service's data changed; actions redraw on it.</summary>
    public event Action? Changed;

    /// <summary>Start only when an action that needs it is first pressed, not at login.</summary>
    public virtual bool StartOnFirstUse => false;

    protected ILogger Log { get; private set; } = NullLogger.Instance;

    /// <summary>Cancelled when the current run stops (restart or shutdown).</summary>
    protected CancellationToken Stopping => _runCts?.Token ?? CancellationToken.None;

    /// <summary>Start the service. Call <see cref="Ready"/> when it can serve requests.</summary>
    protected abstract Task StartAsync(CancellationToken cancellationToken);

    /// <summary>Release what <see cref="StartAsync"/> acquired. Loops and watchers stop on their own.</summary>
    protected virtual Task StopAsync() => Task.CompletedTask;

    /// <summary>Starts a lazy service (or waits for a normal one) and returns once it is ready.</summary>
    public Task EnsureStartedAsync() => _requestStart?.Invoke() ?? WhenReady;

    protected void Ready()
    {
        _loopUnhealthy = false;
        SetState(ServiceState.Ready, null);
        _firstReady.TrySetResult();
    }

    /// <summary>Marks the service degraded without restarting it (e.g. a remote API is down).</summary>
    protected void Unhealthy(string reason) => SetState(ServiceState.Unhealthy, reason);

    /// <summary>Stops this run; the host restarts the service with back-off.</summary>
    protected void Fail(Exception reason) => _failure?.TrySetResult(reason);

    protected void NotifyChanged() => Changed?.Invoke();

    /// <summary>
    /// Runs <paramref name="work"/> every <paramref name="interval"/> while the service runs.
    /// Errors mark the service unhealthy until the next successful run; they do not restart it.
    /// </summary>
    protected void Every(TimeSpan interval, Func<CancellationToken, Task> work, bool runNow = false)
    {
        var token = Stopping;
        _ = Task.Run(async () =>
        {
            if (runNow)
                await RunLoopWork(work, token);
            using var timer = new PeriodicTimer(interval);
            try
            {
                while (await timer.WaitForNextTickAsync(token))
                    await RunLoopWork(work, token);
            }
            catch (OperationCanceledException)
            {
            }
        }, CancellationToken.None);
    }

    private async Task RunLoopWork(Func<CancellationToken, Task> work, CancellationToken token)
    {
        try
        {
            await work(token);
            if (_loopUnhealthy)
                Ready();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.LogWarning(ex, "{Service}: periodic work failed", Name);
            _loopUnhealthy = true;
            Unhealthy(ex.Message);
        }
    }

    /// <summary>
    /// Calls <paramref name="onChange"/> when files matching <paramref name="filter"/> change,
    /// debounced, instead of polling. Missing directories are ignored.
    /// </summary>
    protected void Watch(string directory, string filter, Func<Task> onChange, bool recursive = true, TimeSpan? debounce = null)
    {
        if (!Directory.Exists(directory))
        {
            Log.LogInformation("{Service}: not watching {Directory}, it does not exist", Name, directory);
            return;
        }

        var token = Stopping;
        var delay = debounce ?? TimeSpan.FromSeconds(1);
        Timer? timer = null;
        timer = new Timer(_ =>
        {
            if (token.IsCancellationRequested)
                return;
            _ = RunLoopWork(_ => onChange(), token);
        });
        var watcher = new FileSystemWatcher(directory, filter)
        {
            IncludeSubdirectories = recursive,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            EnableRaisingEvents = true,
        };
        FileSystemEventHandler handler = (_, _) => timer.Change(delay, Timeout.InfiniteTimeSpan);
        watcher.Changed += handler;
        watcher.Created += handler;
        watcher.Deleted += handler;
        watcher.Renamed += (_, _) => timer.Change(delay, Timeout.InfiniteTimeSpan);
        lock (_gate)
        {
            _runResources.Add(watcher);
            _runResources.Add(timer);
        }
    }

    // ---- used by ServiceSupervisor ----

    internal void Attach(ILogger log, Func<Task> requestStart)
    {
        Log = log;
        _requestStart = requestStart;
    }

    /// <summary>Runs until <see cref="Fail"/> is called (returns the reason) or the host stops.</summary>
    internal async Task<Exception?> RunAsync(CancellationToken hostToken)
    {
        lock (_gate)
        {
            _runCts = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
            _failure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        SetState(ServiceState.Starting, null);
        await StartAsync(_runCts.Token);
        try
        {
            return await _failure.Task.WaitAsync(hostToken);
        }
        catch (OperationCanceledException) when (hostToken.IsCancellationRequested)
        {
            return null;
        }
    }

    internal async Task StopRunAsync(bool final)
    {
        List<IDisposable> resources;
        lock (_gate)
        {
            resources = [.. _runResources];
            _runResources.Clear();
        }
        try { _runCts?.Cancel(); } catch (ObjectDisposedException) { }
        foreach (var resource in resources)
            resource.Dispose();
        try
        {
            await StopAsync();
        }
        catch (Exception ex)
        {
            Log.LogWarning(ex, "{Service}: stop failed", Name);
        }
        if (final)
            SetState(ServiceState.Stopped, null);
    }

    internal void MarkRestarting(string reason) => SetState(ServiceState.Unhealthy, reason);

    private void SetState(ServiceState state, string? message)
    {
        if (State == state && StatusMessage == message)
            return;
        State = state;
        StatusMessage = message;
        StateChanged?.Invoke(this);
    }
}
