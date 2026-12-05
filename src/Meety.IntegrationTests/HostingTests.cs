using System.Net;
using System.Text.Json;

namespace Meety.IntegrationTests;

public sealed class HostingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task HealthLive_Always_Returns200()
    {
        using MeetyFactory factory = new() { LiveKitStatus = null };
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/health/live", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task HealthReady_LiveKitReachable_Returns200()
    {
        using MeetyFactory factory = new() { LiveKitStatus = HttpStatusCode.OK };
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Found)]
    public async Task HealthReady_LiveKitDownOrFailing_Returns503(HttpStatusCode? liveKitStatus)
    {
        using MeetyFactory factory = new() { LiveKitStatus = liveKitStatus };
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task HealthReady_AsksTheRoomApiWithCredentials_AndChangesNothing()
    {
        using MeetyFactory factory = new() { LiveKitStatus = HttpStatusCode.OK };
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), Ct);

        HttpRequestMessage request = Assert.Single(factory.HealthRequests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/twirp/livekit.RoomService/ListRooms", request.RequestUri!.AbsolutePath);
        Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
        Assert.Equal(0, factory.Rooms.Count);
    }

    [Fact]
    public async Task HealthReady_FrequentProbes_CallLiveKitOncePerInterval_LiveStaysUp()
    {
        using MeetyFactory factory = new() { LiveKitStatus = null };
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => client.GetAsync(new Uri("/health/ready", UriKind.Relative), Ct)));
        using HttpResponseMessage live = await client.GetAsync(new Uri("/health/live", UriKind.Relative), Ct);

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode));
        Assert.Single(factory.HealthRequests);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        foreach (HttpResponseMessage response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public void Startup_DevelopmentSecretOnAPublicAddress_Fails()
    {
        using MeetyFactory factory = new();
        factory.Overrides["Meety:LiveKit:ApiSecret"] = Meety.Server.Hosting.LiveKitOptions.DevelopmentSecret;

        Exception error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("published development secret", Flatten(error), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ComponentIdentity_ReturnsProductAndVersionWithoutSecrets()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/system/component-identity", UriKind.Relative), Ct);
        string body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument json = JsonDocument.Parse(body);
        Assert.Equal("Meety", json.RootElement.GetProperty("product").GetString());
        Assert.False(string.IsNullOrEmpty(json.RootElement.GetProperty("version").GetString()));
        Assert.DoesNotContain("test-secret", body, StringComparison.Ordinal);
        Assert.DoesNotContain("test-key", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/api/does-not-exist")]
    [InlineData("/api")]
    [InlineData("/health/unknown")]
    [InlineData("/system/unknown")]
    public async Task UnknownServerPath_Returns404ProblemDetails_NotTheSpa(string path)
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        string body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain(MeetyFactory.SpaMarker, body, StringComparison.Ordinal);
        Assert.Contains("traceId", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/conference/AAAAAAAAAAAAAAAAAAAAAA")]
    public async Task ClientRoute_ServesSpaWithoutCaching(string path)
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        string body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(MeetyFactory.SpaMarker, body, StringComparison.Ordinal);
        Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task AnyResponse_CarriesSecurityHeaders()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/health/live", UriKind.Relative), Ct);

        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        string csp = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("wss://rtc.example.test", csp, StringComparison.Ordinal);
        Assert.Contains("camera=(self)", Assert.Single(response.Headers.GetValues("Permissions-Policy")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HttpsPublicOrigin_SendsHsts()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/health/live", UriKind.Relative), Ct);

        Assert.Equal("max-age=31536000", Assert.Single(response.Headers.GetValues("Strict-Transport-Security")));
    }

    [Fact]
    public async Task HttpPublicOrigin_SendsNoHsts()
    {
        using MeetyFactory factory = new();
        factory.Overrides["Meety:PublicBaseUrl"] = "http://127.0.0.1:8080";
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/health/live", UriKind.Relative), Ct);

        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
    }

    [Fact]
    public void Startup_MissingLiveKitSecret_FailsWithKeyName()
    {
        using MeetyFactory factory = new();
        factory.Overrides["Meety:LiveKit:ApiSecret"] = string.Empty;

        Exception error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("Meety:LiveKit:ApiSecret", Flatten(error), StringComparison.Ordinal);
    }

    private static string Flatten(Exception error)
    {
        List<string> messages = [];
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            messages.Add(current.Message);
        }

        return string.Join(" | ", messages);
    }
}
