// Data providers. Each returns { used, limit, unit, label, detail }.

const Providers = {
  // GitHub Copilot premium requests for the current month.
  // Needs a fine-grained PAT with "Plan" (user) read permission.
  async copilot(global, settings) {
    const user = (global.githubUser || '').trim();
    const token = (global.githubToken || '').trim();
    if (!user || !token) throw new Error('Set GitHub user + token');

    const now = new Date();
    const url = `https://api.github.com/users/${encodeURIComponent(user)}` +
      `/settings/billing/premium_request/usage?year=${now.getUTCFullYear()}&month=${now.getUTCMonth() + 1}`;
    const res = await fetch(url, {
      headers: {
        Accept: 'application/vnd.github+json',
        Authorization: `Bearer ${token}`,
        'X-GitHub-Api-Version': '2022-11-28'
      }
    });
    if (!res.ok) throw new Error(`GitHub ${res.status}`);
    const body = await res.json();
    const items = (body.usageItems || []).filter(i => /copilot/i.test(i.product || i.sku || 'copilot'));
    const used = items.reduce((s, i) => s + (Number(i.grossQuantity) || 0), 0);
    return {
      used,
      limit: Number(settings.copilotLimit) || 300,
      unit: 'req',
      label: 'Copilot',
      detail: 'premium requests'
    };
  },

  // Claude API spend for the current month via the Admin API cost report.
  // Needs an organization Admin API key (sk-ant-admin...). Personal Pro/Max
  // subscriptions have no API for usage.
  async claude(global, settings) {
    const key = (global.anthropicAdminKey || '').trim();
    if (!key) throw new Error('Set Anthropic admin key');

    const now = new Date();
    const start = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), 1)).toISOString();
    let cents = 0;
    let page = null;
    do {
      const url = 'https://api.anthropic.com/v1/organizations/cost_report' +
        `?starting_at=${encodeURIComponent(start)}&bucket_width=1d&limit=31` +
        (page ? `&page=${encodeURIComponent(page)}` : '');
      const res = await fetch(url, {
        headers: {
          'x-api-key': key,
          'anthropic-version': '2023-06-01',
          'anthropic-dangerous-direct-browser-access': 'true'
        }
      });
      if (!res.ok) throw new Error(`Anthropic ${res.status}`);
      const body = await res.json();
      for (const bucket of body.data || []) {
        for (const r of bucket.results || []) cents += parseFloat(r.amount) || 0;
      }
      page = body.has_more ? body.next_page : null;
    } while (page);

    return {
      used: cents / 100, // amounts are reported in cents
      limit: Number(settings.claudeBudget) || 50,
      unit: '$',
      label: 'Claude',
      detail: 'API spend'
    };
  }
};
