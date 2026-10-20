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
    draw(ctx, data, k.settings);
  } catch (e) {
    drawError(ctx, provider, e.message || String(e), k.settings);
  }
}

// ---- rendering (144x144 canvas) ----

const THEMES = {
  traffic: { bg: '#14161c', track: '#2a2e38', text: '#e5e7eb', dim: '#9ca3af', color: p => (p >= 90 ? '#ef4444' : p >= 70 ? '#f59e0b' : '#34d399') },
  blue:    { bg: '#0f172a', track: '#1e293b', text: '#e2e8f0', dim: '#94a3b8', color: p => (p >= 90 ? '#f87171' : '#38bdf8') },
  orange:  { bg: '#1c1410', track: '#3a2a20', text: '#fde8d8', dim: '#b8967c', color: p => (p >= 90 ? '#ef4444' : '#fb923c') },
  mono:    { bg: '#000000', track: '#333333', text: '#ffffff', dim: '#999999', color: () => '#ffffff' },
  light:   { bg: '#f3f4f6', track: '#d1d5db', text: '#111827', dim: '#6b7280', color: p => (p >= 90 ? '#dc2626' : p >= 70 ? '#d97706' : '#059669') }
};

function fmt(v) {
  if (v >= 1e6) return (v / 1e6).toFixed(1) + 'M';
  if (v >= 1e4) return Math.round(v / 1e3) + 'k';
  if (v >= 1e3) return (v / 1e3).toFixed(1) + 'k';
  return String(Math.round(v));
}

function untilReset(ts) {
  if (!ts) return '';
  const m = Math.round((ts - Date.now()) / 60000);
  if (m <= 0) return '';
  return m >= 1440 ? Math.round(m / 1440) + 'd' : m >= 60 ? Math.floor(m / 60) + 'h' + String(m % 60).padStart(2, '0') : m + 'm';
}

function newCanvas(theme) {
  const c = document.createElement('canvas');
  c.width = c.height = 144;
  const g = c.getContext('2d');
  g.fillStyle = theme.bg;
  g.fillRect(0, 0, 144, 144);
  g.textAlign = 'center';
  return { c, g };
}

function text(g, str, x, y, font, color) {
  g.font = font;
  g.fillStyle = color;
  g.fillText(str, x, y);
}

function roundRect(g, x, y, w, h, r) {
  g.beginPath();
  g.moveTo(x + r, y);
  g.arcTo(x + w, y, x + w, y + h, r);
  g.arcTo(x + w, y + h, x, y + h, r);
  g.arcTo(x, y + h, x, y, r);
  g.arcTo(x, y, x + w, y, r);
  g.closePath();
}

// Each style draws into the 144x144 canvas. v = { pct, big, amount, label, reset, col }
const STYLES = {
  // percentage on top, horizontal bar below
  bar(g, t, v) {
    text(g, v.label, 72, 26, '600 20px sans-serif', t.dim);
    text(g, v.big, 72, 70, '700 42px sans-serif', v.col);
    g.fillStyle = t.track; roundRect(g, 16, 82, 112, 10, 5); g.fill();
    if (v.pct > 0) { g.fillStyle = v.col; roundRect(g, 16, 82, Math.max(10, 112 * Math.min(1, v.pct / 100)), 10, 5); g.fill(); }
    text(g, v.amount, 72, 114, '500 17px sans-serif', t.text);
    if (v.reset) text(g, 'resets ' + v.reset, 72, 136, '500 14px sans-serif', t.dim);
  },

  // circular gauge with the percentage inside
  ring(g, t, v) {
    const cx = 72, cy = 68, r = 48;
    g.lineWidth = 12; g.lineCap = 'round';
    g.strokeStyle = t.track; g.beginPath(); g.arc(cx, cy, r, 0, Math.PI * 2); g.stroke();
    if (v.pct > 0) {
      g.strokeStyle = v.col; g.beginPath();
      g.arc(cx, cy, r, -Math.PI / 2, -Math.PI / 2 + Math.PI * 2 * Math.min(1, v.pct / 100)); g.stroke();
    }
    text(g, v.big, cx, cy + 9, '700 28px sans-serif', t.text);
    text(g, v.label, cx, cy + 28, '500 13px sans-serif', t.dim);
    text(g, v.reset ? v.amount + ' · ' + v.reset : v.amount, 72, 136, '500 14px sans-serif', t.dim);
  },

  // huge percentage, nothing else
  big(g, t, v) {
    text(g, v.big, 72, 88, '800 ' + (v.big.length > 3 ? 50 : 58) + 'px sans-serif', v.col);
    text(g, v.label, 72, 36, '600 20px sans-serif', t.dim);
    if (v.reset) text(g, v.reset, 72, 128, '500 18px sans-serif', t.dim);
  },

  // battery that drains as you use up the quota
  battery(g, t, v) {
    const x = 22, y = 30, w = 100, h = 56;
    g.fillStyle = t.dim; roundRect(g, x + w, y + 16, 8, 24, 3); g.fill();
    g.lineWidth = 4; g.strokeStyle = t.dim; roundRect(g, x, y, w, h, 8); g.stroke();
    const left = Math.max(0, 1 - v.pct / 100);
    if (left > 0) { g.fillStyle = v.col; roundRect(g, x + 6, y + 6, Math.max(8, (w - 12) * left), h - 12, 4); g.fill(); }
    text(g, v.label, 72, 20, '600 16px sans-serif', t.dim);
    text(g, Math.max(0, Math.round(100 - v.pct)) + '% left', 72, 114, '700 24px sans-serif', t.text);
    if (v.reset) text(g, 'resets ' + v.reset, 72, 135, '500 14px sans-serif', t.dim);
  },

  // row of segments, like a signal meter
  segments(g, t, v) {
    text(g, v.label, 72, 26, '600 20px sans-serif', t.dim);
    text(g, v.big, 72, 72, '700 38px sans-serif', t.text);
    const n = 10, filled = Math.round(Math.min(1, v.pct / 100) * n);
    for (let i = 0; i < n; i++) {
      g.fillStyle = i < filled ? v.col : t.track;
      const h = 12 + i * 2.2;
      roundRect(g, 15 + i * 11.5, 114 - h, 8, h, 2); g.fill();
    }
    if (v.reset) text(g, v.reset, 72, 138, '500 13px sans-serif', t.dim);
  }
};

function draw(ctx, d, settings) {
  const theme = THEMES[settings.theme] || THEMES.traffic;
  const style = STYLES[settings.style] || STYLES.bar;
  const pct = d.limit > 0 ? Math.min(999, (d.used / d.limit) * 100) : 0;
  const { c, g } = newCanvas(theme);
  style(g, theme, {
    pct,
    big: d.limit > 0 ? Math.round(pct) + '%' : fmt(d.used),
    amount: d.limit > 0 ? `${fmt(d.used)} / ${fmt(d.limit)}` : 'unlimited',
    label: d.label,
    reset: untilReset(d.resetsAt),
    col: theme.color(pct)
  });
  send({ event: 'setImage', context: ctx, payload: { image: c.toDataURL('image/png'), target: 0 } });
}

function drawError(ctx, provider, msg, settings) {
  const theme = THEMES[settings.theme] || THEMES.traffic;
  const { c, g } = newCanvas(theme);
  g.fillStyle = theme.dim;
  g.font = '600 20px sans-serif';
  g.fillText(provider === 'claude' ? 'Claude' : 'Copilot', 72, 28);
  g.fillStyle = '#ef4444';
  g.font = '700 28px sans-serif';
  g.fillText('ERROR', 72, 76);
  g.fillStyle = theme.text;
  g.font = '500 14px sans-serif';
  const words = msg.split(' ');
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
