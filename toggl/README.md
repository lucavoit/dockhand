# Toggl Track – Ajazz Stream Dock plugin

One key per frequently used project. Pressing it **stops the running time entry and starts a new one**
for that project. Built for the Ajazz AKP03 (Stream Dock software), Stream Deck-style plugin SDK,
plain HTML/JS, no build step, no helper process.

> Status: first draft, not yet tested on a physical device or against the live Toggl API.

## Behaviour

- **Switch Project** action – pick the project (and an optional description) in the key settings.
- Pressing a key whose project is already running just **stops** it (toggle), instead of restarting it.
- Long client/project names: set a **key label** to replace the name shown on the key.
- Optionally upload an **SVG or PNG icon** per key. Only its shape is used: it is recolored to the
  project color (or white/black while the key is running). Use a transparent background; an opaque
  image such as a black glyph on white is converted automatically (dark = shape). The image is
  downscaled to 128 px and stored in the key's settings.
- Choose "— Stop only —" as the project to get a plain stop key.
- The key you last started is filled with its project color and marked "running". There is no
  timer and no polling: Toggl's free plan only allows ~30 API calls per hour (HTTP 402 beyond that),
  so Toggl is contacted only on a key press (current entry, stop, start = up to 3 calls). The marker
  is therefore not updated by changes made in the Toggl app, and is empty after a restart.
- Long client/project names: set a **key label** to replace the name shown on the key.
- Optionally upload an **SVG or PNG icon** per key. Only its shape is used: it is recolored to the
  project color (or white/black while the key is running). Use a transparent background; an opaque
  image such as a black glyph on white is converted automatically (dark = shape). The image is
  downscaled to 128 px and stored in the key's settings.
- Choose "— Stop only —" as the project to get a plain stop key.
- The key of the running project is filled with the project's color and shows a live timer; other
  keys show the project name with a color stripe. State is re-synced every 30 s, so changes made in
  the Toggl app show up too.

## Install

1. Quit the Stream Dock software.
2. Copy `com.lucavoit.toggl.sdPlugin` into the plugin folder:
   - Windows: `%APPDATA%\HotSpot\StreamDock\plugins\`
   - macOS: `~/Library/Application Support/HotSpot/StreamDock/plugins/`
3. Start the software, drag **Switch Project** onto a key, paste your API token (Toggl → Profile →
   API Token, shared by all Toggl keys) and select a project.

The token is stored in the Stream Dock plugin settings and only sent to `api.track.toggl.com`.
