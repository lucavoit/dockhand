let websocket = null;
let pluginUUID = null;
let globalSettings = {};

// Entry this plugin last started (null = we stopped it, undefined = unknown). Never polled: Toggl's
// free plan allows only ~30 API calls/hour, so Toggl is only contacted when a key is pressed.
let current;

// context -> { settings, busy, error }
const keys = {};

function connectElgatoStreamDeckSocket(port, uuid, registerEvent) {
  pluginUUID = uuid;
  websocket = new WebSocket('ws://127.0.0.1:' + port);

  websocket.onopen = () => {
    send({ event: registerEvent, uuid: pluginUUID });
    send({ event: 'getGlobalSettings', context: pluginUUID });
  };

  websocket.onmessage = evt => {
    const msg = JSON.parse(evt.data);
    const ctx = msg.context;
    switch (msg.event) {
      case 'didReceiveGlobalSettings':
        globalSettings = (msg.payload && msg.payload.settings) || {};
        break;
      case 'willAppear':
        keys[ctx] = { settings: msg.payload.settings || {}, busy: false, error: '' };
        draw(ctx);
        break;
      case 'willDisappear':
        delete keys[ctx];
        break;
      case 'didReceiveSettings':
        if (keys[ctx]) {
          keys[ctx].settings = msg.payload.settings || {};
          draw(ctx);
        }
        break;
      case 'keyUp':
        press(ctx);
        break;
    }
  };
}

function send(obj) {
  if (websocket && websocket.readyState === 1) websocket.send(JSON.stringify(obj));
}

// ---- Toggl state ----

function targetProject(ctx) {
  const id = keys[ctx].settings.projectId;
  return id ? Number(id) : null; // null = "stop only" key
}

function isActive(ctx) {
  const k = keys[ctx];
  if (!k || !current) return false;
  const target = targetProject(ctx);
  return target !== null && Number(current.project_id) === target;
}

async function press(ctx) {
  const k = keys[ctx];
  if (!k || k.busy) return;
  const token = globalSettings.apiToken;
  k.busy = true;
  k.error = '';
  draw(ctx);
  try {
    const running = await Toggl.current(token);
    const target = targetProject(ctx);
    const alreadyThere = running && target !== null && Number(running.project_id) === target;

    if (running) await Toggl.stop(token, running);

    if (target !== null && !alreadyThere) {
      let workspaceId = Number(k.settings.workspaceId);
      if (!workspaceId) workspaceId = (await Toggl.me(token)).default_workspace_id;
      current = await Toggl.start(token, workspaceId, target, k.settings.description);
    } else {
      current = null;
    }
    send({ event: 'showOk', context: ctx });
  } catch (e) {
    k.error = e.message || String(e);
    send({ event: 'showAlert', context: ctx });
  }
  k.busy = false;
  Object.keys(keys).forEach(draw);
}

// ---- rendering (144x144 canvas) ----

function isLight(hex) {
  const n = parseInt(hex.slice(1), 16);
  return (0.299 * (n >> 16) + 0.587 * ((n >> 8) & 255) + 0.114 * (n & 255)) > 150;
}

function wrap(g, str, maxWidth, maxLines) {
  const lines = [];
  let line = '';
  for (const word of str.split(/\s+/).filter(Boolean)) {
    const next = line ? line + ' ' + word : word;
    if (g.measureText(next).width > maxWidth && line) {
      lines.push(line);
      line = word;
    } else {
      line = next;
    }
  }
  if (line) lines.push(line);
  if (lines.length > maxLines) {
    lines.length = maxLines;
    let last = lines[maxLines - 1];
    while (last.length > 1 && g.measureText(last + '…').width > maxWidth) last = last.slice(0, -1);
    lines[maxLines - 1] = last + '…';
  }
  return lines;
}

function draw(ctx) {
  const k = keys[ctx];
  if (!k) return;
  const s = k.settings;
  const stopKey = targetProject(ctx) === null;
  const active = isActive(ctx);
  const accent = /^#[0-9a-f]{6}$/i.test(s.projectColor || '') ? s.projectColor : '#9ca3af';
  const name = s.label || (stopKey ? 'Stop' : (s.projectName || 'Pick a project'));
  const icon = loadIcon(s.icon);

  const c = document.createElement('canvas');
  c.width = c.height = 144;
  const g = c.getContext('2d');
  g.textAlign = 'center';

  // running project: filled with its color; otherwise dark with a color stripe
  const light = active && isLight(accent);
  const fg = active ? (light ? '#111827' : '#ffffff') : '#e5e7eb';
  const dim = active ? (light ? '#374151' : '#e5e7eb') : '#9ca3af';
  g.fillStyle = active ? accent : '#14161c';
  g.fillRect(0, 0, 144, 144);
  if (!active && !stopKey) {
    g.fillStyle = accent;
    g.fillRect(0, 0, 144, 12);
  }

  // with an icon the label gets smaller and sits below it
  let y;
  if (icon) {
    g.drawImage(tint(icon, active ? fg : accent, 52), 46, active || stopKey ? 12 : 20);
    g.font = '700 17px sans-serif';
    y = 86;
  } else {
    g.font = '700 22px sans-serif';
    y = active || stopKey ? 40 : 46;
  }
  g.fillStyle = fg;
  const lines = wrap(g, name, 124, icon ? 2 : 3);
  for (const line of lines) {
    g.fillText(line, 72, y);
    y += icon ? 19 : 25;
  }

  g.font = '600 15px sans-serif';
  g.fillStyle = dim;
  if (k.error) {
    g.fillStyle = '#ef4444';
    const msg = wrap(g, k.error, 128, 2);
    msg.forEach((line, i) => g.fillText(line, 72, 118 + i * 17));
  } else if (k.busy) {
    g.fillText('…', 72, 128);
  } else if (active) {
    g.fillText('running', 72, icon ? 135 : 128);
  } else if (!stopKey) {
    g.fillText('start', 72, icon ? 135 : 128);
  }

  send({ event: 'setImage', context: ctx, payload: { image: c.toDataURL('image/png'), target: 0 } });
}

// ---- icons ----
// The icon is stored as a PNG data URL (see the property inspector). Only its alpha channel is
// used: it is filled with the key's text color, so it follows the project color / running state.

const icons = {}; // data URL -> Image (loaded) or null (loading / failed)
const tinted = {}; // data URL|color|size -> canvas

function loadIcon(url) {
  if (!url) return null;
  if (url in icons) return icons[url];
  icons[url] = null;
  const img = new Image();
  img.onload = () => {
    icons[url] = img;
    Object.keys(keys).forEach(draw);
  };
  img.src = url;
  return null;
}

function tint(img, color, size) {
  const key = img.src + '|' + color + '|' + size;
  if (tinted[key]) return tinted[key];
  const c = document.createElement('canvas');
  c.width = c.height = size;
  const g = c.getContext('2d');
  const scale = Math.min(size / img.naturalWidth, size / img.naturalHeight);
  const w = img.naturalWidth * scale, h = img.naturalHeight * scale;
  g.drawImage(img, (size - w) / 2, (size - h) / 2, w, h);
  g.globalCompositeOperation = 'source-in';
  g.fillStyle = color;
  g.fillRect(0, 0, size, size);
  return (tinted[key] = c);
}
