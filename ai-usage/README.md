# AI Usage – Ajazz Stream Dock plugin

Shows how much of your **GitHub Copilot** premium requests or your **Claude Code** token usage
you have used, as a percentage + progress bar on a key. Press the key to refresh.

Built for the Ajazz AKP03 (Stream Dock software), using the Stream Deck-style plugin SDK.
No build step – plain HTML/JS.

> Status: first draft, not yet tested on a physical device.

## Layout

```
ai-usage/
├── helper/usage-server.js   local data reader (Node)
└── com.lucavoit.aiusage.sdPlugin/
    ├── manifest.json
    ├── images/
    ├── plugin/            background page (websocket, rendering, providers)
    └── propertyinspector/ settings UI
```

## Install

1. Quit the Stream Dock software.
2. Copy `com.lucavoit.aiusage.sdPlugin` into the plugin folder:
   - Windows: `%APPDATA%\HotSpot\StreamDock\plugins\`
   - macOS: `~/Library/Application Support/HotSpot/StreamDock/plugins/`
3. Start the software and drag **AI Usage** onto a key.

(Paths may differ between software versions – check where your installed plugins live.)

## Setup (no login, no API keys)

The plugin itself is sandboxed and cannot read your files, so a tiny helper reads local data and
serves it on `127.0.0.1:47821`. It needs only [Node.js](https://nodejs.org) (no `npm install`):

```
node helper/usage-server.js
```

Start it at login (Windows: Task Scheduler / Startup folder; macOS: Login Items or a LaunchAgent).
If it isn't running, the key shows "Helper not running".

| Provider | Source | Shown |
|----------|--------|-------|
| Claude | Claude Code transcripts in `~/.claude/projects/**/*.jsonl` (also `CLAUDE_CONFIG_DIR`) | Tokens in the current 5-hour window, today, or last 7 days |
| GitHub Copilot | The sign-in VS Code / your editor already stored in `~/.config/github-copilot/` (`%LOCALAPPDATA%\github-copilot` on Windows), falling back to `gh auth token` | Premium requests used vs. your allowance, plus time to reset |

Limitations:

- **Claude** only counts what Claude Code wrote on *this* machine, not claude.ai chat or other
  devices. Anthropic doesn't publish your plan's real limit, so the percentage is relative to a limit
  you enter in the key settings, or by default your own previous peak (a rough gauge, not the real quota).
  Cache-read tokens are excluded. The 5-hour window is estimated the same way `ccusage` does.
- **Copilot** uses the undocumented `api.github.com/copilot_internal/user` endpoint that the editor
  extensions use. It can change without notice, and it reuses your editor's token (the token never
  leaves the helper). If you've never signed in to Copilot on this machine, it reports an error.
- The helper listens on localhost only and exposes just usage numbers.

## Appearance

Pick a **Style** and **Colors** per key in the key settings (rows = color themes, columns = styles):

![styles](docs/styles.png)

| Style | Description |
|-------|-------------|
| Bar | percentage, progress bar, used / limit, time to reset |
| Ring | circular gauge with the percentage inside |
| Big number | just the percentage (or raw count when there is no limit) and time to reset |
| Battery | shows what is *left*, draining as you use it |
| Signal segments | ten-step meter |

Themes: traffic light (green below 70 %, amber 70–90 %, red above), blue, orange, monochrome, light.
Errors (missing credentials, HTTP status) are shown on the key.

## Ideas

- Knob support for cycling through providers
