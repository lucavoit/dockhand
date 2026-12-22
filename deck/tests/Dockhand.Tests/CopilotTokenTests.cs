using System.Net;
using Dockhand.Actions.AiUsage;
using Dockhand.Core.Security;

namespace Dockhand.Tests;

public sealed class CopilotTokenTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "ai-usage-" + Guid.NewGuid().ToString("N") + ".json");

    /// <summary>Answers like GitHub: quota for the one valid token, 401 for any other.</summary>
    private sealed class GitHub(string valid) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(request.Headers.Authorization?.Parameter == valid
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"quota_snapshots":{"premium_interactions":{"entitlement":300,"remaining":200}}}""", System.Text.Encoding.UTF8, "application/json"),
                }
                : new HttpResponseMessage(HttpStatusCode.Unauthorized));
    }

    private CopilotQuotaClient Client(ISecretStore secrets) => new(new HttpClient(new GitHub("old")), secrets) { LegacyTokenFile = _file };

    [Fact]
    public async Task The_old_plugins_sign_in_is_used_and_moved_to_the_secret_store()
    {
        File.WriteAllText(_file, """{"copilotToken":"old"}""");
        var secrets = new MemorySecretStore();
        Assert.Equal(100, (await Client(secrets).GetQuotaAsync(CancellationToken.None)).Used);
        Assert.Equal("old", secrets.Get(CopilotQuotaClient.SecretName));

        File.Delete(_file);
        Assert.Equal(100, (await Client(secrets).GetQuotaAsync(CancellationToken.None)).Used);
    }

    [Fact]
    public async Task A_rejected_or_broken_old_sign_in_is_not_stored()
    {
        foreach (var content in new[] { """{"copilotToken":"expired"}""", "not json", "[]", """{"copilotToken":5}""" })
        {
            File.WriteAllText(_file, content);
            var secrets = new MemorySecretStore();
            await Assert.ThrowsAsync<CopilotSignInException>(() => Client(secrets).GetQuotaAsync(CancellationToken.None));
            Assert.Null(secrets.Get(CopilotQuotaClient.SecretName));
        }
    }

    [Fact]
    public async Task Pressing_the_key_signs_in_only_when_that_would_help()
    {
        var secrets = new MemorySecretStore();
        var service = new AiUsageService(new ClaudeUsageReader([]), Client(secrets));
        var opened = 0;
        var window = new TaskCompletionSource();
        service.OpenSignIn = async _ =>
        {
            opened++;
            await window.Task;
            secrets.Set(CopilotQuotaClient.SecretName, "old");
        };
        var action = new AiUsageAction(service);
        action.BindSettings(System.Text.Json.JsonSerializer.SerializeToElement(new { provider = "copilot" }));

        await action.OnKeyDownAsync();
        Assert.True(service.Current.CopilotNeedsSignIn);
        await action.OnKeyDownAsync(); // the window is still open: no second one
        Assert.Equal(1, opened);

        window.SetResult();
        await Wait.Until(() => service.Current.Copilot is not null, because: "quota after signing in");
        Assert.False(service.Current.CopilotNeedsSignIn);
    }

    [Fact]
    public async Task Trouble_at_GitHub_does_not_ask_for_a_sign_in()
    {
        var secrets = new MemorySecretStore();
        secrets.Set(CopilotQuotaClient.SecretName, "any");
        var client = new CopilotQuotaClient(new HttpClient(new Down()), secrets) { LegacyTokenFile = _file };
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetQuotaAsync(CancellationToken.None));
    }

    /// <summary>GitHub's device login: a code, "pending" once, then the token.</summary>
    private sealed class DeviceLogin : HttpMessageHandler
    {
        private int _polls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.RequestUri!.AbsolutePath == "/login/device/code"
                ? """{"device_code":"d","user_code":"ABCD-1234","verification_uri":"https://github.com/login/device","expires_in":60,"interval":0}"""
                : _polls++ == 0 ? """{"error":"authorization_pending"}""" : """{"access_token":"new"}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
        }
    }

    [Fact]
    public async Task Sign_in_shows_the_code_opens_the_page_and_stores_the_token()
    {
        var secrets = new MemorySecretStore();
        string? shown = null, opened = null;
        await new CopilotQuotaClient(new HttpClient(new DeviceLogin()), secrets).LoginAsync(t => shown = t, CancellationToken.None, u => opened = u);
        Assert.Contains("ABCD-1234", shown);
        Assert.Equal("https://github.com/login/device", opened);
        Assert.Equal("new", secrets.Get(CopilotQuotaClient.SecretName));
    }

    private sealed class Down : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }

    public void Dispose() => File.Delete(_file);
}
