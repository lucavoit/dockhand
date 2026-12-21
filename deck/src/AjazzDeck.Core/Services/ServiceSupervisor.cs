using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AjazzDeck.Core.Services;

/// <summary>Registration record so the supervisor knows which singletons are deck services.</summary>
public sealed record DeckServiceRegistration(Type ServiceType);

/// <summary>
/// Starts every <see cref="DeckService"/> after the services it depends on are ready, in
/// parallel where possible, and restarts failed ones with exponential back-off (1 s … 60 s).
/// </summary>
public sealed class ServiceSupervisor : IHostedService
{
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan HealthyResetsBackoff = TimeSpan.FromMinutes(5);

    private readonly IServiceProvider _provider;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger _log;
    private readonly Dictionary<Type, DeckService> _services = new();
    private readonly Dictionary<DeckService, DeckService[]> _dependencies = new();
    private readonly Dictionary<DeckService, Task> _running = new();
    private readonly object _gate = new();
    private readonly CancellationTokenSource _stopping = new();

    public ServiceSupervisor(IServiceProvider provider, IEnumerable<DeckServiceRegistration> registrations, ILoggerFactory loggers)
    {
        _provider = provider;
        _loggers = loggers;
        _log = loggers.CreateLogger<ServiceSupervisor>();
        foreach (var registration in registrations.DistinctBy(r => r.ServiceType))
            _services[registration.ServiceType] = (DeckService)provider.GetRequiredService(registration.ServiceType);

        foreach (var (type, service) in _services)
        {
            _dependencies[service] = Dependencies.ServiceTypes(type)
                .Select(t => _services.TryGetValue(t, out var dep) ? dep
                    : throw new InvalidOperationException($"{type.Name} depends on {t.Name}, which is not registered. Call AddDeckService<{t.Name}>()."))
                .ToArray();
        }
        ThrowOnCycles();

        foreach (var service in _services.Values)
        {
            var s = service;
            s.Attach(loggers.CreateLogger(s.GetType()), () => EnsureRunning(s));
        }
    }

    public IReadOnlyCollection<DeckService> Services => _services.Values;

    public IReadOnlyList<DeckService> DependenciesOf(DeckService service) => _dependencies[service];

    public Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var service in _services.Values.Where(s => !s.StartOnFirstUse))
            _ = EnsureRunning(service);
        return Task.CompletedTask; // never block host start-up on a slow service
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping.Cancel();
        Task[] running;
        lock (_gate)
            running = [.. _running.Values];
        await Task.WhenAll(running).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Starts the service (and its dependencies) if it is not running; completes when it is ready.</summary>
    private Task EnsureRunning(DeckService service)
    {
        lock (_gate)
        {
            if (!_running.ContainsKey(service) && !_stopping.IsCancellationRequested)
                _running[service] = Task.Run(() => SuperviseAsync(service, _stopping.Token));
        }
        return service.WhenReady;
    }

    private async Task SuperviseAsync(DeckService service, CancellationToken ct)
    {
        try
        {
            var deps = _dependencies[service];
            if (deps.Length > 0)
            {
                _log.LogDebug("{Service} waits for {Dependencies}", service.Name, string.Join(", ", deps.Select(d => d.Name)));
                await Task.WhenAll(deps.Select(EnsureRunning)).WaitAsync(ct);
            }

            var backoff = TimeSpan.FromSeconds(1);
            while (!ct.IsCancellationRequested)
            {
                var started = DateTime.UtcNow;
                string reason;
                try
                {
                    var failure = await service.RunAsync(ct);
                    if (failure is null)
                        break; // host is stopping
                    reason = failure.Message;
                    _log.LogWarning(failure, "{Service} failed", service.Name);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    reason = ex.Message;
                    _log.LogError(ex, "{Service} crashed", service.Name);
                }

                await service.StopRunAsync(final: false);
                if (DateTime.UtcNow - started > HealthyResetsBackoff)
                    backoff = TimeSpan.FromSeconds(1);
                service.MarkRestarting($"{reason} (restarting in {backoff.TotalSeconds:0}s)");
                await Task.Delay(backoff, ct);
                backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, MaxBackoff.Ticks));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            await service.StopRunAsync(final: true);
        }
    }

    private void ThrowOnCycles()
    {
        var state = new Dictionary<DeckService, int>(); // 1 = visiting, 2 = done
        foreach (var service in _services.Values)
            Visit(service, []);

        void Visit(DeckService s, List<string> path)
        {
            if (state.TryGetValue(s, out var mark))
            {
                if (mark == 1)
                    throw new InvalidOperationException($"Service dependency cycle: {string.Join(" -> ", path.Append(s.Name))}");
                return;
            }
            state[s] = 1;
            foreach (var dep in _dependencies[s])
                Visit(dep, [.. path, s.Name]);
            state[s] = 2;
        }
    }
}
