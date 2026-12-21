#!/usr/bin/env node
// Local helper for the AI Usage Stream Dock plugin.
// Reads usage from files already on this machine (no login needed) and serves
// it as JSON on 127.0.0.1 so the sandboxed plugin can display it.
//
//   Claude  : token counts from Claude Code transcripts (~/.claude/projects/**/*.jsonl)
//   Copilot : premium request quota, using the sign-in your editor already stored
//
// Zero dependencies. Run:  node usage-server.js   (env PORT to change the port)

const fs = require('fs');
const os = require('os');
const path = require('path');
const http = require('http');
const https = require('https');
const { execFile } = require('child_process');

const PORT = Number(process.env.PORT) || 47821;
const HOUR = 3600e3;
const BLOCK = 5 * HOUR;
const HISTORY_DAYS = 30;

// ---------- Claude (Claude Code transcripts) ----------

function claudeDirs() {
  const env = process.env.CLAUDE_CONFIG_DIR;
  const roots = env ? env.split(',') : [path.join(os.homedir(), '.claude'), path.join(os.homedir(), '.config', 'claude')];
  return roots.map(r => path.join(r.trim(), 'projects')).filter(d => fs.existsSync(d));
}

function* walk(dir) {
  for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
    const p = path.join(dir, e.name);
    if (e.isDirectory()) yield* walk(p);
    else if (e.name.endsWith('.jsonl')) yield p;
  }
}

const fileCache = new Map(); // path -> { sig, entries }

function parseFile(file) {
  const st = fs.statSync(file);
  const sig = st.mtimeMs + ':' + st.size;
  const hit = fileCache.get(file);
  if (hit && hit.sig === sig) return hit.entries;

  const entries = [];
  for (const line of fs.readFileSync(file, 'utf8').split('\n')) {
    if (!line.includes('"usage"')) continue;
    let j;
    try { j = JSON.parse(line); } catch { continue; }
    const u = j.message && j.message.usage;
    if (!u || !j.timestamp) continue;
    const t = Date.parse(j.timestamp);
    if (!t) continue;
    // cache reads are excluded: they are cheap and would swamp the numbers
    const tokens = (u.input_tokens || 0) + (u.output_tokens || 0) + (u.cache_creation_input_tokens || 0);
    entries.push({ t, tokens, id: (j.message.id || '') + ':' + (j.requestId || '') });
  }
  fileCache.set(file, { sig, entries });
  return entries;
}

function loadClaudeEntries() {
  const cutoff = Date.now() - HISTORY_DAYS * 24 * HOUR;
  const seen = new Set();
  const all = [];
  for (const dir of claudeDirs()) {
    for (const f of walk(dir)) {
      if (fs.statSync(f).mtimeMs < cutoff) continue;
      for (const e of parseFile(f)) {
        if (e.t < cutoff) continue;
        if (e.id !== ':') { if (seen.has(e.id)) continue; seen.add(e.id); } // streamed msgs repeat
        all.push(e);
      }
    }
  }
  return all.sort((a, b) => a.t - b.t);
}

// Group into 5-hour windows the way ccusage does: a window starts at the hour
// of its first message and lasts 5 hours.
function buildBlocks(entries) {
  const blocks = [];
  let cur = null;
  for (const e of entries) {
    if (!cur || e.t >= cur.end || e.t - cur.last >= BLOCK) {
      const start = Math.floor(e.t / HOUR) * HOUR;
      cur = { start, end: start + BLOCK, last: e.t, tokens: 0 };
      blocks.push(cur);
    }
    cur.tokens += e.tokens;
    cur.last = e.t;
  }
  return blocks;
}

function claudeUsage() {
  if (!claudeDirs().length) throw new Error('No Claude Code data found');
  const entries = loadClaudeEntries();
  const now = Date.now();
  const blocks = buildBlocks(entries);
  const last = blocks[blocks.length - 1];
  const active = last && now < last.end ? last : null;
  const maxBlock = blocks.reduce((m, b) => Math.max(m, b.tokens), 0);

  const startOfDay = new Date(); startOfDay.setHours(0, 0, 0, 0);
  const sum = since => entries.filter(e => e.t >= since).reduce((s, e) => s + e.tokens, 0);
  const today = sum(startOfDay.getTime());
  const week = sum(now - 7 * 24 * HOUR);

  // maxima of earlier periods, used as the default "limit"
  const dayTotals = {};
  for (const e of entries) { const k = new Date(e.t).toDateString(); dayTotals[k] = (dayTotals[k] || 0) + e.tokens; }
  const maxDay = Math.max(0, ...Object.values(dayTotals));

  return {
    block: { used: active ? active.tokens : 0, autoLimit: maxBlock, resetsAt: active ? active.end : null },
    today: { used: today, autoLimit: maxDay, resetsAt: startOfDay.getTime() + 24 * HOUR },
    week: { used: week, autoLimit: Math.max(maxBlock * 4, week), resetsAt: null }
  };
}

// ---------- Copilot ----------

// VS Code keeps its GitHub sign-in in encrypted secret storage, so there is no
// plain file to read. We try (in order): a token saved by `--login-copilot`,
// files written by other Copilot clients, and the GitHub CLI.
const OWN_TOKEN_FILE = path.join(os.homedir(), '.ai-usage-helper.json');
const COPILOT_CLIENT_ID = 'Iv1.b507a08c87ecfe98'; // the public OAuth app used by Copilot editor plugins

function readOwnToken() {
  try { return JSON.parse(fs.readFileSync(OWN_TOKEN_FILE, 'utf8')).copilotToken || null; } catch { return null; }
}

function copilotTokensFromFiles() {
  const dirs = [path.join(os.homedir(), '.config', 'github-copilot')];
  if (process.env.LOCALAPPDATA) dirs.unshift(path.join(process.env.LOCALAPPDATA, 'github-copilot'));
  const found = [];
  for (const d of dirs) {
    for (const name of ['apps.json', 'hosts.json']) {
      try {
        const j = JSON.parse(fs.readFileSync(path.join(d, name), 'utf8'));
        for (const [k, v] of Object.entries(j)) {
          if (k.startsWith('github.com') && v && v.oauth_token) found.push(v.oauth_token);
        }
      } catch { /* try next */ }
    }
  }
  return found;
}

function copilotTokenFromGh() {
  return new Promise(resolve =>
    execFile('gh', ['auth', 'token'], { timeout: 5000, shell: process.platform === 'win32' },
      (err, out) => resolve(err ? null : out.trim() || null)));
}

function request(url, { method = 'GET', headers = {}, body } = {}) {
  return new Promise((resolve, reject) => {
    const req = https.request(url, { method, headers }, res => {
      let b = '';
      res.on('data', c => (b += c));
      res.on('end', () => {
        let json = null;
        try { json = JSON.parse(b); } catch { /* not json */ }
        resolve({ status: res.statusCode, json });
      });
    });
    req.on('error', reject);
    if (body) req.write(body);
    req.end();
  });
}

async function fetchQuota(token) {
  // Undocumented endpoint, same one the editor extensions use.
  const r = await request('https://api.github.com/copilot_internal/user', {
    headers: {
      Authorization: 'token ' + token,
      Accept: 'application/json',
      'User-Agent': 'GitHubCopilotChat/0.26.0',
      'Editor-Version': 'vscode/1.99.0'
    }
  });
  if (r.status !== 200) return { status: r.status };
  const q = r.json && r.json.quota_snapshots && r.json.quota_snapshots.premium_interactions;
  if (!q) return { status: 'no quota data' };
  return {
    data: {
      unlimited: !!q.unlimited,
      limit: q.entitlement,
      used: Math.max(0, q.entitlement - q.remaining),
      resetsAt: r.json.quota_reset_date ? Date.parse(r.json.quota_reset_date) : null
    }
  };
}

let copilotCache = null; // quota changes slowly; don't hammer the API
async function copilotUsage() {
  if (copilotCache && Date.now() - copilotCache.at < 60e3) return copilotCache.data;

  const candidates = [readOwnToken(), ...copilotTokensFromFiles()].filter(Boolean);
  const gh = await copilotTokenFromGh();
  if (gh) candidates.push(gh);
  if (!candidates.length) throw new Error('No Copilot token. Run copilot-login.cmd once');

  let lastStatus;
  for (const token of candidates) {
    const r = await fetchQuota(token);
    if (r.data) { copilotCache = { at: Date.now(), data: r.data }; return r.data; }
    lastStatus = r.status;
  }
  throw new Error(`Copilot rejected token (${lastStatus}). Run copilot-login.cmd`);
}

// One-time GitHub device login (same flow as `gh auth login`); stores the token locally.
async function loginCopilot() {
  const form = o => new URLSearchParams(o).toString();
  const hdr = { Accept: 'application/json', 'Content-Type': 'application/x-www-form-urlencoded' };
  const start = (await request('https://github.com/login/device/code', {
    method: 'POST', headers: hdr, body: form({ client_id: COPILOT_CLIENT_ID, scope: 'read:user' })
  })).json;
  if (!start || !start.device_code) throw new Error('Could not start GitHub login');

  console.log(`\nOpen ${start.verification_uri} and enter the code:  ${start.user_code}\n`);
  let interval = (start.interval || 5) * 1000;
  const deadline = Date.now() + start.expires_in * 1000;
  while (Date.now() < deadline) {
    await new Promise(r => setTimeout(r, interval));
    const r = (await request('https://github.com/login/oauth/access_token', {
      method: 'POST', headers: hdr,
      body: form({ client_id: COPILOT_CLIENT_ID, device_code: start.device_code, grant_type: 'urn:ietf:params:oauth:grant-type:device_code' })
    })).json || {};
    if (r.access_token) {
      fs.writeFileSync(OWN_TOKEN_FILE, JSON.stringify({ copilotToken: r.access_token }), { mode: 0o600 });
      console.log('Signed in. Token saved to ' + OWN_TOKEN_FILE);
      return;
    }
    if (r.error === 'slow_down') interval += 5000;
    else if (r.error && r.error !== 'authorization_pending') throw new Error(r.error);
  }
  throw new Error('Login timed out');
}

// ---------- server ----------

async function collect() {
  const out = {};
  try { out.claude = claudeUsage(); } catch (e) { out.claudeError = e.message; }
  try { out.copilot = await copilotUsage(); } catch (e) { out.copilotError = e.message; }
  return out;
}

if (require.main === module && process.argv.includes('--login-copilot')) {
  loginCopilot().catch(e => { console.error(e.message); process.exit(1); });
} else if (require.main === module) {
  const server = http.createServer(async (req, res) => {
    res.setHeader('Access-Control-Allow-Origin', '*');
    res.setHeader('Content-Type', 'application/json');
    if (req.url.split('?')[0] !== '/usage') { res.statusCode = 404; return res.end('{}'); }
    res.end(JSON.stringify(await collect()));
  });
  server.on('error', e => {
    if (e.code === 'EADDRINUSE') { console.log('Helper already running on port ' + PORT); process.exit(0); }
    throw e;
  });
  server.listen(PORT, '127.0.0.1', () => console.log(`AI usage helper on http://127.0.0.1:${PORT}/usage`));
}

module.exports = { collect, claudeUsage, buildBlocks };
