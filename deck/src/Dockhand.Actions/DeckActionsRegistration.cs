using Dockhand.Actions.AiUsage;
using Dockhand.Actions.Deck;
using Dockhand.Actions.Info;
using Dockhand.Actions.Desktop;
using Dockhand.Actions.Media;
using Dockhand.Actions.Popups;
using Dockhand.Actions.ShareNot;
using Dockhand.Actions.Toggl;
using Dockhand.Core;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Popups;
using Microsoft.Extensions.DependencyInjection;

namespace Dockhand.Actions;

/// <summary>
/// Every action id usable in profile.json. Adding your own action = write the class, add one
/// line here. Integrations bring their service and an allowlisted HttpClient.
/// </summary>
public static class DeckActionsRegistration
{
    public static IServiceCollection AddBuiltInActions(this IServiceCollection services)
    {
        // System
        services.AddDeckAction<HotkeyAction>("system.hotkey", "Hotkey", "System", "Presses a shortcut in the window in front.");
        services.AddDeckAction<TypeTextAction>("system.text", "Type text", "System", "Types a text for you.");
        services.AddDeckAction<LaunchAction>("system.launch", "Open app or file", "System", "Opens a program, document or folder.");
        services.AddDeckAction<WebsiteAction>("system.url", "Open website", "System", "Opens a page in your browser.");
        services.AddDeckAction<CloseAction>("system.close", "Close app", "System", "Closes the front window, or a program by name.");
        services.AddDeckAction<ScreenshotAction>("system.screenshot", "Screenshot", "System", "A screenshot of an area, window or screen, or a GIF or MP4 recording. Works with Windows or ShareNot.");
        services.AddDeckAction<PasswordAction>("system.password", "Password", "System", "Types a password that Windows keeps safe.");
        services.AddDeckAction<ScriptAction>("system.script", "PowerShell script", "System", "Runs a script and shows whether it worked.");
        services.AddDeckAction<MouseAction>("mouse.event", "Mouse", "System", "Clicks, scrolls or moves the pointer.");
        services.AddDeckAction<MediaKeyAction>("media.key", "Media key", "Media", "Play/pause, next, previous, mute, volume.");
        services.AddDeckAction<AudioMuteAction>("audio.mute", "Mute toggle", "Media", "Mutes speakers or microphone and shows whether they are muted.");
        services.AddDeckService<NowPlayingService>();
        services.AddSingleton<Dockhand.Core.Configuration.IGroupData, GroupData>();
        services.AddDeckAction<NowPlayingAction>("media.nowPlaying", "Now playing", "Media", "Cover and title of the current song, the app's logo when nothing plays. Press opens the app.", ActionPlacement.Screen);
        services.AddDeckAction<VolumeKnobAction>("media.volume", "Volume", "Media", "Turn for volume, press to mute.", ActionPlacement.Knob);
        services.AddDeckAction<KnobKeysAction>("knob.keys", "Knob hotkeys", "System", "A shortcut for each direction, and one for a press.", ActionPlacement.Knob);

        // ShareNot
        services.AddSingleton<ShareNotClient>();
        services.AddDeckAction<LatestCaptureAction>("sharenot.latest", "Latest capture", "ShareNot", "Your newest ShareNot capture. Press to edit, copy or pin it.", ActionPlacement.Screen, menu: "latestCapture");
        services.AddDeckAction<UseCaptureAction>("sharenot.use", "Use latest capture", "ShareNot", "Edits, copies or pins the newest capture, reads its text or shows its folder.");
        services.AddDeckAction<ReadTextAction>("sharenot.text", "Read text", "ShareNot", "Drag over anything on the screen to get its text.");
        services.AddDeckAction<WorkflowAction>("sharenot.workflow", "ShareNot workflow", "ShareNot", "Runs a workflow you made in ShareNot.");

        // Deck
        services.AddDeckAction<PageAction>("deck.page", "Go to page", "Deck", "Switch page, or go back from a folder.");
        services.AddDeckAction<BrightnessKnobAction>("deck.brightness", "Brightness", "Deck", "Turn to change brightness, press to turn the screen off.", ActionPlacement.Knob);
        services.AddDeckAction<MultiAction>("deck.multi", "Multi action", "Deck", "Runs several actions in order.");
        services.AddDeckAction<ToggleAction>("deck.toggle", "Toggle", "Deck", "Alternates between two actions.");

        // Info
        services.AddDeckAction<ClockAction>("info.clock", "Clock", "Info", "Time and date.", ActionPlacement.Screen);
        services.AddDeckAction<StatsAction>("info.stats", "PC stats", "Info", "CPU, RAM, GPU, temperature, disk or network, as a gauge or a graph. Press opens Task Manager.", ActionPlacement.Screen);
        services.AddDeckAction<TimerAction>("info.timer", "Timer", "Info", "Stopwatch or countdown. Press to start or pause, press twice or hold to reset.");

        // AI usage (replaces the old Stream Dock plugin and its Node helper)
        services.AddSingleton(_ => new ClaudeUsageReader());
        services.AddDeckHttpClient<CopilotQuotaClient>(CopilotQuotaClient.Hosts);
        services.AddDeckService<AiUsageService>();
        services.AddDeckAction<AiUsageAction>("ai.usage", "AI usage", "Info", "Copilot requests or Claude Code tokens as a gauge.", ActionPlacement.Screen);

        // Toggl (replaces the old Stream Dock plugin)
        services.AddDeckHttpClient<TogglApi>(TogglApi.Host);
        services.AddDeckService<TogglService>();
        services.AddSingleton<TogglProjectOptions>();
        services.AddDeckAction<TogglSwitchAction>("toggl.switch", "Toggl project", "Toggl", "Stop the running entry and start this project.");
        services.AddDeckAction<TogglTimerAction>("toggl.timer", "Toggl timer", "Toggl", "The running timer, live. Press stops it or resumes the last one.");
        services.AddDeckAction<TogglKnobAction>("toggl.knob", "Toggl project picker", "Toggl", "Turn or press to open your projects on the screen, turn to pick one, press to start it.", ActionPlacement.Knob, menu: "toggl");

        // Menus: what a key, button or knob can open on the screen
        PopupMenuLook[] looks = [new(ChoiceMenu.List, "List"), new(ChoiceMenu.Dial, "Dial")];
        services.AddPopupMenu<OwnMenu>(DeckMenu.Own, "Your own entries", "Anything a key can do: apps, websites, scripts, hotkeys, text, pages.", looks: looks);
        services.AddPopupMenu<TogglMenu>("toggl", "Toggl projects", "Starts the project you choose.",
            "clock", "#e57cd8", typeof(TogglProjectOptions), looks: looks);
        services.AddPopupMenu<AppListMenu>("app", "App list", "A list that a connected app serves, e.g. its projects. What you pick is sent to the app.",
            "layers", "#38bdf8", null, looks: looks);
        services.AddPopupMenu<SongMenu>("media", "Songs", "Shows what is playing. Turn right for the next song, left for the previous one.", "music", "#4ade80");
        services.AddPopupMenu<CaptureMenu>("capture", "Capture", "Screenshot, GIF, MP4, read text and your ShareNot workflows.", "crop", "#a3e635", keyState: typeof(RecordingKeyState), entries: typeof(CaptureEntries), looks: looks);
        services.AddPopupMenu<LatestCaptureMenu>("latestCapture", "Latest capture", "Edit, copy or pin your newest ShareNot capture.", "image", "#a3e635", entries: typeof(LatestCaptureEntries), looks: looks);
        services.AddPopupMenu<PagesMenu>("pages", "Pages", "All pages of the deck. Goes to the one you choose.", "panels-top-left", PageEntries.Violet, entries: typeof(PageEntries), looks: looks);

        return services;
    }
}
