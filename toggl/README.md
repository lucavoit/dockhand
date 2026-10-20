# Toggl Track – Ajazz Stream Dock plugin

One key per frequently used project. Pressing it **stops the running time entry and starts a new one**
for that project. Built for the Ajazz AKP03 (Stream Dock software), Stream Deck-style plugin SDK,
plain HTML/JS, no build step, no helper process.

> Status: first draft, not yet tested on a physical device or against the live Toggl API.

## Behaviour

- **Switch Project** action: pick the project (and an optional description) in the key settings.
- Pressing a key whose project is already running just **stops** it (toggle), instead of restarting it.
- Choose "— Stop only —" as the project to get a plain stop key.
- Long client/project names: set a **key label** to replace the name shown on the key.
- Optionally upload an **SVG or PNG icon** per key. Only its shape is used: it is recolored to the
  project color. Use a transparent background; an opaque image such as a black glyph on white is
  converted automatically (dark = shape). The image is downscaled to 128 px and stored in the key's
  settings.
- Keys show a project-colored stripe, label and icon, but no running state or timer, and nothing is
  polled: Toggl's free plan only allows ~30 API calls per hour (HTTP 402 beyond that), so Toggl is
  contacted only on a key press (current entry, stop, start = up to 3 calls).

## Install

1. Quit the Stream Dock software.
2. Copy `com.lucavoit.toggl.sdPlugin` into the plugin folder:
   - Windows: `%APPDATA%\HotSpot\StreamDock\plugins\`
   - macOS: `~/Library/Application Support/HotSpot/StreamDock/plugins/`
3. Start the software, drag **Switch Project** onto a key, paste your API token (Toggl → Profile →
   API Token, shared by all Toggl keys) and select a project.

The token is stored in the Stream Dock plugin settings and only sent to `api.track.toggl.com`.
