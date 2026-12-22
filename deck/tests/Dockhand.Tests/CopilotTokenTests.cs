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
            await Assert.ThrowsAsync<InvalidOperationException>(() => Client(secrets).GetQuotaAsync(CancellationToken.None));
            Assert.Null(secrets.Get(CopilotQuotaClient.SecretName));
        }
    }

    public void Dispose() => File.Delete(_file);
}
