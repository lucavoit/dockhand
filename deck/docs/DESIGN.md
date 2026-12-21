# Dockhand: a personal replacement for the Ajazz Stream Dock software

Status: **v2**, personal use (2026-12-21). The scaffold in `deck/` implements this; where they differ, the code and `deck/README.md` win.
Hardware: Ajazz **AKP03** family (6 display keys, 3 plain buttons, 3 knobs with push), as targeted by [dockhand](https://github.com/lucavoit/dockhand). Platform: **Windows**.

## 1. What this is for

One person, one deck, one PC. That removes most of what made v1 of this doc big: there is no marketplace, no third-party plugin compatibility to promise, and no installer for strangers. What is left:

| Requirement | What it means in the design |
|---|---|
| **Easy to extend** | A new action is one C# class in the repo. No manifest, no WebSocket boilerplate, no property-inspector HTML unless you want it. |
| **Performant** | One small background process. Nothing polls. Key images are only re-encoded and re-sent when they actually change. |
| **Actions that need a service running first** | Services are first-class: an action declares what it depends on, the host starts those services in order at login and keeps them healthy, and the key shows a "starting" state until they are ready (§5). |
| **Keys light up immediately** | Last-known key images are cached on disk and pushed to the device the moment it is opened, before any action or service has loaded (§6). |
| **Fewer third-party plugins** | Common actions are built in. Only your own code runs, all in one repo you control; secrets go to Windows Credential Manager, not plugin settings files (§8). |

Non-goals: Linux/macOS, other Ajazz models (they stay possible because the device layer is table driven), firmware updates, running Elgato/StreamDock plugins.

## 2. What your current plugins taught us

Your two plugins in `dockhand` show the pain points of the official software clearly:

- **`ai-usage` needs a separate helper process.** The Stream Dock plugin runs as an HTML page in a sandbox that cannot read files, so a Node server (`helper/usage-server.js`) has to be started separately (Startup folder + `start-hidden.cmd`) and talked to over `127.0.0.1:47821`. If it is not running the key says "Helper not running". In the new design that helper becomes an in-process service with no port, no Node and no separate autostart.
- **Both plugins hand-roll the same boilerplate**: WebSocket connect/register, a `keys[context]` map, `willAppear`/`willDisappear` bookkeeping, timers, and drawing on a 144×144 canvas that gets sent as a PNG data URL and then shrunk to 60×60 JPEG by the host. The new API removes all of that.
- **Secrets sit in plugin settings.** The Toggl token is stored in the Stream Dock settings in plain text; the Copilot token in `~/.ai-usage-helper.json`.
- **Rate limits shape the UI.** Toggl's free plan allows ~30 calls/hour, so the plugin never polls. The new host keeps that rule (no polling) but adds a shared, cached "current entry" that all Toggl keys can use, so a running-state indicator becomes affordable (§7).

## 3. Device protocol (AKP03 family)

Reverse engineered by the open-source Rust crates [mirajazz](https://github.com/4ndv/mirajazz) (v0.16) and [ajazz-sdk](https://github.com/mishamyrt/ajazz-sdk) (v0.2.1); values below are from their source. Mirabox does not publish a spec. The protocol is small: a port to C# is roughly 400 lines.

### 3.1 Transport and identity

- USB HID, vendor interface **usage page `0xFFA0`, usage `0x0001`**. Open only that interface.
- Output reports: report ID `0x00` + **1024-byte** payload, zero padded. Input reports: 512 bytes.
- Firmware version: feature report `0x01`.

| Variant | VID | PID | Protocol | Key image | Key-up events |
|---|---|---|---|---|---|
| AKP03 | `0x0300` | `0x1001` | v2 | 60×60 JPEG | no |
| AKP03R | `0x0300` | `0x1003` | v2 | 60×60 JPEG | no |
| AKP03E | `0x0300` | `0x3002` | v3 | 60×60 JPEG | yes |
| AKP03R rev 2 | `0x0300` | `0x3003` | v3 | 64×64 JPEG, rotated 90° | yes |

Boot logo: 320×240 JPEG, rotated 90°. Which variant you have decides whether hold/long-press can work (see Q1).

### 3.2 Commands (host → device)

Every command starts with `00 43 52 54 00 00` (`\0CRT\0\0`) and an ASCII verb:

| Verb | Bytes after header | Meaning |
|---|---|---|
| `DIS` | `44 49 53` | Wake/initialise display. Send first. |
| `LIG` | `4C 49 47 00 00 <pct>` | Brightness 0–100. |
| `CONNECT` | `43 4F 4E 4E 45 43 54` | Keep-alive; without it the device falls back to its idle screen. |
| `CLE` | `43 4C 45 00 00 00 <key+1 \| FF>` | Clear one key or all. v2+ needs this explicitly to blank the screen. |
| `BAT` | `42 41 54 00 00 <len_hi> <len_lo> <key+1>` | Announce a key image of `len` bytes, then stream the JPEG in 1024-byte chunks (report ID `00` + data, zero padded). |
| `STP` | `53 54 50` | Commit pending images. Send several `BAT`s, then one `STP`. |
| `LOG` | `4C 4F 47 00 00 <len_hi> <len_lo>` | Upload boot logo, streamed like `BAT`. |
| `HAN` | `48 41 4E` | Sleep (screen off). |
| `CLE … DC` + `HAN` | `43 4C 45 00 00 44 43` | Clean disconnect. |
| `MOD` | `4D 4F 44 00 00 <0x30+mode>` | Device mode; some firmware needs it before other commands. |
| `LBLIG` / `SETLB` | `4C 42 4C 49 47 <pct>` / `53 45 54 4C 42 (r g b)×n` | Knob LED brightness / colours, on models that have LEDs. |

### 3.3 Input (device → host)

- Valid reports start with `ACK` (`41 43 4B`). **Byte 9** is the control, **byte 10** the state (1 down / 0 up, v3 only).
- `0x01–0x06` display keys; `0x25`, `0x30`, `0x31` the three plain buttons.
- Knob turns: `0x90/0x91` (knob 0 CCW/CW), `0x50/0x51` (knob 1), `0x60/0x61` (knob 2). Knob presses: `0x33`, `0x35`, `0x34`.

### 3.4 Budget

A 60×60 JPEG at good quality is about 2–4 KB, i.e. 2–4 packets. All six keys are ~20 packets, a few milliseconds over USB. Refreshing the whole deck is cheap; what costs time in practice is waiting on things *before* the upload (see §6).

## 4. Architecture

```
            Windows logon
                 │  Task Scheduler "At log on", no delay
                 ▼
┌───────────────────────── deckd.exe (one process, tray icon) ─────────────────────────┐
│                                                                                       │
│  Device layer ──────► input events ──► Router ──► Action instances (your C# classes)   │
│  (HID read/write,                       ▲  │              │ depend on                  │
│   keep-alive,                           │  │              ▼                            │
│   hot-plug,                       profile.json        Services (your C# classes):      │
│   frame cache)  ◄── frames ── Renderer ◄──┘           started in dependency order,     │
│                                                       health-checked, restarted        │
│  Control endpoint (named pipe): deckctl reload / page / brightness / logs              │
└───────────────────────────────────────────────────────────────────────────────────────┘
```

Everything runs in **one per-user process** built on the .NET Generic Host. It is per-user, not a Windows Service, because actions such as hotkeys, launching apps and media keys need the desktop session.

| Component | Responsibility |
|---|---|
| **Device layer** | Opens the AKP03 by VID/PID + usage page. One reader thread blocks on input reports (no polling); one writer drains a channel. Sends keep-alive on a timer. Reconnects on unplug, resume from sleep, or a USB reset. Owns the on-disk frame cache (§6). |
| **Router** | Maps a control (`key 1–6`, `button 1–3`, `knob 1–3`) on the current page to an action instance. Pages and folders live in `profile.json`. |
| **Actions** | Your classes. They receive typed events and call `Key.Draw(...)`, `Key.SetTitle(...)`, `Key.Flash(ok/alert)`. |
| **Services** | Long-lived background parts that actions depend on (usage reader, Toggl client, OBS connection, …). See §5. |
| **Renderer** | SkiaSharp. Draws title, icon, colours and progress bars straight at device size (60×60 or 64×64), applies the variant's rotation, encodes JPEG. Skips unchanged frames by content hash. |
| **Config** | `profile.json` (layout + per-key settings) is watched; saving it applies live. Secrets are referenced by name and stored in Windows Credential Manager. |
| **Control endpoint** | A named pipe that only your user can open, for `Dockhand ctl` and the editor (live key images, simulated presses, page and brightness). |

## 5. Services that must start before actions

This is the main thing the official software cannot do. In the new host a **service** is a class with a lifecycle and a readiness signal:

```csharp
public sealed class AiUsageService : DeckService
{
    public UsageSnapshot Current { get; private set; } = UsageSnapshot.Empty;

    protected override async Task StartAsync(CancellationToken ct)
    {
        Current = await UsageReader.ReadAsync(ct);               // the logic from usage-server.js
        Watch(UsageReader.TranscriptDirs, OnTranscriptsChanged); // file watcher, no polling
        Every(TimeSpan.FromMinutes(5), RefreshCopilotAsync);     // remote quota only
        Ready();                                                 // dependents may now run
    }

    private async Task OnTranscriptsChanged() { Current = await UsageReader.ReadAsync(); Changed(); }
}
```

```csharp
[Action("ai.usage")]
public sealed class AiUsageAction(AiUsageService usage) : DeckAction<AiUsageSettings>
{
    public override Task OnAppearAsync() { usage.Changed += Redraw; return Task.CompletedTask; }
    public override Task OnKeyDownAsync() => usage.RefreshAsync();
    public override void Render(KeyCanvas c) => /* draw usage.Current */;
}
```

What the host does with this:

1. **Dependency graph.** Constructor parameters of an action (and of a service) are its dependencies. The host builds the graph at start-up, rejects cycles, and starts independent services in parallel.
2. **Readiness, not just "started".** A service calls `Ready()` when it can serve requests, for example after it has connected or loaded its first snapshot. Until then, every key that depends on it shows its **placeholder frame**: the cached frame from last time, with a small "starting" dot. Key presses are queued (with a timeout) or rejected with an alert flash, chosen per action.
3. **Health and restart.** If a service throws or reports `Unhealthy`, the host restarts it with back-off (1 s → 2 s → … → 60 s) and its keys show a warning state. Logs land in `%LOCALAPPDATA%\Dockhand\logs`.
4. **External processes as services.** When something really has to be a separate program (a Python script, a vendor tool, a local server), `ProcessService` wraps it: start hidden, wait for a TCP port or HTTP health URL, restart on exit, stop it when the deck stops. This replaces `start-hidden.cmd` + Startup-folder shortcuts.
5. **Lazy services.** A service can be marked `StartOnFirstUse` so heavy integrations only start when you press the key.

## 6. Keys light up immediately

Why the keys stay dark today can't be measured from here, but it follows from how the official software works. The device shows its idle screen until the host software has (1) started, which is late if it is launched from the Startup folder, which Windows delays; (2) started each plugin's HTML runtime; (3) waited for each plugin to receive `willAppear`, fetch its data, draw a canvas and send a PNG; and (4) converted and uploaded that image. A slow plugin, or a helper that is not running yet, leaves its key black.

The new host removes every one of those waits from the first frame:

1. **Start early.** Register `deckd.exe` with Task Scheduler "At log on" (no delay, above-normal priority) instead of the Startup folder. It is a single native-AOT executable, so start-up is tens of milliseconds, not a browser runtime.
2. **Frame cache on disk.** Every frame sent to the device is also written to `%LOCALAPPDATA%\Dockhand\frames\<page>\<control>.jpg` already encoded and rotated. On connect the host sends `DIS`, `LIG`, then all cached frames and one `STP`, **before any action or service is constructed**. Expected time from process start to lit keys: well under 100 ms after USB enumeration.
3. **Static first render.** Each action also has a cheap synchronous `RenderPlaceholder()` from its settings alone (icon, label, colour), used when no cached frame exists yet, for example after you change the profile.
4. **Live data replaces it.** When services are ready and actions draw real content, only frames whose hash changed are uploaded.
5. **Re-push on every reconnect.** Resume from sleep, monitor/USB hub power cycling, or unplugging all trigger the same fast path. Many "keys are dark after wake" problems are the host not noticing the device reset; the device layer treats any write failure or a missing keep-alive ACK as a reconnect.
6. **Boot logo (optional).** The 320×240 boot logo can be set to a picture of your main page, so even before Windows logs in, the deck shows your layout instead of the Ajazz logo.

## 7. Built-in actions (to replace third-party plugins)

Built in, so they need no plugins:

| Group | Actions |
|---|---|
| System | Hotkey / key sequence, type text, launch app or file, open URL, run command (hidden), lock PC, sleep display |
| Media & audio | Play/pause/next/previous, volume up/down/mute on a knob, switch default audio device, mic mute toggle with state on the key |
| Deck | Page next/prev/go to, folder, brightness on a knob, multi-action (sequence with delays), toggle action (two states) |
| Info | Clock/date, timer/stopwatch, CPU/RAM gauge |
| Yours, ported | **AI usage** (Claude + Copilot, all five styles and themes), **Toggl switch project** (now with an optional shared "current entry" so keys can show which project is running, refreshed only on press and at most every few minutes to respect the free-plan limit) |
| Integrations, add when needed | OBS (obs-websocket), Home Assistant (REST/WebSocket), Spotify, Teams/Discord mute. Each is a service + a few actions in the same repo. |

Knob mapping is first-class: any action can override `OnTurnAsync(int ticks)` and `OnKeyDownAsync()` for the knob press.

## 8. Safety

- **Only your code runs.** No plugin downloads, no marketplace, no runtime that loads other people's code. Everything is one solution in your repo, reviewed by you and built by you.
- **Secrets** (Toggl token, Copilot token, Home Assistant token) are stored in **Windows Credential Manager** (DPAPI-protected, per user) and referenced by name in `profile.json`, so the profile is safe to commit or sync.
- **Outbound network per service.** Each service declares the hosts it talks to (`api.track.toggl.com`, `api.github.com`); the shared `HttpClient` refuses anything else. This is a guard rail against mistakes, not a sandbox.
- **No open ports.** The control endpoint is a named pipe with a user-only ACL. The old helper's `127.0.0.1:47821` HTTP server and its `Access-Control-Allow-Origin: *` header (any web page in your browser could read your usage numbers) go away.
- **Run as a normal user.** Nothing needs admin; the only privileged step is the one-time Task Scheduler entry.

## 9. Language choice

| | C# / .NET 10 (recommended) | Rust |
|---|---|---|
| Your familiarity | High: your other projects (InstallKit, Blazor components, xUnit tooling) are .NET | Lower |
| "Service starts before action" | Built into the Generic Host and dependency injection (`IHostedService`, constructor injection, health checks) | Has to be built by hand on tokio |
| Protocol | Port ~400 lines from mirajazz to C# over HidSharp or HidApi.Net | Use mirajazz directly |
| Footprint | Native AOT: single exe, fast start, ~20–40 MB RAM | ~5–15 MB RAM |
| Rendering | SkiaSharp | tiny-skia |
| Writing a new action | Add a class, `dotnet watch` restarts the host in about a second | Add a module, recompile |

The extra memory of .NET does not matter for one background app on your own PC, while the extensibility and lifecycle features matter every time you add an action. **Recommendation: C# / .NET 10 with Native AOT.** If AOT gets in the way of reflection-based registration, use a source generator for action/service registration, which your BuilderGenerator work already covers.

## 10. Extending it

```
Dockhand/
  src/Dockhand.Device/        HID protocol, frame cache, reconnect
  src/Dockhand.Host/          Generic Host, router, renderer, deckctl pipe, tray
  src/Dockhand.Actions/       built-in actions + services
  src/Dockhand.Actions.Mine/  your own: AiUsage, Toggl, …
  profile.json
```

Adding an action is one file: a settings record, a class deriving from `DeckAction<TSettings>`, and one `AddDeckAction<T>("id")` line. Settings are edited in `profile.json` (with a generated JSON schema for autocomplete in VS Code/Rider). The editor (`Dockhand edit`, an Avalonia window in its own process) builds each action's form from its settings class and writes `profile.json`; the running deck reloads it. The deck process itself never loads the UI framework, and its tray icon is plain Win32.

For development, a **virtual deck** window (WPF or a console preview) shows the six keys and three knobs, so actions can be built and tested without the hardware.

## 11. Milestones

1. **Spike (one evening).** Console app: open the AKP03, push six coloured frames, log presses and knob turns with timestamps. Confirms the variant (PID), image size/rotation, key-up support and keep-alive interval.
2. **Instant-on core.** Device layer with frame cache, reconnect on sleep/unplug, Task Scheduler registration. Measure logon → lit keys.
3. **Host + API.** Router, `profile.json` with live reload, `KeyAction`/`KnobAction`, `DeckService` with readiness and restart, placeholder states.
4. **Built-ins.** System, media, deck and info actions.
5. **Port your plugins.** AI usage (helper merged in as a service) and Toggl (token to Credential Manager).
6. **Polish.** Tray icon, `deckctl`, virtual deck, optional boot logo, optional settings UI.

## 12. Open questions

- **Q1. Exact model.** AKP03, AKP03R, AKP03E or AKP03R rev 2? The PID decides whether key-up (hold, push-to-talk) is possible. Device Manager → the HID device → Details → Hardware IDs shows `VID_0300&PID_xxxx`.
- **Q2. Which third-party plugins do you use today?** Those are the built-ins to do first.
- **Q3. Which services must start first** beyond the AI-usage helper? The plugins repo shows only that one; if there are others (scripts, local servers, apps that must be running), they shape the `ProcessService` features.
- **Q4. Where should the code live?** A new private repo, a folder in `dockhand`, or `idea-playground`.
- **Q5. Coexistence.** Will the official software be uninstalled, or must `deckd` detect it and step aside? Both cannot own the HID device at once.
- **Q6. Keep-alive interval and sleep behaviour** need measuring on your device (milestone 1).

## Sources

- mirajazz 0.16.0 source and README (protocol versions, commands, AKP03 example): <https://github.com/4ndv/mirajazz>
- ajazz-sdk 0.2.1 source (device table, command codes, input parser): <https://github.com/mishamyrt/ajazz-sdk>
- OpenDeck (reference for how others solved this, GPL-3.0): <https://github.com/nekename/OpenDeck>
- Mirabox StreamDock Plugin SDK (what the official plugin model looks like): <https://github.com/MiraboxSpace/StreamDock-Plugin-SDK>
- Your plugins: <https://github.com/lucavoit/dockhand> (`ai-usage`, `toggl`)
