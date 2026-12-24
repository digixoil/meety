using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Meety.Server.Conferences;
using Meety.Server.Diagnostics;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Meety.IntegrationTests;

/// <summary>The integration API's OpenAPI document and its reference page: when they are served,
/// what the document says, and the page's script policy and privacy settings.</summary>
public sealed partial class IntegrationReferenceTests
{
    private const string DocumentPath = "/integration/openapi/v1.json";
    private const string PagePath = "/integration/reference/";
    private const string IdentityPlaceholder = "<build identity>";
    private const string VersionPlaceholder = "<build version>";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MeetyFactory Factory(bool keys = true, bool? page = null)
    {
        MeetyFactory factory = ScheduledMeetingTests.Factory();
        if (keys)
        {
            IntegrationApiTests.Enable(factory);
        }

        if (page is { } on)
        {
            factory.Overrides["Meety:Integration:ReferencePage"] = on ? "true" : "false";
        }

        return factory;
    }

    private static HttpClient Reader(MeetyFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

    private static Task<HttpResponseMessage> GetAsync(HttpClient client, string path) =>
        client.GetAsync(new Uri(path, UriKind.Relative), Ct);

    private static async Task<JsonNode> DocumentAsync(MeetyFactory factory)
    {
        using HttpClient client = Reader(factory);
        using HttpResponseMessage response = await GetAsync(client, DocumentPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
    }

    [Fact]
    public async Task NoKeys_NeitherDocumentNorPage()
    {
        using MeetyFactory factory = Factory(keys: false, page: true);
        using HttpClient client = Reader(factory);

        using HttpResponseMessage document = await GetAsync(client, DocumentPath);
        using HttpResponseMessage page = await GetAsync(client, PagePath);

        Assert.Equal(HttpStatusCode.NotFound, document.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task PageOff_DocumentOnly(bool? page)
    {
        using MeetyFactory factory = Factory(page: page);
        using HttpClient client = Reader(factory);

        using HttpResponseMessage document = await GetAsync(client, DocumentPath);
        using HttpResponseMessage reference = await GetAsync(client, PagePath);
        using HttpResponseMessage script = await GetAsync(client, PagePath + "scalar.js");

        Assert.Equal(HttpStatusCode.OK, document.StatusCode);
        Assert.Equal("application/json", document.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, reference.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, script.StatusCode);
    }

    [Fact]
    public async Task PageOn_ServedWithItsScriptHashOnlyAndPrivacySettings()
    {
        using MeetyFactory factory = Factory(page: true);
        using HttpClient client = Reader(factory);

        using HttpResponseMessage redirect = await GetAsync(client, IntegrationApiReference.ReferencePath);
        using HttpResponseMessage page = await GetAsync(client, PagePath);
        using HttpResponseMessage script = await GetAsync(client, PagePath + "scalar.js");
        using HttpResponseMessage document = await GetAsync(client, DocumentPath);

        Assert.Equal(HttpStatusCode.Found, redirect.StatusCode);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal(HttpStatusCode.OK, script.StatusCode);
        string html = await page.Content.ReadAsStringAsync(Ct);

        // Every inline script is allowed by its own hash; scripts stay closed to everything else.
        string policy = page.Headers.GetValues("Content-Security-Policy").Single();
        string scriptSources = policy.Split(';').Select(part => part.Trim()).Single(part => part.StartsWith("script-src ", StringComparison.Ordinal));
        string[] inline = [.. InlineScript().Matches(html).Select(match => match.Groups["body"].Value)];
        Assert.NotEmpty(inline);
        string expected = "script-src 'self' " + string.Join(' ', inline.Select(body => $"'sha256-{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(body)))}'"));
        Assert.Equal(expected, scriptSources);
        Assert.DoesNotContain("unsafe", scriptSources, StringComparison.Ordinal);
        Assert.Contains("script-src 'self';", document.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);

        // No telemetry, no AI chat, no MCP, no developer tools; the document comes from this server.
        Assert.Contains("\"telemetry\":false", html, StringComparison.Ordinal);
        Assert.Contains("\"agent\":{\"disabled\":true}", html, StringComparison.Ordinal);
        Assert.Contains("\"mcp\":{\"disabled\":true}", html, StringComparison.Ordinal);
        Assert.Contains("\"showDeveloperTools\":\"never\"", html, StringComparison.Ordinal);
        Assert.Contains("\"url\":\"integration/openapi/v1.json\"", html, StringComparison.Ordinal);
        Assert.DoesNotMatch("(src|href)=\"https?://", html);
    }

    [Fact]
    public async Task Document_DescribesOnlyTheIntegrationApi_WithIdentityAndPublicServer()
    {
        using MeetyFactory factory = Factory();
        JsonNode document = await DocumentAsync(factory);

        Assert.Equal("3.1.1", document["openapi"]!.GetValue<string>());
        Assert.Equal(MeetyFactory.PublicOrigin, document["servers"]![0]!["url"]!.GetValue<string>());
        Assert.Equal(ComponentIdentity.Current.Version, document["info"]!["version"]!.GetValue<string>());
        Assert.StartsWith($"Served by **{ComponentIdentity.Current}**.", document["info"]!["description"]!.GetValue<string>(), StringComparison.Ordinal);

        string[] paths = [.. document["paths"]!.AsObject().Select(path => path.Key)];
        Assert.Equal(
            ["/integration/v1/scheduled-meetings", "/integration/v1/meetings", "/integration/v1/meetings/{id}", "/integration/v1/meetings/{id}/admissions",
                "/integration/v1/meetings/{id}/connections/{connection}"],
            paths);
        foreach ((string path, string method) in (ReadOnlySpan<(string, string)>)[("/integration/v1/scheduled-meetings", "post"), ("/integration/v1/meetings", "post")])
        {
            JsonNode operation = document["paths"]![path]![method]!;
            Assert.Equal("ApiKey", operation["security"]![0]!.AsObject().Single().Key);

            // What the middleware and filters answer, with Retry-After where the server sends it.
            JsonNode responses = operation["responses"]!;
            foreach (string status in (string[])["201", "400", "401", "413", "415", "429"])
            {
                Assert.NotNull(responses[status]);
            }

            Assert.True(responses["429"]!["headers"]!["Retry-After"]!["required"]!.GetValue<bool>());
        }

        JsonNode create = document["paths"]!["/integration/v1/meetings"]!["post"]!;
        Assert.False(create["responses"]!["503"]!["headers"]!["Retry-After"]!["required"]?.GetValue<bool>() ?? false);
        Assert.False(create["requestBody"]!["required"]?.GetValue<bool>() ?? false);
        Assert.Equal(["200", "201", "400", "401", "409", "410", "413", "415", "429", "503"], create["responses"]!.AsObject().Select(response => response.Key).Order(StringComparer.Ordinal));
        Assert.NotNull(document["paths"]!["/integration/v1/scheduled-meetings"]!["post"]!["requestBody"]);

        JsonNode list = document["paths"]!["/integration/v1/meetings"]!["get"]!;
        Assert.Equal(["200", "401", "429", "503"], list["responses"]!.AsObject().Select(response => response.Key).Order(StringComparer.Ordinal));
        JsonNode state = document["paths"]!["/integration/v1/meetings/{id}"]!["get"]!;
        Assert.Equal("ApiKey", state["security"]![0]!.AsObject().Single().Key);
        Assert.Equal(["200", "401", "429", "503"], state["responses"]!.AsObject().Select(response => response.Key).Order(StringComparer.Ordinal));
        JsonNode end = document["paths"]!["/integration/v1/meetings/{id}"]!["delete"]!;
        Assert.Equal(["204", "401", "429", "503"], end["responses"]!.AsObject().Select(response => response.Key).Order(StringComparer.Ordinal));

        JsonNode schemas = document["components"]!["schemas"]!;
        Assert.Equal(["id", "occurrence", "access", "createdAt", "endsBy", "link"], schemas["MeetingAnswer"]!["required"]!.AsArray().Select(node => node!.GetValue<string>()));
        Assert.Equal(["running", "absent"], schemas["MeetingStatusAnswer"]!["properties"]!["state"]!["enum"]!.AsArray().Select(node => node!.GetValue<string>()));
        Assert.Equal(["startsAt", "endsAt"], schemas["IntegrationScheduleRequest"]!["required"]!.AsArray().Select(node => node!.GetValue<string>()));
        Assert.Equal(
            ["reference", "access", "createBefore", "startTimeoutSeconds", "departureTimeoutSeconds", "maxConnections", "maxDurationMinutes"],
            schemas["CreateMeetingRequest"]!["properties"]!.AsObject().Select(property => property.Key));
        Assert.Equal(
            [ScheduleStates.NotYetOpen, ScheduleStates.Early, ScheduleStates.Open, ScheduleStates.Overtime, ScheduleStates.Ended],
            schemas["ScheduleInfo"]!["properties"]!["state"]!["enum"]!.AsArray().Select(node => node!.GetValue<string>()));
    }

    /// <summary>A caller decides by status and problem type, so the description and the guide name the same
    /// ones. That the server sends them is tested with each operation.</summary>
    [Fact]
    public void GuideAndDescription_NameTheSameProblemTypes()
    {
        JsonNode document = JsonNode.Parse(File.ReadAllText(SnapshotPath()))!;
        IEnumerable<string> described = document["paths"]!.AsObject()
            .SelectMany(path => path.Value!.AsObject())
            .SelectMany(operation => operation.Value!["responses"]!.AsObject())
            .SelectMany(answer => ApiCompatibility.ProblemTypes(answer.Value!).Select(type => $"{answer.Key} {type}"));

        // Rows such as "| 503 | `urn:meety:a`, `urn:meety:b` | What to do |".
        IEnumerable<string> explained = File.ReadLines(Path.Combine(RepositoryRoot(), "doc", "integration-api.md"))
            .Select(line => line.Split('|', StringSplitOptions.TrimEntries))
            .Where(cells => cells.Length > 3 && int.TryParse(cells[1].Split(',')[0], out _))
            .SelectMany(cells => GuideProblemType().Matches(cells[2]).Select(type => $"{cells[1]} {type.Value}"));

        Assert.Equal(described.Distinct().Order(StringComparer.Ordinal), explained.Distinct().Order(StringComparer.Ordinal));
    }

    [GeneratedRegex("urn:meety:[a-z-]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex GuideProblemType();

    /// <summary>The published contract changes only on purpose. The snapshot is also the copy
    /// published with the documentation (doc/api). After an intended change, run the tests once
    /// with MEETY_UPDATE_SNAPSHOTS=1 and review the snapshot's diff.</summary>
    [Fact]
    public async Task Document_MatchesSnapshot()
    {
        using MeetyFactory factory = Factory();
        JsonNode document = await DocumentAsync(factory);
        JsonNode info = document["info"]!;
        info["version"] = VersionPlaceholder;
        info["description"] = info["description"]!.GetValue<string>().Replace(ComponentIdentity.Current.ToString(), IdentityPlaceholder, StringComparison.Ordinal);
        string actual = document.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, NewLine = "\n" }) + "\n";

        string file = SnapshotPath();
        if (Environment.GetEnvironmentVariable("MEETY_UPDATE_SNAPSHOTS") == "1")
        {
            await File.WriteAllTextAsync(file, actual, Ct);
        }

        Assert.True(File.Exists(file), $"No snapshot at {file}: run the tests with MEETY_UPDATE_SNAPSHOTS=1.");
        Assert.Equal((await File.ReadAllTextAsync(file, Ct)).ReplaceLineEndings("\n"), actual);
    }

    private static string SnapshotPath() => Path.Combine(RepositoryRoot(), "doc", "api", "integration-openapi-v1.json");

    /// <summary>Found from the test binary through the test project's source folder (build paths are
    /// deterministic, so the compiler's source paths are not real).</summary>
    internal static string RepositoryRoot()
    {
        for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "Meety.IntegrationTests.csproj")))
            {
                return Path.GetFullPath(Path.Combine(folder.FullName, "..", ".."));
            }
        }

        throw new InvalidOperationException("Meety.IntegrationTests.csproj not found above " + AppContext.BaseDirectory);
    }

    [GeneratedRegex(@"<script(?![^>]*\bsrc\s*=)[^>]*>(?<body>.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex InlineScript();
}
