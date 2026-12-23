using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dockhand.Core.Security;

namespace Dockhand.Actions.Toggl;

public sealed record TogglEntry(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("workspace_id")] long WorkspaceId,
    [property: JsonPropertyName("project_id")] long? ProjectId,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("start")] DateTimeOffset? Start = null,
    [property: JsonPropertyName("duration")] long Duration = 0)
{
    /// <summary>A running entry has a negative duration in API v9.</summary>
    [JsonIgnore]
    public bool IsRunning => Duration < 0;

    /// <summary>Time on this entry: up to <paramref name="now"/> while running.</summary>
    public TimeSpan Elapsed(DateTimeOffset now) =>
        IsRunning ? (Start is { } s && now > s ? now - s : TimeSpan.Zero) : TimeSpan.FromSeconds(Duration);
}

public sealed record TogglProject(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("workspace_id")] long WorkspaceId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("color")] string? Color,
    [property: JsonPropertyName("active")] bool Active);

/// <summary>Minimal Toggl Track API v9 client, ported from the earlier Stream Dock plugin. Token: the "toggl" secret.</summary>
public sealed class TogglApi(HttpClient http, ISecretStore secrets)
{
    public const string SecretName = "toggl";
    public const string Host = "api.track.toggl.com";
    private const string Base = "https://api.track.toggl.com/api/v9";

    public bool HasToken => secrets.Get(SecretName) is { Length: > 0 };

    public async Task<long> DefaultWorkspaceAsync(CancellationToken ct) =>
        (await CallAsync<JsonElement>(HttpMethod.Get, "/me", null, ct)).GetProperty("default_workspace_id").GetInt64();

    public async Task<IReadOnlyList<TogglProject>> ProjectsAsync(CancellationToken ct) =>
        await CallAsync<List<TogglProject>>(HttpMethod.Get, "/me/projects", null, ct) ?? [];

    public Task<TogglEntry?> CurrentAsync(CancellationToken ct) =>
        CallAsync<TogglEntry?>(HttpMethod.Get, "/me/time_entries/current", null, ct);

    public Task StopAsync(TogglEntry entry, CancellationToken ct) =>
        CallAsync<JsonElement?>(HttpMethod.Patch, $"/workspaces/{entry.WorkspaceId}/time_entries/{entry.Id}/stop", null, ct);

    /// <summary>Today's entries (local day), newest first, the running one included. One request.</summary>
    public async Task<IReadOnlyList<TogglEntry>> TodayAsync(DateTimeOffset now, CancellationToken ct)
    {
        var start = new DateTimeOffset(now.LocalDateTime.Date, now.Offset);
        var query = $"start_date={Uri.EscapeDataString(start.ToString("O"))}&end_date={Uri.EscapeDataString(start.AddDays(1).ToString("O"))}";
        return await CallAsync<List<TogglEntry>>(HttpMethod.Get, "/me/time_entries?" + query, null, ct) ?? [];
    }

    public Task<TogglEntry?> StartAsync(long workspaceId, long? projectId, string? description, CancellationToken ct) =>
        CallAsync<TogglEntry?>(HttpMethod.Post, $"/workspaces/{workspaceId}/time_entries", new
        {
            created_with = "dockhand",
            workspace_id = workspaceId,
            project_id = projectId,
            description = description ?? "",
            start = DateTimeOffset.UtcNow.ToString("O"),
            duration = -1,
        }, ct);

    private async Task<T?> CallAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var token = secrets.Get(SecretName);
        if (string.IsNullOrEmpty(token))
            throw new InvalidOperationException("No Toggl token. Run: Dockhand secret set toggl");

        using var request = new HttpRequestMessage(method, Base + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(token + ":api_token")));
        if (body is not null)
            request.Content = JsonContent.Create(body);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException("Toggl unreachable");
        }
        using (response)
        {
            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                    throw new InvalidOperationException("Invalid API token");
                case HttpStatusCode.PaymentRequired or HttpStatusCode.TooManyRequests:
                    throw new InvalidOperationException("Toggl quota reached");
            }
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Toggl {(int)response.StatusCode}");
            var text = await response.Content.ReadAsStringAsync(ct);
            return string.IsNullOrWhiteSpace(text) || text == "null" ? default : JsonSerializer.Deserialize<T>(text);
        }
    }
}
