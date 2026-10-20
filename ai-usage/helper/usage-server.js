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

function copilotTokenFromFiles() {
  const dirs = process.platform === 'win32'
    ? [path.join(process.env.LOCALAPPDATA || '', 'github-copilot')]
    : [path.join(os.homedir(), '.config', 'github-copilot')];
  for (const d of dirs) {
    for (const name of ['apps.json', 'hosts.json']) {
      try {
        const j = JSON.parse(fs.readFileSync(path.join(d, name), 'utf8'));
        for (const [k, v] of Object.entries(j)) {
          if (k.startsWith('github.com') && v && v.oauth_token) return v.oauth_token;
        }
      } catch { /* try next */ }
    }
  }
  return null;
}

function copilotTokenFromGh() {
  return new Promise(resolve =>
    execFile('gh', ['auth', 'token'], { timeout: 5000 }, (err, out) => resolve(err ? null : out.trim() || null)));
}

function getJson(url, headers) {
  return new Promise((resolve, reject) => {
    https.get(url, { headers }, res => {
      let b = '';
      res.on('data', c => (b += c));
      res.on('end', () => res.statusCode === 200
        ? resolve(JSON.parse(b))
        : reject(new Error('GitHub ' + res.statusCode)));
    }).on('error', reject);
  });
}

let copilotCache = null; // quota changes slowly; don't hammer the API
async function copilotUsage() {
  if (copilotCache && Date.now() - copilotCache.at < 60e3) return copilotCache.data;
  const token = copilotTokenFromFiles() || await copilotTokenFromGh();
  if (!token) throw new Error('Sign in to Copilot in VS Code first');

  // Undocumented endpoint, same one the editor extensions use.
  const j = await getJson('https://api.github.com/copilot_internal/user', {
    Authorization: 'token ' + token,
    Accept: 'application/json',
    'User-Agent': 'GitHubCopilotChat/0.26.0',
    'Editor-Version': 'vscode/1.99.0'
  });
  const q = j.quota_snapshots && j.quota_snapshots.premium_interactions;
  if (!q) throw new Error('No premium quota in response');
  const data = {
    unlimited: !!q.unlimited,
    limit: q.entitlement,
    used: Math.max(0, q.entitlement - q.remaining),
    resetsAt: j.quota_reset_date ? Date.parse(j.quota_reset_date) : null
  };
  copilotCache = { at: Date.now(), data };
  return data;
}

// ---------- server ----------

async function collect() {
  const out = {};
  try { out.claude = claudeUsage(); } catch (e) { out.claudeError = e.message; }
  try { out.copilot = await copilotUsage(); } catch (e) { out.copilotError = e.message; }
  return out;
}

if (require.main === module) {
  http.createServer(async (req, res) => {
    res.setHeader('Access-Control-Allow-Origin', '*');
    res.setHeader('Content-Type', 'application/json');
    if (req.url.split('?')[0] !== '/usage') { res.statusCode = 404; return res.end('{}'); }
    res.end(JSON.stringify(await collect()));
  }).listen(PORT, '127.0.0.1', () => console.log(`AI usage helper on http://127.0.0.1:${PORT}/usage`));
}

module.exports = { collect, claudeUsage, buildBlocks };
