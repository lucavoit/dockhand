<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="deck/docs/brand/dockhand-logo-dark.svg">
    <img alt="Dockhand" src="deck/docs/brand/dockhand-logo-light.svg" height="72">
  </picture>
</p>

# Dockhand

A small Windows app that runs an Ajazz Stream Dock (AKP03 family: six display keys, three buttons,
three knobs) without the official software. One process, no plugin runtime, no browser engine.

> **For research purposes only.** This is a personal, unofficial project. It is not affiliated with,
> endorsed by or supported by Ajazz, Mirabox, Elgato, GitHub, Anthropic or Toggl. Device protocol
> details come from public open-source projects. Some features use undocumented, unofficial
> endpoints that may change or break at any time. Use at your own risk; no warranty of any kind.

![The Dockhand editor](deck/docs/images/editor.png)

## Feature tour

### Keys that are ready when you are
The last picture of every key is cached on disk and sent to the deck as soon as it opens, before any
action loads. Start at logon, wake from sleep, replug the cable: the keys are back at once. Actions
that need a service (a login, a sync, a helper process) get it started first, in order, and restarted
if it crashes. Until it's up, the key shows a placeholder instead of a dead square.

![A deck with usage gauges, a timer, a clock and page keys](deck/docs/images/deck.png)

### Editor made for dragging
Drag a tile from the shelf onto a key: the top of the key sets its picture, the bottom sets what a
press does, the middle sets both. Move, swap, copy and paste keys, undo and redo everything, record
a shortcut by pressing it. The first start walks you through it, with or without a dock plugged in.

### One picture across several keys
Merge neighbouring keys into one big display (a clock over three keys, a CPU/RAM/GPU row, a cover
image over six) while every key keeps its own action. Built-in layouts keep every digit and word
inside a single key, so nothing is cut by the gaps.

![Clock, PC stats, now playing and text spread over groups of keys](deck/docs/images/groups.png)

### Knob menus
Press a key or knob and a menu opens on the keys: turn a knob to choose, press (or wait) to pick.
Ready-made ones switch Toggl projects and skip songs; you can build your own for anything.

![Project lists, a dial, and a now-playing menu](deck/docs/images/knob-popups.png)

### Now playing
Title, cover, progress ring, vinyl, ticker, bars and more, in three key styles (modern, glass,
cartoon). Works with Spotify and other players that report to Windows.

![Ten looks for the now-playing key in three styles](deck/docs/images/now-playing.png)

### Usage and time tracking at a glance
Claude Code and GitHub Copilot usage as ring, bar, big number, battery or segments, in five colour
themes. A Toggl timer key that ticks every second and replaces the mini timer window, plus a knob
that picks the project. Stopwatch and countdown keys, PC stats (CPU, RAM, GPU, temperature, disk,
network), a clock.

![Usage key styles and themes](deck/docs/images/ai-usage.png)

### Screensaver and sleep
A picture or GIF spread over all keys like a wallpaper, with an optional clock. It starts after
idle time or when Windows locks (keys ignore presses while locked), and unlocking brings everything
back immediately.

### Make it yours
Three key styles (modern, glass, cartoon), your own font, text colour and size, background and icon
size, set for the whole deck or per key. Lucide icons, brand logos, GIFs and your own pictures.

### Works without the dock, too
`Ctrl+Alt+D` or the tray icon opens the deck on screen, driven by mouse or keyboard. Open the
phone remote and use the same keys from a browser on your Wi-Fi. A macro pad or keyboard with
spare keys can drive the deck's controls, or get its own pages.

### Other apps can add keys
A small local HTTP interface lets any program offer keys and menus to Dockhand, with a one-time
OK dialog per app. There is a C# connector and a PowerShell example.

### Safe by design
Tokens live in Windows Credential Manager. HTTP clients only talk to hosts on an allowlist. The
deck is controlled through a named pipe only your user can open. The phone remote is the only network
port and is off by default. Exports and backups never contain scripts or secrets. CI scans the
NuGet packages for known vulnerabilities.

### And more
Hotkeys, text typing, launching apps and websites, PowerShell scripts, screenshots, mouse actions,
mute toggles, multi-step actions, page switching that follows the active app, export/import and
automatic backups, per-key press statistics, a tray icon with page switching, and an MSI installer.

## Where to read on

- [`deck/README.md`](deck/README.md): all actions and settings, profile format, CLI, how to add an
  action, and the table of design choices
- [`deck/docs/DESIGN.md`](deck/docs/DESIGN.md): architecture and reasoning
- [`deck/docs/CONNECT.md`](deck/docs/CONNECT.md): connecting other apps
