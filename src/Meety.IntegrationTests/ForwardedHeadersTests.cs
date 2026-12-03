using System.Net;
using System.Net.Http.Json;

namespace Meety.IntegrationTests;

/// <summary>The visitor's address (rate-limit partition) behind one or more trusted proxies:
/// for example an edge proxy in front of a cluster's ingress controller.</summary>
public sealed class ForwardedHeadersTests
{
    private const string IngressPod = "10.42.0.7";
    private const string EdgeProxy = "172.19.0.2";
    private const string Alice = "198.51.100.7";
    private const string Bob = "203.0.113.9";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>One meeting start per minute per address, so the second start shows whose budget it used.</summary>
    private static MeetyFactory Factory(string peer, params string[] trustedNetworks)
    {
        MeetyFactory factory = new() { PeerAddress = peer };
        factory.Overrides["Meety:Abuse:CreatePerMinute"] = "1";
        for (int i = 0; i < trustedNetworks.Length; i++)
        {
            factory.Overrides[$"Meety:Proxy:TrustedNetworks:{i}"] = trustedNetworks[i];
        }

        return factory;
    }

    private static async Task<HttpStatusCode> StartAsync(MeetyFactory factory, string forwardedFor)
    {
        using HttpClient client = factory.CreateBrowserClient();
        client.DefaultRequestHeaders.Add("X-Forwarded-For", forwardedFor);
        (await client.PutAsJsonAsync(new Uri("/api/identity", UriKind.Relative), new { displayName = "Visitor" }, Ct)).EnsureSuccessStatusCode();
        using HttpResponseMessage response = await client.PostAsync(new Uri("/api/conferences", UriKind.Relative), null, Ct);
        return response.StatusCode;
    }

    [Fact]
    public async Task TwoTrustedProxies_EachVisitorHasOwnBudget()
    {
        using MeetyFactory factory = Factory(IngressPod, "10.42.0.0/16", "172.19.0.0/16");

        Assert.Equal(HttpStatusCode.Created, await StartAsync(factory, $"{Alice}, {EdgeProxy}"));
        Assert.Equal((HttpStatusCode)429, await StartAsync(factory, $"{Alice}, {EdgeProxy}"));
        Assert.Equal(HttpStatusCode.Created, await StartAsync(factory, $"{Bob}, {EdgeProxy}"));
    }

    [Fact]
    public async Task TwoTrustedProxies_EntriesLeftOfTheVisitorCannotEscapeTheLimit()
    {
        using MeetyFactory factory = Factory(IngressPod, "10.42.0.0/16", "172.19.0.0/16");

        Assert.Equal(HttpStatusCode.Created, await StartAsync(factory, $"{Alice}, {EdgeProxy}"));
        // Whatever the visitor sends is to the left of the address the edge proxy saw.
        Assert.Equal((HttpStatusCode)429, await StartAsync(factory, $"192.0.2.1, {Alice}, {EdgeProxy}"));
        Assert.Equal((HttpStatusCode)429, await StartAsync(factory, $"10.42.0.99, {Alice}, {EdgeProxy}"));
    }

    [Fact]
    public async Task OneTrustedProxy_EachVisitorHasOwnBudget()
    {
        using MeetyFactory factory = Factory(EdgeProxy, "172.19.0.0/16");

        Assert.Equal(HttpStatusCode.Created, await StartAsync(factory, Alice));
        Assert.Equal((HttpStatusCode)429, await StartAsync(factory, Alice));
        Assert.Equal(HttpStatusCode.Created, await StartAsync(factory, Bob));
    }

    [Fact]
    public async Task UntrustedPeer_ForwardedAddressesAreIgnored()
    {
        using MeetyFactory factory = Factory("192.0.2.50", "172.19.0.0/16");

        Assert.Equal(HttpStatusCode.Created, await StartAsync(factory, Alice));
        Assert.Equal((HttpStatusCode)429, await StartAsync(factory, Bob));
    }

    [Fact]
    public async Task UntrustedHopInTheChain_StopsThere()
    {
        // The edge proxy is not in the trusted list: its address is the client for every visitor.
        using MeetyFactory factory = Factory(IngressPod, "10.42.0.0/16");

        Assert.Equal(HttpStatusCode.Created, await StartAsync(factory, $"{Alice}, {EdgeProxy}"));
        Assert.Equal((HttpStatusCode)429, await StartAsync(factory, $"{Bob}, {EdgeProxy}"));
    }
}
