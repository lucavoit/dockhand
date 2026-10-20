# AI Usage – Ajazz Stream Dock plugin

Shows how much of your **GitHub Copilot** premium requests or your **Claude API** budget
you have used this month, as a percentage + progress bar on a key. Press the key to refresh.

Built for the Ajazz AKP03 (Stream Dock software), using the Stream Deck-style plugin SDK.
No build step – plain HTML/JS.

> Status: first draft, not yet tested on a physical device.

## Layout

```
ai-usage/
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

## Setup

Select the key and configure it in the property inspector:

| Provider | What is shown | Credentials |
|----------|---------------|-------------|
| GitHub Copilot | Premium requests used this month vs. your allowance (Pro 300, Pro+ 1500) | Username + fine-grained personal access token with **Plan: read** |
| Claude | API spend this month vs. a budget you set | Anthropic **Admin API key** (`sk-ant-admin...`) |

Limitations:

- Claude Pro/Max **subscription** usage (the 5-hour / weekly limits) has no public API, so only API
  spend via the organization Admin API is supported.
- Credentials are stored in the Stream Dock plugin settings on your machine, unencrypted.
- The Copilot and Anthropic endpoints are called from the plugin with `fetch`; the Anthropic cost
  amounts are assumed to be in cents.

## Colors

Green below 70 %, amber 70–90 %, red above 90 %. Errors (missing credentials, HTTP status) are shown on the key.

## Ideas

- Per-model breakdown, second key for Claude tokens
- Knob support for cycling through providers
