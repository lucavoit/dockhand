using AjazzDeck.Core;
using AjazzDeck.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AjazzDeck.Tests;

public class SupervisorTests
{
    public sealed class Clock
    {
        private int _tick;
        public int Next() => Interlocked.Increment(ref _tick);
    }

    public sealed class SlowBase(Clock clock) : DeckService
    {
        public int ReadyAt { get; private set; }
        protected override async Task StartAsync(CancellationToken ct)
        {
            await Task.Delay(200, ct);
            ReadyAt = clock.Next();
            Ready();
        }
    }

    public sealed class DependsOnBase(SlowBase baseService, Clock clock) : DeckService
    {
        public int StartedAt { get; private set; }
        public SlowBase Base { get; } = baseService;
        protected override Task StartAsync(CancellationToken ct)
        {
            StartedAt = clock.Next();
            Ready();
            return Task.CompletedTask;
        }
    }

    public sealed class Flaky : DeckService
    {
        public int Starts;
        protected override Task StartAsync(CancellationToken ct)
        {
            if (Interlocked.Increment(ref Starts) == 1)
                throw new InvalidOperationException("first start fails");
            Ready();
            return Task.CompletedTask;
        }
    }

    public sealed class Lazy : DeckService
    {
        public bool Started;
        public override bool StartOnFirstUse => true;
        protected override Task StartAsync(CancellationToken ct)
        {
            Started = true;
            Ready();
            return Task.CompletedTask;
        }
    }

    public sealed class CycleA(CycleB b) : DeckService
    {
        public CycleB B { get; } = b;
        protected override Task StartAsync(CancellationToken ct) => Task.CompletedTask;
    }

    public sealed class CycleB : DeckService
    {
        public CycleB(IServiceProvider sp) => _ = sp;
        protected override Task StartAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private static ServiceProvider Build(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddSingleton<Clock>();
        services.AddSingleton<ServiceSupervisor>();
        configure(services);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Dependent_service_starts_only_after_its_dependency_is_ready()
    {
        using var sp = Build(s => s.AddDeckService<DependsOnBase>().AddDeckService<SlowBase>());
        var supervisor = sp.GetRequiredService<ServiceSupervisor>();
        await supervisor.StartAsync(default);
        var dependent = sp.GetRequiredService<DependsOnBase>();
        await dependent.WhenReady.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(dependent.StartedAt > dependent.Base.ReadyAt);
        Assert.Same(dependent.Base, Assert.Single(supervisor.DependenciesOf(dependent)));
        await supervisor.StopAsync(default);
        Assert.Equal(ServiceState.Stopped, dependent.State);
    }

    [Fact]
    public async Task Crashed_service_is_restarted()
    {
        using var sp = Build(s => s.AddDeckService<Flaky>());
        var supervisor = sp.GetRequiredService<ServiceSupervisor>();
        await supervisor.StartAsync(default);
        var flaky = sp.GetRequiredService<Flaky>();
        await flaky.WhenReady.WaitAsync(TimeSpan.FromSeconds(5)); // first back-off is 1 s
        Assert.Equal(2, flaky.Starts);
        await supervisor.StopAsync(default);
    }

    [Fact]
    public async Task Lazy_service_waits_for_first_use()
    {
        using var sp = Build(s => s.AddDeckService<Lazy>());
        var supervisor = sp.GetRequiredService<ServiceSupervisor>();
        await supervisor.StartAsync(default);
        var lazy = sp.GetRequiredService<Lazy>();
        await Task.Delay(100);
        Assert.False(lazy.Started);
        await lazy.EnsureStartedAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(lazy.Started);
        await supervisor.StopAsync(default);
    }

    [Fact]
    public void Missing_dependency_registration_is_reported()
    {
        using var sp = Build(s => s.AddDeckService<DependsOnBase>().AddSingleton<SlowBase>());
        var ex = Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<ServiceSupervisor>());
        Assert.Contains("AddDeckService<SlowBase>", ex.Message);
    }
}
