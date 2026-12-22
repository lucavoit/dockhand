using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dockhand.Core.Security;

namespace Dockhand.Actions.AiUsage;

public sealed record CopilotQuota(bool Unlimited, long Limit, long Used, DateTimeOffset? ResetsAt);

/// <summary>GitHub has no usable sign-in for Copilot; signing in again fixes it.</summary>
public sealed class CopilotSignInException(string message) : InvalidOperationException(message);

/// <summary>
/// GitHub Copilot premium-request quota, ported from usage-server.js. Token sources, in order:
/// the "copilot" secret (set by <c>Dockhand copilot-login</c>), the sign-in of the old AI Usage
/// plugin, files written by other Copilot clients, then <c>gh auth token</c>. Uses the undocumented endpoint the editor extensions use.
/// </summary>
public sealed class CopilotQuotaClient(HttpClient http, ISecretStore secrets)
{
    public const string SecretName = "copilot";
    public const string ClientId = "Iv1.b507a08c87ecfe98"; // public OAuth app used by Copilot editor plugins
    public static readonly string[] Hosts = ["api.github.com", "github.com"];

    /// <summary>
    /// Where the old AI Usage plugin's helper kept its token, as plain text. If it still works it is
    /// copied to the secret store, so the file isn't needed any more.
    /// </summary>
    internal string LegacyTokenFile { get; init; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ai-usage-helper.json");

    public async Task<CopilotQuota> GetQuotaAsync(CancellationToken ct)
    {
        var candidates = new List<string>();
        if (secrets.Get(SecretName) is { Length: > 0 } own)
            candidates.Add(own);
        var legacy = LegacyToken();
        if (legacy is not null)
            candidates.Add(legacy);
        candidates.AddRange(TokensFromFiles());
        if (await TokenFromGhAsync(ct) is { } gh)
            candidates.Add(gh);
        if (candidates.Count == 0)
            throw new CopilotSignInException("No Copilot token. Run: Dockhand copilot-login");

        string? lastStatus = null;
        var serverTrouble = false;
        foreach (var token in candidates.Distinct())
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/copilot_internal/user");
            request.Headers.Authorization = new AuthenticationHeaderValue("token", token);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.UserAgent.ParseAdd("GitHubCopilotChat/0.26.0");
            request.Headers.Add("Editor-Version", "vscode/1.99.0");
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                lastStatus = ((int)response.StatusCode).ToString();
                serverTrouble |= (int)response.StatusCode is 429 or >= 500;
                continue;
            }
            var json = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            if (ParseQuota(json) is { } quota)
            {
                if (token == legacy && token != secrets.Get(SecretName))
                    Adopt(token);
                return quota;
            }
            lastStatus = "no quota data";
        }
        if (serverTrouble)
            throw new HttpRequestException($"GitHub is not answering ({lastStatus})");
        throw new CopilotSignInException($"Copilot rejected token ({lastStatus}). Run: Dockhand copilot-login");
    }

    private string? LegacyToken()
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(LegacyTokenFile));
            return json.RootElement.TryGetProperty("copilotToken", out var t) && t.GetString() is { Length: > 0 } token ? token : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null; // the old plugin was never signed in here
        }
    }

    private void Adopt(string token)
    {
        try
        {
            secrets.Set(SecretName, token);
        }
        catch (Exception ex) when (ex is NotSupportedException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Can't store it: the file keeps working.
        }
    }

    internal static CopilotQuota? ParseQuota(JsonElement json)
    {
        if (!json.TryGetProperty("quota_snapshots", out var snapshots) ||
            !snapshots.TryGetProperty("premium_interactions", out var q))
            return null;
        var unlimited = q.TryGetProperty("unlimited", out var u) && u.ValueKind == JsonValueKind.True;
        var entitlement = q.TryGetProperty("entitlement", out var e) && e.TryGetInt64(out var ev) ? ev : 0;
        var remaining = q.TryGetProperty("remaining", out var r) && r.TryGetDouble(out var rv) ? (long)rv : 0;
        DateTimeOffset? resets = json.TryGetProperty("quota_reset_date", out var d) && DateTimeOffset.TryParse(d.GetString(), out var dv) ? dv : null;
        return new CopilotQuota(unlimited, entitlement, Math.Max(0, entitlement - remaining), resets);
    }

    private static IEnumerable<string> TokensFromFiles()
    {
        var dirs = new List<string> { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "github-copilot") };
        if (Environment.GetEnvironmentVariable("LOCALAPPDATA") is { Length: > 0 } local)
            dirs.Insert(0, Path.Combine(local, "github-copilot"));
        foreach (var dir in dirs)
        {
            foreach (var name in new[] { "apps.json", "hosts.json" })
            {
                var file = Path.Combine(dir, name);
                if (!File.Exists(file))
                    continue;
                JsonElement root;
                try { root = JsonDocument.Parse(File.ReadAllText(file)).RootElement; }
                catch { continue; }
                foreach (var prop in root.EnumerateObject())
                {
                    if (prop.Name.StartsWith("github.com", StringComparison.Ordinal) &&
                        prop.Value.ValueKind == JsonValueKind.Object &&
                        prop.Value.TryGetProperty("oauth_token", out var token) && token.GetString() is { Length: > 0 } t)
                        yield return t;
                }
            }
        }
    }

    private static async Task<string?> TokenFromGhAsync(CancellationToken ct)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("gh", "auth token")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (process is null)
                return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0 && output.Trim() is { Length: > 0 } t ? t : null;
        }
        catch
        {
            return null; // gh not installed or not signed in
        }
    }

    /// <summary>One-time GitHub device login (same flow as gh auth login); stores the token as the "copilot" secret.</summary>
    /// <param name="open">Called with the page to enter the code on, to open it in the browser.</param>
    public async Task LoginAsync(Action<string> prompt, CancellationToken ct, Action<string>? open = null)
    {
        var start = await PostFormAsync("https://github.com/login/device/code",
            new() { ["client_id"] = ClientId, ["scope"] = "read:user" }, ct);
        if (!start.TryGetProperty("device_code", out var device))
            throw new InvalidOperationException("GitHub did not start the sign-in" + (start.TryGetProperty("message", out var why) ? $": {why.GetString()}" : "."));
        var deviceCode = device.GetString()!;
        var page = start.GetProperty("verification_uri").GetString()!;
        prompt($"Open {page} and enter the code: {start.GetProperty("user_code").GetString()}");
        if (page.StartsWith("https://github.com/", StringComparison.Ordinal))
            open?.Invoke(page);

        var interval = TimeSpan.FromSeconds(start.TryGetProperty("interval", out var i) ? i.GetInt32() : 5);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(start.GetProperty("expires_in").GetInt32());
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(interval, ct);
            var result = await PostFormAsync("https://github.com/login/oauth/access_token", new()
            {
                ["client_id"] = ClientId,
                ["device_code"] = deviceCode,
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            }, ct);
            if (result.TryGetProperty("access_token", out var token))
            {
                secrets.Set(SecretName, token.GetString()!);
                return;
            }
            var error = result.TryGetProperty("error", out var e) ? e.GetString() : null;
            if (error == "slow_down")
                interval += TimeSpan.FromSeconds(5);
            else if (error is not null and not "authorization_pending")
                throw new InvalidOperationException(error);
        }
        throw new TimeoutException("Login timed out");
    }

    private async Task<JsonElement> PostFormAsync(string url, Dictionary<string, string> form, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await http.SendAsync(request, ct);
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }
}
