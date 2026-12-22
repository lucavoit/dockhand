using System.Text.Json.Nodes;
using Dockhand.Core.Actions;
using Dockhand.Core.Security;

namespace Dockhand.Actions.Toggl;

/// <summary>
/// The project dropdown of the "Toggl project" key. One request per editor session, because the
/// free plan allows few; failures aren't retried until someone asks for a reload.
/// </summary>
public sealed class TogglProjectOptions(TogglApi api, ISecretStore secrets) : ISettingOptions
{
    private Task<IReadOnlyList<SettingOption>>? _loaded;

    public IReadOnlyList<string> Keys { get; } = ["projectId", "workspaceId", "projectName", "projectColor"];
    public string NameKey => "projectName";
    public string? ColorKey => "projectColor";
    public string NoneLabel => "Stop only (no project)";
    public string TokenLabel => "Toggl API token";
    public string TokenHelp => "Copy it from the bottom of track.toggl.com/profile. It is kept in Windows Credential Manager and shared by all Toggl keys.";
    public bool Connected => api.HasToken;

    public Task<IReadOnlyList<SettingOption>> LoadAsync(bool refresh = false, CancellationToken ct = default)
    {
        if (!Connected)
            return Task.FromResult<IReadOnlyList<SettingOption>>([]);
        if (refresh || _loaded is null)
            _loaded = FetchAsync(ct);
        return _loaded;
    }

    public async Task ConnectAsync(string token, CancellationToken ct = default)
    {
        var previous = secrets.Get(TogglApi.SecretName);
        secrets.Set(TogglApi.SecretName, token.Trim());
        try
        {
            await LoadAsync(refresh: true, ct);
        }
        catch
        {
            _loaded = null;
            if (previous is { Length: > 0 })
                secrets.Set(TogglApi.SecretName, previous);
            else
                secrets.Delete(TogglApi.SecretName);
            throw;
        }
    }

    private async Task<IReadOnlyList<SettingOption>> FetchAsync(CancellationToken ct) =>
        [.. (await api.ProjectsAsync(ct))
            .Where(p => p.Active)
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(p => new SettingOption(p.Name, p.Color, new Dictionary<string, JsonNode?>
            {
                ["projectId"] = p.Id,
                ["workspaceId"] = p.WorkspaceId,
                ["projectName"] = p.Name,
                ["projectColor"] = p.Color,
            }))];
}
