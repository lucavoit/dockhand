using AjazzDeck.Core.Services;

namespace AjazzDeck.Actions.Toggl;

/// <summary>
/// Shared Toggl state for all project keys. The free plan allows ~30 calls/hour, so nothing is
/// polled: the running entry is fetched once at start and then only updated by key presses.
/// Because every switch goes through here, all keys can show which project is running.
/// </summary>
public sealed class TogglService(TogglApi api) : DeckService
{
    private readonly SemaphoreSlim _busy = new(1, 1);
    private long? _workspaceId;

    public TogglEntry? Running { get; private set; }

    public string? LastError { get; private set; }

    protected override async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!api.HasToken)
        {
            // Not a crash: stay up, show the reason on the keys, and work once the token is set.
            Unhealthy("No Toggl token. Run: AjazzDeck secret set toggl");
            LastError = StatusMessage;
            Every(TimeSpan.FromMinutes(1), _ => { if (api.HasToken) Fail(new Exception("Token added")); return Task.CompletedTask; });
            return;
        }
        try
        {
            Running = await api.CurrentAsync(cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            LastError = ex.Message; // keys still work; state is just unknown until the next press
        }
        Ready();
        NotifyChanged();
    }

    /// <summary>
    /// Stops what is running and starts <paramref name="projectId"/>, or only stops when it is
    /// already running (toggle) or when <paramref name="projectId"/> is null (stop key).
    /// Up to three API calls, matching the original plugin.
    /// </summary>
    public async Task SwitchAsync(long? projectId, long? workspaceId, string? description, CancellationToken ct = default)
    {
        await _busy.WaitAsync(ct);
        try
        {
            LastError = null;
            var running = await api.CurrentAsync(ct);
            var alreadyThere = running is not null && projectId is not null && running.ProjectId == projectId;
            if (running is not null)
                await api.StopAsync(running, ct);
            Running = null;

            if (projectId is { } project && !alreadyThere)
            {
                var ws = workspaceId ?? (_workspaceId ??= await api.DefaultWorkspaceAsync(ct));
                Running = await api.StartAsync(ws, project, description, ct);
            }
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
}
