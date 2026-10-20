// Data providers. Each returns { used, limit, unit, label, resetsAt }.
// Everything comes from the local helper (helper/usage-server.js), which reads
// usage from files on this machine, so no credentials are needed here.

async function fetchHelper(global) {
  const base = (global.helperUrl || 'http://127.0.0.1:47821').replace(/\/$/, '');
  let res;
  try {
    res = await fetch(base + '/usage');
  } catch {
    throw new Error('Helper not running');
  }
  if (!res.ok) throw new Error('Helper ' + res.status);
  return res.json();
}

const Providers = {
  async copilot(global) {
    const d = await fetchHelper(global);
    if (d.copilotError) throw new Error(d.copilotError);
    const c = d.copilot;
    return { used: c.used, limit: c.unlimited ? 0 : c.limit, unit: 'req', label: 'Copilot', resetsAt: c.resetsAt };
  },

  async claude(global, settings) {
    const d = await fetchHelper(global);
    if (d.claudeError) throw new Error(d.claudeError);
    const metric = ['block', 'today', 'week'].includes(settings.claudeMetric) ? settings.claudeMetric : 'block';
    const m = d.claude[metric];
    const custom = Number(settings.claudeLimit) * 1000; // entered in thousands of tokens
    return {
      used: m.used,
      limit: custom > 0 ? custom : m.autoLimit,
      unit: 'tok',
      label: { block: 'Claude 5h', today: 'Claude day', week: 'Claude 7d' }[metric],
      resetsAt: m.resetsAt
    };
  }
};
