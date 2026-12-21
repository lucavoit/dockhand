using AjazzDeck.Core.Services;
using Microsoft.Extensions.Logging;

namespace AjazzDeck.Actions.AiUsage;

public sealed record UsageSnapshot(ClaudeUsage? Claude, string? ClaudeError, CopilotQuota? Copilot, string? CopilotError)
{
    public static readonly UsageSnapshot Empty = new(null, "Loading", null, "Loading");
}

/// <summary>
/// Replaces helper/usage-server.js: no Node, no port, no separate autostart. Claude usage is
/// re-read when transcripts change (file watcher); the Copilot quota is fetched every five
/// minutes and on key press.
/// </summary>
public sealed class AiUsageService(ClaudeUsageReader claude, CopilotQuotaClient copilot) : DeckService
{
    private static readonly TimeSpan CopilotInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CopilotMinGap = TimeSpan.FromSeconds(60); // quota changes slowly
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private DateTimeOffset _copilotFetched = DateTimeOffset.MinValue;

    public UsageSnapshot Current { get; private set; } = UsageSnapshot.Empty;

    protected override async Task StartAsync(CancellationToken cancellationToken)
    {
        ReadClaude();
        await RefreshCopilotAsync(force: true, cancellationToken);
        foreach (var dir in claude.ExistingDirectories)
            Watch(dir, "*.jsonl", () => { ReadClaude(); return Task.CompletedTask; }, debounce: TimeSpan.FromSeconds(2));
        Every(CopilotInterval, ct => RefreshCopilotAsync(force: true, ct));
        Ready();
    }

    /// <summary>Key press: re-read both, Copilot at most once a minute.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        ReadClaude();
        await RefreshCopilotAsync(force: false, ct);
    }

    private void ReadClaude()
    {
        lock (claude)
        {
            try
            {
                Current = Current with { Claude = claude.Read(), ClaudeError = null };
            }
            catch (Exception ex)
            {
                Current = Current with { Claude = null, ClaudeError = ex.Message };
            }
        }
        NotifyChanged();
    }

    private async Task RefreshCopilotAsync(bool force, CancellationToken ct)
    {
        if (!force && DateTimeOffset.Now - _copilotFetched < CopilotMinGap)
            return;
        await _refresh.WaitAsync(ct);
        try
        {
            Current = Current with { Copilot = await copilot.GetQuotaAsync(ct), CopilotError = null };
            _copilotFetched = DateTimeOffset.Now;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.LogInformation("Copilot quota unavailable: {Message}", ex.Message);
            Current = Current with { Copilot = null, CopilotError = ex.Message };
        }
        finally
        {
            _refresh.Release();
        }
        NotifyChanged();
    }
}
