let websocket = null;
let pluginUUID = null;
let globalSettings = {};

// context -> { settings, timer, last }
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
        Object.keys(keys).forEach(refresh);
        break;
      case 'willAppear':
        keys[ctx] = { settings: msg.payload.settings || {}, timer: null, last: null };
        schedule(ctx);
        refresh(ctx);
        break;
      case 'willDisappear':
        if (keys[ctx]) clearInterval(keys[ctx].timer);
        delete keys[ctx];
        break;
      case 'didReceiveSettings':
        if (keys[ctx]) {
          keys[ctx].settings = msg.payload.settings || {};
          schedule(ctx);
          refresh(ctx);
        }
        break;
      case 'keyUp':
        refresh(ctx);
        break;
    }
  };
}

function send(obj) {
  if (websocket && websocket.readyState === 1) websocket.send(JSON.stringify(obj));
}

function schedule(ctx) {
  const k = keys[ctx];
  clearInterval(k.timer);
  const minutes = Math.max(1, Number(k.settings.refreshMinutes) || 5);
  k.timer = setInterval(() => refresh(ctx), minutes * 60 * 1000);
}

async function refresh(ctx) {
  const k = keys[ctx];
  if (!k) return;
  const provider = k.settings.provider === 'claude' ? 'claude' : 'copilot';
  try {
    const data = await Providers[provider](globalSettings, k.settings);
    k.last = data;
    draw(ctx, data);
  } catch (e) {
    drawError(ctx, provider, e.message || String(e));
  }
}

// ---- rendering (144x144 canvas) ----

function colorFor(pct) {
  return pct >= 90 ? '#ef4444' : pct >= 70 ? '#f59e0b' : '#34d399';
}

function fmt(v, unit) {
  return unit === '$' ? '$' + v.toFixed(v < 100 ? 2 : 0) : String(Math.round(v));
}

function newCanvas() {
  const c = document.createElement('canvas');
  c.width = c.height = 144;
  const g = c.getContext('2d');
  g.fillStyle = '#14161c';
  g.fillRect(0, 0, 144, 144);
  g.textAlign = 'center';
  return { c, g };
}

function draw(ctx, d) {
  const { c, g } = newCanvas();
  const pct = d.limit > 0 ? Math.min(999, (d.used / d.limit) * 100) : 0;
  const col = colorFor(pct);

  g.fillStyle = '#9ca3af';
  g.font = '600 20px sans-serif';
  g.fillText(d.label, 72, 28);

  g.fillStyle = col;
  g.font = '700 44px sans-serif';
  g.fillText(Math.round(pct) + '%', 72, 80);

  // progress bar
  g.fillStyle = '#2a2e38';
  g.fillRect(16, 94, 112, 10);
  g.fillStyle = col;
  g.fillRect(16, 94, 112 * Math.min(1, pct / 100), 10);

  g.fillStyle = '#e5e7eb';
  g.font = '500 17px sans-serif';
  g.fillText(`${fmt(d.used, d.unit)} / ${fmt(d.limit, d.unit)}`, 72, 128);

  send({ event: 'setImage', context: ctx, payload: { image: c.toDataURL('image/png'), target: 0 } });
}

function drawError(ctx, provider, text) {
  const { c, g } = newCanvas();
  g.fillStyle = '#9ca3af';
  g.font = '600 20px sans-serif';
  g.fillText(provider === 'claude' ? 'Claude' : 'Copilot', 72, 28);
  g.fillStyle = '#ef4444';
  g.font = '700 28px sans-serif';
  g.fillText('ERROR', 72, 76);
  g.fillStyle = '#e5e7eb';
  g.font = '500 14px sans-serif';
  const words = text.split(' ');
  let line = '', y = 102;
  for (const w of words) {
    if (g.measureText(line + w).width > 120 && line) {
      g.fillText(line.trim(), 72, y);
      line = '';
      y += 17;
    }
    line += w + ' ';
  }
  g.fillText(line.trim(), 72, y);
  send({ event: 'setImage', context: ctx, payload: { image: c.toDataURL('image/png'), target: 0 } });
}
