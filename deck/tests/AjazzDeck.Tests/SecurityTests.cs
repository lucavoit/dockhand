using System.Net;
using AjazzDeck.Core.Security;

namespace AjazzDeck.Tests;

public class SecurityTests
{
    private sealed class Ok : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }

    [Fact]
    public async Task Allowlist_blocks_other_hosts_and_plain_http()
    {
        using var http = new HttpClient(new AllowlistHandler("api.track.toggl.com") { InnerHandler = new Ok() });
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("https://api.track.toggl.com/api/v9/me")).StatusCode);
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("https://evil.example/steal"));
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("http://api.track.toggl.com/api/v9/me"));
    }
}
