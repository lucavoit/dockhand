using System.Net;
using Dockhand.Core;
using Dockhand.Core.Remote;
using Dockhand.Core.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Dockhand.Tests;

public class SecurityTests
{
    private sealed class Ok : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }

    [Fact]
    public void Deck_http_clients_do_not_follow_redirects()
    {
        var services = new ServiceCollection();
        services.AddDeckHttpClient<Client>("example.com");
        using var sp = services.BuildServiceProvider();
        HttpMessageHandler? handler = sp.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(nameof(Client));
        while (handler is DelegatingHandler d)
            handler = d.InnerHandler;
        Assert.False(Assert.IsType<SocketsHttpHandler>(handler).AllowAutoRedirect);
    }

    private sealed class Client(HttpClient http)
    {
        public HttpClient Http { get; } = http;
    }

    [Fact]
    public async Task Control_pipe_belongs_to_the_user_even_when_elevated()
    {
        var name = "dockhand-test-" + Guid.NewGuid().ToString("N");
        await using var server = DeckPipe.CreateServer(name);
        var accepted = server.WaitForConnectionAsync(TestContext.Current.CancellationToken);
        await using var client = await DeckPipe.ConnectAsync(name, 5000, TestContext.Current.CancellationToken);
        await accepted;
        // CI runs elevated, where a pipe's default owner is the Administrators group.
        if (OperatingSystem.IsWindows())
            Assert.True(DeckPipe.BelongsToUser(client));
        await using var second = DeckPipe.CreateServer(name); // more than one client at a time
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
