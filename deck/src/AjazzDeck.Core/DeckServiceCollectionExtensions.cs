using AjazzDeck.Core.Actions;
using AjazzDeck.Core.Configuration;
using AjazzDeck.Core.Runtime;
using AjazzDeck.Core.Security;
using AjazzDeck.Core.Services;
using AjazzDeck.Device;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace AjazzDeck.Core;

public static class DeckServiceCollectionExtensions
{
    /// <summary>
    /// Registers the runtime. Hosted services start in this order on purpose: the device (and its
    /// cached frames) first, then the router, then the services that actions depend on.
    /// </summary>
    public static IServiceCollection AddDeckRuntime(this IServiceCollection services, DeckPaths paths, IHidDeviceSource? deviceSource = null)
    {
        services.TryAddSingleton(paths);
        services.TryAddSingleton(sp => new FrameCache(sp.GetRequiredService<DeckPaths>().FramesDirectory));
        services.TryAddSingleton<ProfileStore>();
        services.TryAddSingleton<ActionRegistry>();
        services.TryAddSingleton<ISecretStore>(_ => SecretStore.CreateDefault());
        if (deviceSource is not null)
            services.TryAddSingleton(deviceSource);
        else
            services.TryAddSingleton<IHidDeviceSource, HidSharpDeviceSource>();

        services.TryAddSingleton<DeviceWatcher>();
        services.TryAddSingleton<ServiceSupervisor>();
        services.TryAddSingleton<DeckRuntime>();
        services.TryAddSingleton<IDeckController>(sp => sp.GetRequiredService<DeckRuntime>());

        services.AddHostedService(sp => sp.GetRequiredService<DeviceWatcher>());
        services.AddHostedService(sp => sp.GetRequiredService<DeckRuntime>());
        services.AddHostedService(sp => sp.GetRequiredService<ServiceSupervisor>());
        return services;
    }

    /// <summary>Makes an action available in profile.json under <paramref name="id"/>.</summary>
    public static IServiceCollection AddDeckAction<TAction>(this IServiceCollection services, string id)
        where TAction : DeckAction
    {
        services.AddSingleton(new DeckActionRegistration(id, typeof(TAction)));
        return services;
    }

    /// <summary>Registers a service that the host starts, health-checks and restarts.</summary>
    public static IServiceCollection AddDeckService<TService>(this IServiceCollection services)
        where TService : DeckService
    {
        services.TryAddSingleton<TService>();
        services.AddSingleton(new DeckServiceRegistration(typeof(TService)));
        return services;
    }

    /// <summary>
    /// A typed HttpClient that may only reach the listed hosts over HTTPS. Use it for every
    /// outbound call so each integration states where it talks to.
    /// </summary>
    public static IHttpClientBuilder AddDeckHttpClient<TClient>(this IServiceCollection services, params string[] allowedHosts)
        where TClient : class =>
        services.AddHttpClient<TClient>(c => c.Timeout = TimeSpan.FromSeconds(15))
            .AddHttpMessageHandler(() => new AllowlistHandler(allowedHosts));
}
