using AjazzDeck.Actions.AiUsage;
using AjazzDeck.Actions.Deck;
using AjazzDeck.Actions.Info;
using AjazzDeck.Actions.Desktop;
using AjazzDeck.Actions.Toggl;
using AjazzDeck.Core;
using Microsoft.Extensions.DependencyInjection;

namespace AjazzDeck.Actions;

/// <summary>
/// Every action id usable in profile.json. Adding your own action = write the class, add one
/// line here. Integrations bring their service and an allowlisted HttpClient.
/// </summary>
public static class DeckActionsRegistration
{
    public static IServiceCollection AddBuiltInActions(this IServiceCollection services)
    {
        // System
        services.AddDeckAction<HotkeyAction>("system.hotkey");
        services.AddDeckAction<TypeTextAction>("system.text");
        services.AddDeckAction<LaunchAction>("system.launch");
        services.AddDeckAction<LaunchAction>("system.url");
        services.AddDeckAction<MediaKeyAction>("media.key");
        services.AddDeckAction<VolumeKnobAction>("media.volume");
        services.AddDeckAction<KnobKeysAction>("knob.keys");

        // Deck
        services.AddDeckAction<PageAction>("deck.page");
        services.AddDeckAction<BrightnessKnobAction>("deck.brightness");
        services.AddDeckAction<MultiAction>("deck.multi");
        services.AddDeckAction<ToggleAction>("deck.toggle");

        // Info
        services.AddDeckAction<ClockAction>("info.clock");

        // AI usage (replaces plugins/ai-usage and its Node helper)
        services.AddSingleton(_ => new ClaudeUsageReader());
        services.AddDeckHttpClient<CopilotQuotaClient>(CopilotQuotaClient.Hosts);
        services.AddDeckService<AiUsageService>();
        services.AddDeckAction<AiUsageAction>("ai.usage");

        // Toggl (replaces plugins/toggl)
        services.AddDeckHttpClient<TogglApi>(TogglApi.Host);
        services.AddDeckService<TogglService>();
        services.AddDeckAction<TogglSwitchAction>("toggl.switch");

        return services;
    }
}
