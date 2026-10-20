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
  websocket.send(JSON.stringify({ event: 'setSettings', context: uuid, payload: settings }));
}

function saveToken() {
  globalSettings.apiToken = $('apiToken').value.trim();
  websocket.send(JSON.stringify({ event: 'setGlobalSettings', context: uuid, payload: globalSettings }));
  loadProjects();
}

$('project').addEventListener('change', save);
$('description').addEventListener('change', save);
$('apiToken').addEventListener('change', saveToken);
$('reload').addEventListener('click', loadProjects);
