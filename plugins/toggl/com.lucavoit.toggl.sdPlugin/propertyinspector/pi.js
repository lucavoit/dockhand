let websocket = null;
let uuid = null;
let settings = {};
let globalSettings = {};
let projects = [];

const $ = id => document.getElementById(id);

function connectElgatoStreamDeckSocket(port, inUUID, registerEvent, info, actionInfo) {
  uuid = inUUID;
  settings = (JSON.parse(actionInfo).payload || {}).settings || {};
  websocket = new WebSocket('ws://127.0.0.1:' + port);

  websocket.onopen = () => {
    websocket.send(JSON.stringify({ event: registerEvent, uuid }));
    websocket.send(JSON.stringify({ event: 'getGlobalSettings', context: uuid }));
    renderProjects();
    $('description').value = settings.description || '';
    $('label').value = settings.label || '';
    renderIcon();
  };

  websocket.onmessage = evt => {
    const msg = JSON.parse(evt.data);
    if (msg.event === 'didReceiveGlobalSettings') {
      globalSettings = (msg.payload && msg.payload.settings) || {};
      $('apiToken').value = globalSettings.apiToken || '';
      loadProjects();
    }
  };
}

function status(text, isError) {
  const el = $('status');
  el.className = isError ? 'err' : '';
  el.textContent = text;
}

async function loadProjects() {
  if (!globalSettings.apiToken) {
    status('Enter your API token below.', true);
    return;
  }
  status('Loading projects…');
  try {
    const list = await Toggl.projects(globalSettings.apiToken);
    projects = (list || []).filter(p => p.active !== false).sort((a, b) => a.name.localeCompare(b.name));
    status(projects.length ? '' : 'No active projects found.');
  } catch (e) {
    status(e.message || String(e), true);
  }
  renderProjects();
}

function renderProjects() {
  const sel = $('project');
  sel.innerHTML = '';
  sel.add(new Option('— Stop only (no new entry) —', ''));
  projects.forEach(p => sel.add(new Option(p.name, String(p.id))));
  // keep a saved project selectable even if the list could not be loaded
  if (settings.projectId && !projects.some(p => String(p.id) === String(settings.projectId))) {
    sel.add(new Option(settings.projectName || settings.projectId, String(settings.projectId)));
  }
  sel.value = settings.projectId ? String(settings.projectId) : '';
}

function save() {
  const p = projects.find(x => String(x.id) === $('project').value);
  if (p) {
    settings.projectId = p.id;
    settings.projectName = p.name;
    settings.projectColor = p.color;
    settings.workspaceId = p.workspace_id || p.wid;
  } else if (!$('project').value) {
    delete settings.projectId;
    delete settings.projectName;
    delete settings.projectColor;
    delete settings.workspaceId;
  }
  settings.description = $('description').value;
  settings.label = $('label').value.trim();
  renderIcon();
  websocket.send(JSON.stringify({ event: 'setSettings', context: uuid, payload: settings }));
}

function saveToken() {
  globalSettings.apiToken = $('apiToken').value.trim();
  websocket.send(JSON.stringify({ event: 'setGlobalSettings', context: uuid, payload: globalSettings }));
  loadProjects();
}

$('project').addEventListener('change', save);
$('description').addEventListener('change', save);
$('label').addEventListener('change', save);
$('apiToken').addEventListener('change', saveToken);
$('reload').addEventListener('click', loadProjects);

// ---- icon ----
// Uploaded SVG/PNG is rasterized to a small PNG so the stored setting stays tiny. If the image is
// fully opaque (e.g. black glyph on white) the luminance becomes the alpha channel.

const ICON_SIZE = 128;

function toPng(img) {
  const w = img.naturalWidth || ICON_SIZE, h = img.naturalHeight || ICON_SIZE;
  const scale = ICON_SIZE / Math.max(w, h);
  const c = document.createElement('canvas');
  c.width = Math.max(1, Math.round(w * scale));
  c.height = Math.max(1, Math.round(h * scale));
  const g = c.getContext('2d');
  g.drawImage(img, 0, 0, c.width, c.height);
  const data = g.getImageData(0, 0, c.width, c.height);
  const px = data.data;
  let opaque = true;
  for (let i = 3; i < px.length; i += 4) if (px[i] < 255) { opaque = false; break; }
  if (opaque) {
    for (let i = 0; i < px.length; i += 4) {
      px[i + 3] = 255 - Math.round(0.299 * px[i] + 0.587 * px[i + 1] + 0.114 * px[i + 2]);
      px[i] = px[i + 1] = px[i + 2] = 0;
    }
    g.putImageData(data, 0, 0);
  }
  return c.toDataURL('image/png');
}

function renderIcon() {
  const c = $('iconPreview');
  const g = c.getContext('2d');
  g.clearRect(0, 0, 48, 48);
  $('iconClear').disabled = !settings.icon;
  if (!settings.icon) return;
  const img = new Image();
  img.onload = () => {
    const s = Math.min(48 / img.naturalWidth, 48 / img.naturalHeight);
    const w = img.naturalWidth * s, h = img.naturalHeight * s;
    g.drawImage(img, (48 - w) / 2, (48 - h) / 2, w, h);
    g.globalCompositeOperation = 'source-in';
    g.fillStyle = settings.projectColor || '#ffffff';
    g.fillRect(0, 0, 48, 48);
    g.globalCompositeOperation = 'source-over';
  };
  img.src = settings.icon;
}

$('iconFile').addEventListener('change', () => {
  const file = $('iconFile').files[0];
  $('iconFile').value = '';
  if (!file) return;
  const reader = new FileReader();
  reader.onload = () => {
    const img = new Image();
    img.onload = () => {
      settings.icon = toPng(img);
      status('');
      renderIcon();
      save();
    };
    img.onerror = () => status('Could not read that image.', true);
    img.src = reader.result;
  };
  reader.readAsDataURL(file);
});

$('iconClear').addEventListener('click', () => {
  delete settings.icon;
  renderIcon();
  save();
});
