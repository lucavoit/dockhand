# Dockhand

A small Windows background app that replaces the Ajazz Stream Dock software for the **AKP03 family**
(6 display keys, 3 buttons, 3 knobs). One process, no plugin runtime, no browser engine. Design and
reasoning: [docs/DESIGN.md](docs/DESIGN.md).

> **Status: stage one scaffold, not yet run on real hardware.** The USB protocol is ported from
> the open-source mirajazz / opendeck-akp03 drivers and covered by tests against a fake device.
> The exact AKP03 variant (and so image size/rotation and key-up support) still has to be
> confirmed: see [First run on the hardware](#first-run-on-the-hardware).

## What it does

- **Keys light up immediately.** The last image of every key is cached on disk and sent the moment
  the deck is opened, before any action or service loads. The app starts from Task Scheduler at
  logon with no delay, and re-sends everything after sleep, unplugging or a USB reset.
- **Services start before the actions that need them.** An action names the services it needs as
  constructor parameters. They start in dependency order, restart with back-off when they crash,
  and the key shows a placeholder with a status dot until they are ready.
- **Built-in actions** instead of third-party plugins (table below), plus your two plugins ported:
  `ai.usage` (with the Node helper folded in as a service) and `toggl.switch`.
- **Only your code runs.** Tokens live in Windows Credential Manager, every HTTP client has a host
  allowlist, and the only control endpoint is a named pipe that only your user can open.

## Layout

```
deck/
  src/Dockhand.Device/    USB HID protocol, device table, connection threads, frame cache
  src/Dockhand.Core/      the extension API (DeckAction, DeckService, KeyCanvas) and the runtime
  src/Dockhand.Actions/   built-in actions, AI usage, Toggl
  src/Dockhand.Host/      Dockhand.exe: host, CLI verbs, autostart, control pipe
  installer/               MSI via InstallKit
  tests/                   unit + end-to-end tests with a fake deck
  profile.example.json     copied to %APPDATA%\Dockhand\profile.json on first run
```

## Build, test, run

Needs the .NET 10 SDK.

```powershell
cd deck
dotnet test --solution Dockhand.slnx
dotnet run --project src/Dockhand.Host            # quit the Stream Dock software first
```

Installer (Windows only, WiX is fetched as a local dotnet tool):

```powershell
dotnet tool restore
dotnet build installer/Dockhand.Installer -c Release -p:Version=0.1.0 -p:InstallKitBuildOnBuild=true
# -> installer/Dockhand.Installer/bin/installer/Release/Dockhand.msi
```

The MSI installs `Dockhand.exe` (self-contained, single file) to Program Files, registers the logon
task for all users, starts the deck for you, and removes the task on uninstall. 
CI (`.github/workflows/ci.yml`) builds and tests on Windows and Linux for every push to main and every
PR, and attaches the MSI as a build artifact. To publish a release, push a tag such as `v0.2.0`:
`release.yml` tests, builds `Dockhand-0.2.0-x64.msi` and creates a GitHub release with it.

## First run on the hardware

1. Quit the Stream Dock software (both can't own the device).
2. `Dockhand detect` prints the deck's USB id and which model it was matched to.
3. `Dockhand test` numbers the six keys and prints every press, release and knob turn with a
   timestamp. Check that each number is upright with "▲ top" at the top, that the numbers run
   left to right, top to bottom, and whether releases (`Up`) show up at all.
4. If anything is off, fix the model's entry in `src/Dockhand.Device/DeviceModel.cs`
   (image size, rotation, mirroring) or pin a model with `"model": "<id>"` in the profile.

## Profile

`%APPDATA%\Dockhand\profile.json` (comments allowed). Saving it applies the change at once.

```jsonc
{
  "brightness": 70,
  "sleepAfterMinutes": 0,
  "pages": {
    "main": {
      "keys":    [ { "action": "ai.usage", "settings": { "provider": "claude", "style": "ring" } }, null, … ],
      "buttons": [ { "action": "media.key", "settings": { "key": "playPause" } }, … ],
      "knobs":   [ { "action": "media.volume" }, … ]
    }
  }
}
```

| Action | Where | Settings |
|---|---|---|
| `system.hotkey` | key/button | `keys: ["Ctrl+Shift+M", …]`, `delayMs`, `label`, `color`, `icon` |
| `system.text` | key/button | `text` |
| `system.launch`, `system.url` | key/button | `path`, `arguments`, `workingDirectory`, `hidden` |
| `media.key` | key/button | `key`: playPause, next, previous, stop, mute, volumeUp, volumeDown |
| `media.volume` | knob | `step`; press mutes |
| `knob.keys` | knob | `clockwise`, `counterClockwise`, `press` (hotkeys) |
| `deck.page` | key/button | `page`: a name, `next`, `previous`, `back` |
| `deck.brightness` | knob | `step`; press turns the screen off/on |
| `deck.multi` | key/button | `steps: [{ action, settings, delayMs }]` |
| `deck.toggle` | key/button | `on`, `off` (each `{ action, settings }`), `onLabel`, `offLabel` |
| `info.clock` | key | `format`, `dateFormat` |
| `ai.usage` | key | `provider` (claude, copilot), `claudeMetric`, `claudeLimit`, `style`, `theme`: same as the old plugin |
| `toggl.switch` | key | `projectId` (empty = stop key), `workspaceId`, `projectName`, `projectColor`, `description`, `label`, `icon` |

## CLI

```
Dockhand                          run (what the logon task starts)
Dockhand start                    run in the background and return
Dockhand detect | test            hardware check
Dockhand ctl status               page, brightness, every key's action, every service's state
Dockhand ctl page <name> | next | prev | brightness <n> | sleep | wake | reload | quit
Dockhand secret set toggl         API token -> Windows Credential Manager
Dockhand copilot-login            one-time GitHub device login for the Copilot quota
Dockhand toggl projects           project ids and colours to paste into the profile
Dockhand autostart enable|disable [--all-users]
```

Logs: `%LOCALAPPDATA%\Dockhand\logs`. Cached frames: `%LOCALAPPDATA%\Dockhand\frames`.

## Adding an action

```csharp
public sealed class PingSettings { public string Host { get; set; } = "1.1.1.1"; }

public sealed class PingAction : DeckAction<PingSettings>
{
    private long? _ms;

    public override async Task OnKeyDownAsync()
    {
        using var ping = new System.Net.NetworkInformation.Ping();
        _ms = (await ping.SendPingAsync(Settings.Host)).RoundtripTime;
        Redraw();
    }

    public override void Render(KeyCanvas c)
    {
        c.Clear(Theme.Background);
        c.Text(_ms is null ? "ping" : $"{_ms} ms", KeyCanvas.Center, 84, 30, Theme.Text, FontWeight.Bold);
    }
}
```

Then one line in `DeckActionsRegistration.cs`: `services.AddDeckAction<PingAction>("net.ping");`.
Draw on a 144×144 canvas; it is scaled and rotated for the device. `Redraw()` is cheap: a frame is
only uploaded when its pixels changed.

## Adding a service

Derive from `DeckService`, do the work in `StartAsync`, call `Ready()`, and register it with
`services.AddDeckService<T>()`. Helpers: `Every(interval, work)` for periodic work,
`Watch(dir, filter, onChange)` instead of polling, `NotifyChanged()` to make dependent keys
redraw, `Fail(ex)` to get restarted. `StartOnFirstUse` delays start until a key needs it.
For a separate program (script, local server), derive from `ProcessService` and set `FileName`,
`Arguments` and `HealthPort` or `HealthUrl`.

## Not done yet

- Verified on real hardware (tomorrow): image size, rotation, key-up, keep-alive interval.
- Mic mute with state, audio device switching, OBS/Home Assistant integrations.
- A settings UI; for now the profile is edited as JSON (stage two can add one over the control pipe).
- Stage two: a tray icon with virtual buttons for when the deck is unplugged. The runtime already
  runs without a device (actions, services and pages are live; only uploads are skipped), so a
  tray host can drive `DeckRuntime` the same way the USB input does.
