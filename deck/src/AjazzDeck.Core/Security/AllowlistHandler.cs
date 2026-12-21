namespace AjazzDeck.Core.Security;

/// <summary>
/// Refuses requests to hosts a service did not declare, and anything that is not HTTPS.
/// A guard rail against mistakes (a typo'd URL, a token sent to the wrong API), not a sandbox.
/// </summary>
public sealed class AllowlistHandler(params string[] hosts) : DelegatingHandler
{
    private readonly HashSet<string> _hosts = new(hosts, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> Hosts => _hosts;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri ?? throw new InvalidOperationException("Request has no URI.");
        if (uri.Scheme != Uri.UriSchemeHttps || !_hosts.Contains(uri.Host))
            throw new HttpRequestException($"Blocked request to {uri.Scheme}://{uri.Host}: not in this service's allowlist ({string.Join(", ", _hosts)}).");
        return base.SendAsync(request, cancellationToken);
    }
}
