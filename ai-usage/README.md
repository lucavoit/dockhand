# AI Usage – Ajazz Stream Dock plugin

Shows how much of your **GitHub Copilot** premium requests or your **Claude Code** token usage
you have used, as a percentage + progress bar on a key. Press the key to refresh.

Built for the Ajazz AKP03 (Stream Dock software), using the Stream Deck-style plugin SDK.
No build step – plain HTML/JS.

> Status: first draft, not yet tested on a physical device.

## Layout

```
ai-usage/
├── helper/                  local data reader (Node) + start-hidden.cmd / copilot-login.cmd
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

**Windows autostart:** press `Win+R`, run `shell:startup`, and put a shortcut to
`helper\start-hidden.cmd` there (set the shortcut to run *Minimized* to avoid a brief flash). It starts
the helper with no window and logs to `helper\helper.log`. Starting it twice is harmless.
On macOS use Login Items or a LaunchAgent. If the helper isn't running, the key shows "Helper not running".

| Provider | Source | Shown |
|----------|--------|-------|
| Claude | Claude Code transcripts in `~/.claude/projects/**/*.jsonl` (also `CLAUDE_CONFIG_DIR`) | Tokens in the current 5-hour window, today, or last 7 days |
| GitHub Copilot | A token from the one-time `helper\copilot-login.cmd`, else files from other Copilot clients (`apps.json`/`hosts.json`), else `gh auth token` | Premium requests used vs. your allowance, plus time to reset |

Limitations:

- **Claude** only counts what Claude Code wrote on *this* machine, not claude.ai chat or other
  devices. Anthropic doesn't publish your plan's real limit, so the percentage is relative to a limit
  you enter in the key settings, or by default your own previous peak (a rough gauge, not the real quota).
  Cache-read tokens are excluded. The 5-hour window is estimated the same way `ccusage` does.
- **Copilot**: VS Code keeps its GitHub sign-in in encrypted storage, so it can't be read from disk.
  Run `helper\copilot-login.cmd` once (GitHub device login: open the link, type the code). The token is
  saved in `~/.ai-usage-helper.json` and only ever sent to GitHub. The quota comes from the
  undocumented `api.github.com/copilot_internal/user` endpoint that the editor extensions use, which can
  change without notice.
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
