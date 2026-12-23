# Dockhand Connect: add keys to the deck from your own app

Any program on your PC can offer **actions** to Dockhand. You put them on keys, buttons and knobs in the editor like the built-in ones. Dockhand draws the key and tells the app when it is pressed or turned. The app needs no code from Dockhand, no plugin and no library: it speaks JSON over HTTP to `127.0.0.1`.

- [How it works](#how-it-works) · [Quick start](#quick-start) · [API reference](#api-reference) · [Option types](#option-types) · [Menus](#lists-as-knob-menus-on-the-deck)
- [Events](#events) · [Live key content](#live-key-content) · [Choice lists](#choice-lists) · [Security](#security) · [Examples](#examples) · [Troubleshooting](#troubleshooting)

## How it works

```
 your app                          Dockhand                        you
 ────────                          ────────                        ───
 POST /v1/apps ─────────────────►  asks "Allow MyTool?" ────────►  Yes
        ◄───────────────────────── token
 PUT  /actions  (what I can do) ─►  shows them in the editor  ◄──  place on a key,
                                                                    fill in options
 GET  /events  (stay connected) ─►
        ◄───────────────────────── press / turn / appear + the key's options
 PUT  /state   (what to show)   ─►  redraws the key
```

1. **Register** once. You approve it in a Windows dialog; the app gets a **token**.
2. **Declare actions**, each with **options** (a small schema: text, choice, toggle, …). The editor builds the key's form from it, exactly like the forms of built-in actions.
3. **Listen** (event stream or webhook). Every event carries the options *that key* was given, so one action on three keys can do three things.
4. Optionally **push state** so a key shows live content: a value, a progress ring, a badge.

Dockhand keeps the actions of connected apps on disk, so keys keep their place and settings while the app is not running, and the editor still shows them.

## Quick start

Connect is on by default, on `127.0.0.1:8766` (see [settings](#settings)). Dockhand must be running.

```powershell
# 1. Register. A window asks you to allow "Demo"; the answer contains the token.
$r = Invoke-RestMethod -Method Post http://127.0.0.1:8766/v1/apps -ContentType application/json `
       -Body '{"app":"demo","name":"Demo"}'
$h = @{ Authorization = "Bearer $($r.token)" }

# 2. Declare one action with one option.
Invoke-RestMethod -Method Put http://127.0.0.1:8766/v1/apps/demo/actions -Headers $h -ContentType application/json -Body @'
{ "actions": [ { "id": "hello", "name": "Say hello", "icon": "hand",
    "options": [ { "key": "who", "label": "Who", "type": "text", "default": "world" } ] } ] }
'@

# 3. Open the editor, pick "Say hello" (group "Demo") for a key, then listen:
curl.exe -N http://127.0.0.1:8766/v1/apps/demo/events -H "Authorization: Bearer $($r.token)"
# press the key: data: {"event":"press","action":"hello","options":{"who":"world"}, ...}
```

Complete, commented programs in [`deck/examples/connect/`](../examples/connect): Python (`demo.py`, standard library only) and PowerShell (`demo.ps1`).

## Settings

In `profile.json`:

```json
"connect": { "enabled": true, "port": 8766 }
```

`enabled: false` closes the port. The port listens on `127.0.0.1` only. Dockhand reads the setting when the profile changes, so no restart is needed.

## API reference

Base URL `http://127.0.0.1:8766/v1`. JSON in and out, UTF-8. Every call except `GET /v1` and `POST /v1/apps` needs `Authorization: Bearer <token>`. Errors have the same shape everywhere:

```json
{ "error": { "code": "invalid", "message": "Action 'x y': id must be lowercase letters, digits, '.', '-' or '_' (max 64)." } }
```

| Status | `code` | Meaning |
|---|---|---|
| 400 | `invalid`, `invalid_json` | The body is wrong. The message says what. Nothing was changed. |
| 401 | `unauthorized` | Missing or wrong token, or the token belongs to another app. |
| 403 | `denied` | You said no (or did not answer in 60 s). Asking again is blocked for a minute. |
| 403 | `browser`, `host` | A web page or a wrong `Host` header; see [Security](#security). |
| 429 | `busy`, `too_many_streams` | Another app is waiting for approval; or more than 8 event streams are open. |

The version is in the path. Changes inside `v1` only add things: ignore unknown fields in what you receive.

### `GET /v1`

No token. `{ "version": "1.0", "maxUpdatesPerSecond": 10 }`. Use it to check that Dockhand is there.

### `POST /v1/apps`: register

```json
{ "app": "mytool", "name": "My Tool", "icon": "hammer",
  "launch": "\"C:\\Tools\\MyTool.exe\" --background",
  "callback": "http://127.0.0.1:5123/dockhand" }
```

| Field | |
|---|---|
| `app` | Required. A stable id: lowercase letters, digits and `-`, at most 31. It becomes part of every action id (`app.mytool.…`). |
| `name` | Shown in the dialog and as the group in the editor. Default: `app`. |
| `icon` | Reserved for the editor. |
| `launch` | Optional command that starts your app. If a key is pressed while the app is not listening, Dockhand runs it (at most once per 10 s) and waits up to 10 s for the app to connect before delivering the press. The program path must exist. |
| `callback` | Optional webhook, `http://127.0.0.1:…` or `localhost` only. Events are POSTed there (see [Events](#events)). |

The first time, Dockhand shows a dialog with the name, the launch command and the callback. The request waits for your answer (up to 60 s). Reply `200`:

```json
{ "ok": true, "status": "approved", "token": "…" }
```

**Keep the token** (a file in your app's own settings is fine) and send it on every call. Register again at every start with the token in the `Authorization` header: you then get `{"ok":true,"status":"approved"}` without a dialog and without a new token, and `name`, `launch` and `callback` are updated. If you change `launch` or `callback`, or register without the token, Dockhand asks again and issues a new token.

### `PUT /v1/apps/{app}/actions`: declare what you can do

Replaces the whole list; call it whenever the list changes (also while running). Up to 100 actions, 40 options each.

```json
{ "actions": [ {
    "id": "start-build", "name": "Start build", "description": "Runs a build of the chosen project",
    "group": "Build", "placement": "press", "live": true, "icon": "play",
    "options": [ { "key": "project", "label": "Project", "type": "choice", "required": true,
                   "choices": [ {"value": "web", "label": "Website"}, {"value": "api"} ], "default": "web" } ] } ] }
```

| Field | |
|---|---|
| `id` | Required, unique in your app: lowercase letters, digits, `.`, `-`, `_` (max 64). **Never reuse an id for something else:** keys in the user's profile refer to it as `app.<app>.<id>`. |
| `name` | Required. Shown under the action's tile on the editor's shelf. |
| `description`, `group` | Help text (the tile's tooltip) and a group name. On the shelf, all actions of an app stand together under the app's name. |
| `placement` | `press` (any control, default), `knob` (knobs only; you also get `turn` events), `screen` (keys with a screen only, nothing to press). |
| `live` | `true` if you push this key's content with `state`. Informative; pushing always works. |
| `display` | Id of another action of yours whose picture keys with this action show by default, see [Picture and press are separate](#picture-and-press-are-separate). |
| `icon` | Default icon: a Lucide name (`play`), `brand:slug` (Simple Icons) or nothing. The user can change it with an option of type `icon`. |
| `options` | The key's settings, see [Option types](#option-types). |

Answer: `{"ok": true, "actions": 1}`. A bad list is refused as a whole and the old one stays.

If you remove an action that is still on a key, the key stays in the profile and shows its name; it works again when you declare the action again. If you change an option's type or remove it, saved values that no longer fit are ignored, and new options get their defaults. Nothing in the profile breaks.

### `PUT /v1/apps/{app}/state` and `/v1/apps/{app}/instances/{instance}/state`

See [Live key content](#live-key-content).

### `PUT /v1/apps/{app}/lists/{name}`

See [Choice lists](#choice-lists).

### `GET /v1/apps/{app}/events`

Server-sent events; see [Events](#events).

### `GET /v1/apps/{app}`

`{ "app": "mytool", "online": true }`. *Online* means an event stream is open, or a callback is set and its last delivery worked.

### `DELETE /v1/apps/{app}`

Forgets the app: its token stops working and its actions leave the editor. Keys already in a profile stay and show "Removed" until the app is allowed again. The person can do the same with `Dockhand ctl connect revoke <app>`.

## Picture and press are separate

On the deck, what a key **shows** and what it **does** are two settings. By default a key shows its action's own picture, but in the editor any action's picture can be put on any key (drop a tile on the key's top third), e.g. a connected app's live value on a key that starts something else. The picture and the press can be changed independently at any time.

An app can ship the two **preconfigured together**: give an action a `display` pointing at another of its actions, usually one with `"placement": "screen"` (a picture only, nothing to press):

```json
{ "actions": [
  { "id": "start-build", "name": "Start build", "display": "build-status",
    "options": [ { "key": "project", "label": "Project", "type": "choice", "choices": [{ "value": "web" }, { "value": "api" }] } ] },
  { "id": "build-status", "name": "Build status", "placement": "screen", "live": true,
    "options": [ { "key": "project", "label": "Project", "type": "choice", "choices": [{ "value": "web" }, { "value": "api" }] } ] } ] }
```

Putting *Start build* on a key now shows the *Build status* picture, and pressing it starts the build. What the person can still do on their own:

- change the **action** (the press) and keep the picture: drop a tile on the bottom third of the key, or
- change the **picture** and keep the action: drop a tile on the top third.

In the sidebar, the link between *Shows* and *Does when pressed* tells whether they belong together. Closing the link brings your preset back.

## How your app looks in the editor

Your actions are tiles on the shelf under the deck, drawn like the finished key, so give each action an `icon`. Every tile has a small badge: your app's `icon` from `POST /v1/apps`, or the initials of its name. Actions with `"placement": "knob"` are round. Your app also gets its own group with a card that shows its state and a *Remove app* button. While your app isn't connected, its tiles are grey with a plug; they can still be put on keys. If you gave a `launch` command, pressing such a key starts your app.

The picture's options that have the **same name** as the key's own options get the key's values, so one *Project* choice drives both. A picture picked by hand can have its own options too.

In `profile.json` this is the key's `display`: `{ "action": "app.mytool.build-status", "settings": { … } }`; `{ "action": "" }` means "the action itself"; no `display` means the default. For your app the key's two actions are simply two actions on one key: both get `appear` and `disappear` events with the **same `instance`**, so push state for that instance and the picture updates, while presses (`press`) arrive for the action.

## Option types

Each option is `{ "key", "label", "type", … }`. `key` starts with a letter and uses letters, digits and `_` (max 40); it is the name your app receives. `label` is the form's label (default: `key`). All types accept `help` (a hint under the field), `default` and `required`.

| `type` | You receive | Extra fields | Editor shows |
|---|---|---|---|
| `text` | string | `maxLength` (default 500) | one-line box |
| `multiline` | string | `maxLength` (default 4000) | multi-line box |
| `integer` | whole number | `min`, `max` | number box |
| `number` | number | `min`, `max` | number box |
| `toggle` | `true`/`false` | | switch |
| `choice` | string (one of the choice values) | `choices: [{ value, label?, icon? }]` or `choicesFrom` | dropdown |
| `color` | `"#rrggbb"` | | colour box |
| `icon` | icon name or file path | | icon picker |
| `list` | array of strings | `maxItems` (default 100) | one entry per line |

**Dockhand checks the values before your app sees them.** What you receive in `options` is always the saved values fitted to your current schema: wrong types dropped, numbers clamped to `min`/`max`, a choice that is not (any longer) in the list replaced by the default, text cut to `maxLength`, unknown keys removed, defaults filled in. You can rely on the types. Still treat strings as untrusted input (do not paste them into a shell command).

An option with `required: true` and no value makes the key show "set up" and ignore presses until the user fills it in.

Two options have a meaning on the key itself: `label` (text shown on the key when you push no title) and `icon`/`accent`/`color` (icon and accent colour). Name your options like that if you want them to work without code.

The editor shows the choice *values*; `label` and `icon` of a choice are kept for menus on the deck.

## Events

Dockhand tells your app what happens to its keys. Pick whichever is easier; you can use both.

**Event stream** (`GET /v1/apps/{app}/events`): a normal HTTP response that stays open (`text/event-stream`). Each line `data: {json}` followed by a blank line is one event; lines starting with `:` are keep-alives every 15 s. Up to 8 streams per app. When you connect you first get `hello`, then an `appear` for every key of yours that is on the deck right now. If the stream breaks, connect again.

**Webhook** (`callback` when you register): each event is POSTed as JSON to the URL. Any 2xx counts as delivered; a failure marks the app offline until the next success or registration. Keep the handler quick.

```json
{ "event": "press", "action": "start-build", "instance": "main:key4",
  "control": { "type": "key", "index": 4 },
  "options": { "project": "web" } }
```

| `event` | When | Extra fields |
|---|---|---|
| `hello` | Stream opened | `version` |
| `appear` | A key of yours is shown (page opened, deck woke up, profile changed) | |
| `disappear` | It is not shown any more (other page, sleep, removed) | Stop pushing updates for it. |
| `press` | The key was pressed (on key down) | |
| `turn` | A knob with your action was turned | `ticks`: positive clockwise |
| `pick` | An entry of one of your lists was chosen in a [menu on the deck](#lists-as-knob-menus-on-the-deck) | `list`, `value`, `label`, `menu` (no `instance`) |

`instance` names one key. It is `<page>:<control><index>` (`main:key4`, `Media:knob1`) and stays the same as long as the key stays where it is. It is the id you use to push state for a single key. Treat it as an opaque string and URL-encode it in paths (`main%3Akey4`). `options` are that key's options as described above. A `press` from a multi-action step has the instance `multi:<control><index>`.

If a key is pressed while the app is offline: with `launch`, Dockhand starts the app and waits up to 10 s, then delivers the press. Without it, or if the app does not come, the key flashes red and the press is dropped. It is never queued, so a press never fires minutes later.

## Live key content

```
PUT /v1/apps/{app}/instances/{instance}/state
PUT /v1/apps/{app}/state                         (every key of the app)
```

```json
{ "title": "Build", "value": "68%", "progress": 0.68, "icon": "hammer",
  "color": "#34d399", "badge": "3", "busy": false }
```

| Field | Meaning |
|---|---|
| `title` | Small text (max 64). Replaces the key's label. |
| `value` | Big text, e.g. `68%` or `3 new` (max 64; long values are drawn smaller). Without a value the key shows icon and title. |
| `progress` | 0 to 1: draws a ring around the value. |
| `icon` | An icon name. |
| `color` | `#rrggbb` accent for ring, icon and highlight. |
| `badge` | A short pill at the top, e.g. a count (max 8). |
| `busy` | `true` marks the key as active (the preset's highlight). |

Only the fields you send change; send a field as `null` to clear it. State for one key wins over state for the whole app. The key is drawn with the user's key style (preset, font, sizes), so you never choose fonts or layouts. Dockhand draws at most ten times a second per key (extra updates are merged, the last one always shows) and only sends an image to the deck when it changed. State lives in memory: push it again after Dockhand restarts (you will see `appear` events).

## Choice lists

For choices that change while your app runs (projects, scenes, devices), serve a list and point options at it:

```
PUT /v1/apps/mytool/lists/projects
{ "items": [ { "value": "web", "label": "Website", "icon": "globe" }, { "value": "api" } ] }
```

```json
{ "key": "project", "label": "Project", "type": "choice", "choicesFrom": "projects" }
```

The editor offers the list's values in the dropdown and Dockhand validates the saved value against the current list. Lists are saved with the app, so the dropdown works while the app is off. Up to 20 lists of 200 items.

### Lists as knob menus on the deck

Any list can also be shown as a **menu on the deck**: a key or button opens it, a knob turns through the entries and pressing the knob (or a short wait) chooses. In the editor, the shelf's *Menus* tab offers each list as a ready-made menu: drag it onto the control that should open it. Items show their `label` and `icon`. What you pick arrives as a `pick` event:

```json
{ "event": "pick", "list": "scenes", "value": "movie", "label": "Movie", "menu": "Scenes" }
```

The list shown is the one your app served when the menu opened; if your app is not running, Dockhand starts it with `launch` (if you gave one) and otherwise the menu says it is not running.

Actions of an app also work as entries of a menu of *Your own entries*, with their name, icon and accent colour from the options.

## Security

You asked for fewer third-party plugins, so Connect assumes any program could be hostile and gives it very little.

- **Only this PC.** The socket is bound to `127.0.0.1`; other computers cannot reach it, and a connection from a non-loopback address is dropped.
- **Not from web pages.** Requests with an `Origin` header (every browser request that could come from a web page) are refused, and the `Host` header must be `127.0.0.1` or `localhost`, so DNS rebinding does not help a web page either. Native programs and scripts are not affected.
- **You allow each app.** A new app, or one that changes its launch command or callback, triggers a dialog showing exactly what it will be allowed to do. No answer is a no. A refused app cannot ask again for a minute, and only one dialog is open at a time.
- **Tokens are 256 random bits**, shown once and stored only as a hash (`%LOCALAPPDATA%\Dockhand\connect\tokens.json`). A token only opens its own app.
- **An app can only touch its own keys.** It cannot read your profile, other apps' keys, your secrets or press other keys. It only learns about keys that show its own actions.
- **What apps send is checked**: ids, lengths, types, colours, counts; request bodies are limited to 256 KB; at most 32 connections; a request must arrive within 10 s. A bad request changes nothing.
- **Webhooks stay on this PC** (`localhost`/`127.0.0.1`, no redirects followed, 3 s timeout).
- **`launch` is yours to judge.** It runs a program with your rights, but only when a key is pressed while the app is offline, only the exact command you approved, and never with a shell. Do not allow an app whose launch command you do not recognise.
- **Revoking**: *Settings > Connected apps* in the editor lists every allowed app (connected or not, how many keys of it are on the deck) with a **Remove** button (click twice). The same from a terminal: `Dockhand ctl connect list` and `Dockhand ctl connect revoke <app>`; an app can also `DELETE` itself. Removing takes effect at once; its keys stay in your profile and show as unknown until the app is allowed again.
- Exports of a profile (`.dockhand` files) contain the keys' options but never tokens.

What this does *not* protect against: any program running as you can already read your files, so a malicious program that you allowed can do what you allowed it to do, and one you did not allow can still ask (and you can say no). Connect is not a sandbox for the app itself.

## Examples

All in [`deck/examples/connect`](../examples/connect):

- **C#** (`csharp/`): `DockhandConnect.cs` is a complete connector in **one file with no packages** (net8.0 or newer): copy it into your app. It registers (and keeps the token in a file), declares actions and options with small record types, serves lists, pushes key state, and gives you the events as an `IAsyncEnumerable` that reconnects by itself when Dockhand restarts and registers again if the token was removed. `Program.cs` is a sample app with a *Timer* (progress ring) and a *Counter* (badge), and a *scenes* list for the **App list** menu. Run it with `dotnet run` while Dockhand runs. The tests build and run it against the real server, so it cannot go out of date.
- **Python** (`demo.py`, standard library only) and **PowerShell** (`demo.ps1`): a timer / greeting key in about 100 lines.

```csharp
using var dock = new DockhandConnection("mytool", "My Tool", tokenFile: "dockhand-token.txt");
await dock.RegisterAsync();                        // a dialog asks once
await dock.DeclareActionsAsync([new ActionDef("build", "Start build") with
{
    Icon = "play",
    Options = [OptionDef.Choice("project", "Project", new ListItem("web", "Website"), new ListItem("api"))],
}]);
await foreach (var e in dock.EventsAsync(ct))
    if (e.Kind == "press")
        await dock.PushStateAsync(e.Instance, new KeyState { Value = "building…", Busy = true });
```

Smallest possible control from a script (`curl`, after registering):

```
curl -s -X PUT http://127.0.0.1:8766/v1/apps/demo/state -H "Authorization: Bearer $T" -d '{"value":"42","title":"Queue"}'
```

## Troubleshooting

| Symptom | Cause |
|---|---|
| `Connection refused` | Dockhand is not running, or `connect.enabled` is `false`, or the port is taken (see `%LOCALAPPDATA%\Dockhand\logs`). |
| `POST /v1/apps` hangs | The dialog is waiting for you (it can sit behind other windows; it is topmost). 60 s without an answer is a no. |
| `403 browser` | The call came from a web page (an `Origin` header was sent). Make the call from a program, not from the page. |
| `403 host` | You used another host name. Use `127.0.0.1` or `localhost` (and the right port). |
| `401` after a restart | The token was lost or revoked: register again without a token and approve it. |
| My action is not in the editor | The editor reads saved files: declare actions with a `200` answer, the shelf follows within a few seconds. Check `Dockhand ctl connect list`. |
| The key says "offline" | No event stream is open and the callback does not answer. Start the app (or add `launch`). |
| The key says "set up" | A `required` option has no value; open the key in the editor and fill it in. |
