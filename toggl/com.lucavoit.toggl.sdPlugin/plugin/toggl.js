// Minimal Toggl Track API v9 client, shared by the plugin and the property inspector.
// Auth is HTTP basic with the profile API token as username and the literal "api_token" as password.

const Toggl = {
  base: 'https://api.track.toggl.com/api/v9',

  async call(token, method, path, body) {
    if (!token) throw new Error('No API token');
    let res;
    try {
      res = await fetch(this.base + path, {
        method,
        headers: {
          'Authorization': 'Basic ' + btoa(token + ':api_token'),
          'Content-Type': 'application/json'
        },
        body: body ? JSON.stringify(body) : undefined
      });
    } catch {
      throw new Error('Toggl unreachable');
    }
    if (res.status === 401 || res.status === 403) throw new Error('Invalid API token');
    if (res.status === 402 || res.status === 429) throw new Error('Toggl quota reached');
    if (!res.ok) throw new Error('Toggl ' + res.status);
    const text = await res.text();
    return text ? JSON.parse(text) : null;
  },

  me: token => Toggl.call(token, 'GET', '/me'),
  projects: token => Toggl.call(token, 'GET', '/me/projects'),
  current: token => Toggl.call(token, 'GET', '/me/time_entries/current'),

  stop: (token, entry) =>
    Toggl.call(token, 'PATCH', `/workspaces/${entry.workspace_id}/time_entries/${entry.id}/stop`),

  start: (token, workspaceId, projectId, description) =>
    Toggl.call(token, 'POST', `/workspaces/${workspaceId}/time_entries`, {
      created_with: 'ajazz-streamdock-toggl',
      workspace_id: workspaceId,
      project_id: projectId,
      description: description || '',
      start: new Date().toISOString(),
      duration: -1
    })
};
