let websocket = null;
let uuid = null;
let settings = {};
let globalSettings = {};

const ACTION_FIELDS = ['provider', 'copilotLimit', 'claudeBudget', 'refreshMinutes'];
const GLOBAL_FIELDS = ['githubUser', 'githubToken', 'anthropicAdminKey'];
const $ = id => document.getElementById(id);

function connectElgatoStreamDeckSocket(port, inUUID, registerEvent, info, actionInfo) {
  uuid = inUUID;
  settings = (JSON.parse(actionInfo).payload || {}).settings || {};
  websocket = new WebSocket('ws://127.0.0.1:' + port);

  websocket.onopen = () => {
    websocket.send(JSON.stringify({ event: registerEvent, uuid }));
    websocket.send(JSON.stringify({ event: 'getGlobalSettings', context: uuid }));
    populate();
  };

  websocket.onmessage = evt => {
    const msg = JSON.parse(evt.data);
    if (msg.event === 'didReceiveGlobalSettings') {
      globalSettings = (msg.payload && msg.payload.settings) || {};
      populate();
    }
  };
}

function populate() {
  ACTION_FIELDS.forEach(f => { if (settings[f] !== undefined) $(f).value = settings[f]; });
  GLOBAL_FIELDS.forEach(f => { if (globalSettings[f] !== undefined) $(f).value = globalSettings[f]; });
  toggle();
}

function toggle() {
  const claude = $('provider').value === 'claude';
  $('copilotOpts').classList.toggle('hidden', claude);
  $('claudeOpts').classList.toggle('hidden', !claude);
}

function save() {
  ACTION_FIELDS.forEach(f => { settings[f] = $(f).value; });
  GLOBAL_FIELDS.forEach(f => { globalSettings[f] = $(f).value; });
  websocket.send(JSON.stringify({ event: 'setSettings', context: uuid, payload: settings }));
  websocket.send(JSON.stringify({ event: 'setGlobalSettings', context: uuid, payload: globalSettings }));
  toggle();
}

document.querySelectorAll('input, select').forEach(el => el.addEventListener('change', save));
