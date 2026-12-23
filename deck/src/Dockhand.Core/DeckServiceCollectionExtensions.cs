using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Connect;
using Dockhand.Core.Popups;
using Dockhand.Core.Rendering;
using Dockhand.Core.Runtime;
using Dockhand.Core.Security;
using Dockhand.Core.Services;
using Dockhand.Device;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Dockhand.Core;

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
        services.TryAddSingleton(sp => new PressStats(sp.GetRequiredService<DeckPaths>().StatsPath));
        services.TryAddSingleton<IConnectApproval, DenyConnectApproval>();
        services.TryAddSingleton<Dockhand.Core.Popups.IDeckOverlay, Dockhand.Core.Popups.NoDeckOverlay>(); // the host replaces it where there is a screen
        services.TryAddSingleton<ConnectHub>();
        services.TryAddSingleton<IExternalActionSource>(sp => sp.GetRequiredService<ConnectHub>());
        services.TryAddSingleton<ActionRegistry>();
        services.TryAddSingleton<ISecretStore>(_ => SecretStore.CreateDefault());
        if (deviceSource is not null)
            services.TryAddSingleton(deviceSource);
        else
            services.TryAddSingleton<IHidDeviceSource, HidSharpDeviceSource>();

        services.TryAddSingleton<DeviceWatcher>();
        services.TryAddSingleton<ServiceSupervisor>();
        services.TryAddSingleton<IPopupDisplay, NoPopupDisplay>();
        services.TryAddSingleton<PopupMenus>();
        services.TryAddSingleton<DeckRuntime>();
        services.TryAddSingleton<IDeckController>(sp => sp.GetRequiredService<DeckRuntime>());
        services.TryAddSingleton<IDeckPages>(sp => sp.GetRequiredService<DeckRuntime>());

        services.AddHostedService(sp => sp.GetRequiredService<DeviceWatcher>());
        services.AddHostedService(sp => sp.GetRequiredService<DeckRuntime>());
        services.AddHostedService(sp => sp.GetRequiredService<ServiceSupervisor>());
        return services;
    }

    /// <summary>Makes an action available in profile.json under <paramref name="id"/>.</summary>
    public static IServiceCollection AddDeckAction<TAction>(this IServiceCollection services, string id,
        string? name = null, string? group = null, string? description = null, ActionPlacement placement = ActionPlacement.Press,
        string? menu = null)
        where TAction : DeckAction
    {
        services.AddSingleton(new DeckActionRegistration(id, typeof(TAction), name, group, description, placement, Menu: menu));
        return services;
    }

    /// <summary>
    /// Adds a kind of menu under <paramref name="id"/>. <paramref name="options"/> is the
    /// <see cref="ISettingOptions"/> to pick its choices from, if they can be limited.
    /// </summary>
    public static IServiceCollection AddPopupMenu<TMenu>(this IServiceCollection services, string id, string name, string description,
        string icon = "list", string? color = null, Type? options = null, Type? keyState = null, Type? entries = null, params PopupMenuLook[] looks) where TMenu : PopupMenu =>
        services.AddSingleton(new PopupMenuRegistration(id, typeof(TMenu), name, description, looks)
        {
            Options = options, KeyState = keyState, Entries = entries, Icon = icon, Color = color is null ? Theme.Accent : KeyCanvas.Color(color),
        });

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
            // Redirects are followed below the allowlist, so they would get around it.
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler(() => new AllowlistHandler(allowedHosts));
}
