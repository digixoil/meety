using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Meety.IntegrationTests;

public sealed class IdentityApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> PutNameAsync(HttpClient client, string? name) =>
        client.PutAsJsonAsync(new Uri("/api/identity", UriKind.Relative), new { displayName = name }, Ct);

    private static async Task<string?> GetNameAsync(HttpClient client)
    {
        using JsonDocument body = JsonDocument.Parse(await client.GetStringAsync(new Uri("/api/identity", UriKind.Relative), Ct));
        return body.RootElement.GetProperty("displayName").GetString();
    }

    [Fact]
    public async Task Get_FirstVisit_ReturnsNoName()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateBrowserClient();

        Assert.Null(await GetNameAsync(client));
    }

    [Fact]
    public async Task Put_ValidName_IsNormalizedAndRemembered()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateBrowserClient();

        using HttpResponseMessage response = await PutNameAsync(client, "  Alice  ");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Alice", await GetNameAsync(client));
    }

    [Fact]
    public async Task Put_Rename_ReplacesTheName()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateBrowserClient();

        (await PutNameAsync(client, "Alice")).Dispose();
        (await PutNameAsync(client, "Bob")).Dispose();

        Assert.Equal("Bob", await GetNameAsync(client));
    }

    [Fact]
    public async Task Put_SetsProtectedCookieWithSafeFlags()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateBrowserClient();

        using HttpResponseMessage response = await PutNameAsync(client, "Alice");

        string cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith("meety.identity=", cookie, StringComparison.Ordinal);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("max-age=31536000", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Alice", cookie, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("evil‮eman")]
    public async Task Put_InvalidName_Returns400AndKeepsPreviousName(string? name)
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateBrowserClient();
        (await PutNameAsync(client, "Alice")).Dispose();

        using HttpResponseMessage response = await PutNameAsync(client, name);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Alice", await GetNameAsync(client));
    }

    [Fact]
    public async Task Put_TooLongName_Returns400()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateBrowserClient();

        using HttpResponseMessage response = await PutNameAsync(client, new string('x', 65));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Delete_ForgetsTheName()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateBrowserClient();
        (await PutNameAsync(client, "Alice")).Dispose();

        using HttpResponseMessage response = await client.DeleteAsync(new Uri("/api/identity", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Null(await GetNameAsync(client));
    }

    [Fact]
    public async Task Get_TamperedCookie_IsTreatedAsNoName()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateBrowserClient();
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/identity");
        request.Headers.Add("Cookie", "meety.identity=CfDJ8tampered-value");

        using HttpResponseMessage response = await client.SendAsync(request, Ct);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("displayName").ValueKind);
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("http://meet.example.test")]       // scheme differs
    [InlineData("https://meet.example.test:8443")] // port differs
    [InlineData("null")]
    public async Task Put_ForeignOrigin_Returns403(string origin)
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateBrowserClient(origin);

        using HttpResponseMessage response = await PutNameAsync(client, "Mallory");
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("urn:meety:wrong-origin", problem.RootElement.GetProperty("type").GetString());
        string detail = problem.RootElement.GetProperty("detail").GetString()!;
        Assert.Contains(MeetyFactory.PublicOrigin, detail, StringComparison.Ordinal);
        Assert.DoesNotContain(origin, detail.Replace(MeetyFactory.PublicOrigin, string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Put_NoOriginAndNoFetchMetadata_Returns403()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateBrowserClient(origin: null);

        using HttpResponseMessage response = await PutNameAsync(client, "Alice");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Put_NoOriginButSameOriginFetchMetadata_Succeeds()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateBrowserClient(origin: null);
        client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");

        using HttpResponseMessage response = await PutNameAsync(client, "Alice");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Put_NonJsonBody_Returns415()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateBrowserClient();
        using StringContent form = new("displayName=Alice", Encoding.UTF8, "application/x-www-form-urlencoded");

        using HttpResponseMessage response = await client.PutAsync(new Uri("/api/identity", UriKind.Relative), form, Ct);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task ApiResponses_AreNeverCached()
    {
        using MeetyFactory factory = new();
        using HttpClient client = factory.CreateBrowserClient();

        using HttpResponseMessage get = await client.GetAsync(new Uri("/api/identity", UriKind.Relative), Ct);
        using HttpResponseMessage rejected = await factory.CreateBrowserClient("https://evil.example")
            .PutAsJsonAsync(new Uri("/api/identity", UriKind.Relative), new { displayName = "x" }, Ct);

        Assert.Equal("no-store", get.Headers.CacheControl?.ToString());
        Assert.Equal("no-store", rejected.Headers.CacheControl?.ToString());
    }
}
