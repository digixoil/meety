using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Meety.Server.Integrations;
using Meety.Server.Media;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.IntegrationTests;

/// <summary>Admissions to integration meetings: personal links and credentials with a connection
/// each, redemption by Meety's page (bound to the occurrence, expiring), the open meeting's common
/// link, full meetings, the per-participant limit, removal of one connection, and log safety.</summary>
public sealed class IntegrationAdmissionTests
{
    private const string ReturnOrigin = "https://app.example.test";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MeetyFactory Factory()
    {
        MeetyFactory factory = new();
        IntegrationApiTests.Enable(factory);
        factory.Overrides["Meety:Integrations:0:ReturnOrigins:0"] = ReturnOrigin;
        return factory;
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return body.RootElement.Clone();
    }

    private static async Task<JsonElement> CreateAsync(HttpClient client, object body)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(new Uri("/integration/v1/meetings", UriKind.Relative), body, Ct);
        Assert.True(response.IsSuccessStatusCode, $"create: {response.StatusCode}");
        return await BodyAsync(response);
    }

    private static Task<HttpResponseMessage> AdmitAsync(HttpClient client, string id, object body) =>
        client.PostAsJsonAsync(new Uri($"/integration/v1/meetings/{id}/admissions", UriKind.Relative), body, Ct);

    private static Task<HttpResponseMessage> RedeemAsync(HttpClient browser, string link) =>
        browser.PostAsJsonAsync(new Uri("/api/admissions/join", UriKind.Relative), new { admission = Fragment(link) }, Ct);

    private static string Fragment(string link) => new Uri(link).Fragment.TrimStart('#');

    private static string Room(MeetyFactory factory, string reference) =>
        factory.Services.GetRequiredService<MeetingNames>().For("app", reference);

    private static async Task<string> ProblemTypeAsync(HttpResponseMessage response) =>
        (await BodyAsync(response)).GetProperty("type").GetString()!;

    [Fact]
    public async Task PersonalLink_EntersAsItsConnection_WithTheAskedEntry_AndTheUsualGrants()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);
        await CreateAsync(client, new { reference = "call:1", access = "restricted" });

        using HttpResponseMessage admitted = await AdmitAsync(client, "call:1", new
        {
            participant = "caller",
            displayName = "Alice",
            camera = true,
            sound = false,
            joinDirectly = true,
            onLeave = "return",
            returnUrl = ReturnOrigin + "/calls/1",
        });
        Assert.Equal(HttpStatusCode.OK, admitted.StatusCode);
        JsonElement admission = await BodyAsync(admitted);
        string link = admission.GetProperty("link").GetString()!;
        Assert.StartsWith(MeetyFactory.PublicOrigin + "/join#", link, StringComparison.Ordinal);
        Assert.Equal(JsonValueKind.Null, admission.GetProperty("credentials").ValueKind);
        string identity = $"{admission.GetProperty("participant").GetString()}.{admission.GetProperty("connection").GetString()}";
        Assert.True(ConnectionIdentity.TryParse(identity, out _));

        // Nobody needs a name of their own: the admission names the person.
        using HttpClient browser = factory.CreateBrowserClient();
        using HttpResponseMessage joined = await RedeemAsync(browser, link);
        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
        JsonElement entry = await BodyAsync(joined);
        Assert.Equal(identity, entry.GetProperty("participantId").GetString());
        Assert.Equal("Alice", entry.GetProperty("displayName").GetString());
        Assert.Equal(MeetyFactory.LiveKitPublicUrl, entry.GetProperty("serverUrl").GetString());
        Assert.Equal((true, false, false, true, "return", ReturnOrigin + "/calls/1"), (
            entry.GetProperty("camera").GetBoolean(), entry.GetProperty("microphone").GetBoolean(), entry.GetProperty("sound").GetBoolean(),
            entry.GetProperty("joinDirectly").GetBoolean(), entry.GetProperty("onLeave").GetString(), entry.GetProperty("returnUrl").GetString()));

        using JsonDocument token = TestJwt.Payload(entry.GetProperty("accessToken").GetString()!);
        Assert.Equal(identity, token.RootElement.GetProperty("sub").GetString());
        Assert.Equal("Alice", token.RootElement.GetProperty("name").GetString());
        JsonElement video = token.RootElement.GetProperty("video");
        Assert.Equal(Room(factory, "call:1"), video.GetProperty("room").GetString());
        Assert.False(video.GetProperty("canPublishData").GetBoolean());
        Assert.Equal(LiveKitAccessTokens.PublishSources, video.GetProperty("canPublishSources").EnumerateArray().Select(source => source.GetString()));

        // The same link again (a reload) is the same connection; another admission is another one.
        Assert.Equal(identity, (await BodyAsync(await RedeemAsync(browser, link))).GetProperty("participantId").GetString());
        JsonElement second = await BodyAsync(await AdmitAsync(client, "call:1", new { participant = "caller", displayName = "Alice" }));
        Assert.Equal(admission.GetProperty("participant").GetString(), second.GetProperty("participant").GetString());
        Assert.NotEqual(admission.GetProperty("connection").GetString(), second.GetProperty("connection").GetString());
    }

    [Fact]
    public async Task Credentials_CarryTheAdmissionsIdentity()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);
        await CreateAsync(client, new { reference = "call:2", access = "restricted" });

        JsonElement admission = await BodyAsync(await AdmitAsync(client, "call:2", new { deliver = "both", participant = "recipient", displayName = "Bo" }));

        JsonElement credentials = admission.GetProperty("credentials");
        Assert.Equal(MeetyFactory.LiveKitPublicUrl, credentials.GetProperty("serverUrl").GetString());
        Assert.Equal(300, credentials.GetProperty("expiresInSeconds").GetInt32());
        using JsonDocument token = TestJwt.Payload(credentials.GetProperty("accessToken").GetString()!);
        Assert.Equal(
            $"{admission.GetProperty("participant").GetString()}.{admission.GetProperty("connection").GetString()}",
            token.RootElement.GetProperty("sub").GetString());
        Assert.NotEqual(JsonValueKind.Null, admission.GetProperty("link").ValueKind);

        JsonElement only = await BodyAsync(await AdmitAsync(client, "call:2", new { deliver = "credentials", displayName = "Bo" }));
        Assert.Equal(JsonValueKind.Null, only.GetProperty("link").ValueKind);
    }

    [Fact]
    public async Task Link_Expires_IsBoundToItsOccurrence_AndRefusesWhatMeetyDidNotSeal()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);
        using HttpClient browser = factory.CreateBrowserClient();
        await CreateAsync(client, new { reference = "call:3", access = "restricted" });
        string shortLived = (await BodyAsync(await AdmitAsync(client, "call:3", new { displayName = "Alice", expiresInSeconds = 60 }))).GetProperty("link").GetString()!;
        string ofThisOccurrence = (await BodyAsync(await AdmitAsync(client, "call:3", new { displayName = "Alice", expiresInSeconds = 900 }))).GetProperty("link").GetString()!;

        factory.Time.Advance(TimeSpan.FromSeconds(61));
        using HttpResponseMessage expired = await RedeemAsync(browser, shortLived);
        Assert.Equal(HttpStatusCode.Gone, expired.StatusCode);
        Assert.Equal("urn:meety:admission-expired", await ProblemTypeAsync(expired));

        // The same reference again after the end: a new occurrence, which the old link does not enter.
        (await client.DeleteAsync(new Uri("/integration/v1/meetings/call:3", UriKind.Relative), Ct)).Dispose();
        await CreateAsync(client, new { reference = "call:3", access = "restricted" });
        using HttpResponseMessage ended = await RedeemAsync(browser, ofThisOccurrence);
        Assert.Equal(HttpStatusCode.Gone, ended.StatusCode);
        Assert.Equal("urn:meety:meeting-ended", await ProblemTypeAsync(ended));

        string fragment = Fragment(ofThisOccurrence);
        foreach (string forged in (string[])[fragment[..^4] + "AAAA", "not-a-ticket", new string('A', 5000)])
        {
            using HttpResponseMessage refused = await RedeemAsync(browser, $"{MeetyFactory.PublicOrigin}/join#{forged}");
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Equal("urn:meety:admission-invalid", await ProblemTypeAsync(refused));
        }
    }

    [Fact]
    public async Task CommonLink_OfAnOpenMeeting_EntersUnderTheVisitorsName_AsAParticipantOfItsOwn()
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);
        JsonElement open = await CreateAsync(client, new { reference = "meeting:1" });
        JsonElement restricted = await CreateAsync(client, new { reference = "call:4", access = "restricted" });
        string link = open.GetProperty("link").GetString()!;
        Assert.Equal(JsonValueKind.Null, restricted.GetProperty("link").ValueKind);

        using HttpClient browser = factory.CreateBrowserClient();
        using HttpResponseMessage nameless = await RedeemAsync(browser, link);
        Assert.Equal("urn:meety:display-name-required", await ProblemTypeAsync(nameless));

        (await browser.PutAsJsonAsync(new Uri("/api/identity", UriKind.Relative), new { displayName = "Dana" }, Ct)).EnsureSuccessStatusCode();
        JsonElement first = await BodyAsync(await RedeemAsync(browser, link));
        JsonElement again = await BodyAsync(await RedeemAsync(browser, link));
        Assert.Equal("Dana", first.GetProperty("displayName").GetString());
        Assert.False(first.GetProperty("joinDirectly").GetBoolean());
        Assert.True(first.GetProperty("sound").GetBoolean());
        Assert.NotEqual(first.GetProperty("participantId").GetString(), again.GetProperty("participantId").GetString());
    }

    [Fact]
    public async Task FullMeeting_RefusesAdmissionsAndRedemption_ParticipantLimit_RefusesAFurtherConnection()
    {
        using MeetyFactory factory = Factory();
        factory.Overrides["Meety:Integration:MaxConnectionsPerParticipant"] = "2";
        using HttpClient client = IntegrationApiTests.Caller(factory);
        await CreateAsync(client, new { reference = "call:6", access = "restricted", maxConnections = 3 });
        string link = (await BodyAsync(await AdmitAsync(client, "call:6", new { displayName = "Late" }))).GetProperty("link").GetString()!;

        foreach (int _ in Enumerable.Range(0, 2))
        {
            JsonElement admission = await BodyAsync(await AdmitAsync(client, "call:6", new { participant = "caller", displayName = "Alice" }));
            factory.IntegrationRooms.Join(Room(factory, "call:6"), $"{admission.GetProperty("participant").GetString()}.{admission.GetProperty("connection").GetString()}");
        }

        using HttpResponseMessage limited = await AdmitAsync(client, "call:6", new { participant = "caller", displayName = "Alice" });
        Assert.Equal(HttpStatusCode.Conflict, limited.StatusCode);
        Assert.Equal("urn:meety:participant-limit", await ProblemTypeAsync(limited));

        factory.IntegrationRooms.Join(Room(factory, "call:6"), "p_AAAAAAAAAAAAAAAAAAAAAA.c_AAAAAAAAAAAAAAAA");
        using HttpResponseMessage full = await AdmitAsync(client, "call:6", new { displayName = "Bo" });
        using HttpResponseMessage redeemed = await RedeemAsync(factory.CreateBrowserClient(), link);
        Assert.Equal("urn:meety:conference-full", await ProblemTypeAsync(full));
        Assert.Equal(HttpStatusCode.Conflict, redeemed.StatusCode);
        Assert.Equal("urn:meety:conference-full", await ProblemTypeAsync(redeemed));
    }

    [Theory]
    [InlineData("deliver", """{"deliver":"sms","displayName":"A"}""")]
    [InlineData("displayName", """{}""")]
    [InlineData("participant", """{"displayName":"A","participant":""}""")]
    [InlineData("expiresInSeconds", """{"displayName":"A","expiresInSeconds":901}""")]
    [InlineData("onLeave", """{"displayName":"A","onLeave":"vanish"}""")]
    [InlineData("returnUrl", """{"displayName":"A","onLeave":"return"}""")]
    [InlineData("returnUrl", """{"displayName":"A","returnUrl":"https://app.example.test/x"}""")]
    [InlineData("returnUrl", """{"displayName":"A","onLeave":"return","returnUrl":"https://elsewhere.example/x"}""")]
    [InlineData("returnUrl", """{"displayName":"A","onLeave":"closeOrReturn","returnUrl":"javascript:alert(1)"}""")]
    public async Task InvalidAdmission_NamesTheField(string field, string json)
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);
        await CreateAsync(client, new { reference = "call:7" });

        using HttpResponseMessage response = await client.PostAsync(
            new Uri("/integration/v1/meetings/call:7/admissions", UriKind.Relative), new StringContent(json, System.Text.Encoding.UTF8, "application/json"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement problem = await BodyAsync(response);
        Assert.Equal("urn:meety:invalid-admission", problem.GetProperty("type").GetString());
        Assert.Equal(field, problem.GetProperty("field").GetString());
    }

    /// <summary>A link longer than Meety reads is never issued: 400 naming the field instead. JSON escapes
    /// non-ASCII characters, so a Unicode address reaches the limit well below its own length limit (an
    /// ASCII one of the longest allowed length still fits).</summary>
    [Theory]
    [InlineData("å", 600)]
    [InlineData("€", 600)]
    public async Task AdmissionLink_LongerThanMeetyReads_Is400NamingTheReturnAddress(string filler, int length)
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);
        await CreateAsync(client, new { reference = "call:long" });

        using HttpResponseMessage response = await AdmitAsync(client, "call:long", new
        {
            displayName = "Alice",
            onLeave = "return",
            returnUrl = ReturnOrigin + "/" + string.Concat(Enumerable.Repeat(filler, length)),
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement problem = await BodyAsync(response);
        Assert.Equal("urn:meety:invalid-admission", problem.GetProperty("type").GetString());
        Assert.Equal("returnUrl", problem.GetProperty("field").GetString());
    }

    /// <summary>Every link issued at the boundary can be redeemed, also with the longest name.</summary>
    [Theory]
    [InlineData("a", 2000)]
    [InlineData("å", 600)]
    public async Task AdmissionLink_JustBelowTheLimit_IsRedeemed(string filler, int start)
    {
        using MeetyFactory factory = Factory();
        using HttpClient client = IntegrationApiTests.Caller(factory);
        await CreateAsync(client, new { reference = "call:edge" });
        string name = string.Concat(Enumerable.Repeat("😀", 64));

        string? link = null;
        for (int length = start; length > 0 && link is null; length -= 10)
        {
            using HttpResponseMessage admitted = await AdmitAsync(client, "call:edge", new
            {
                displayName = name,
                onLeave = "return",
                returnUrl = ReturnOrigin + "/" + string.Concat(Enumerable.Repeat(filler, length)),
            });
            if (admitted.StatusCode == HttpStatusCode.OK)
            {
                link = (await BodyAsync(admitted)).GetProperty("link").GetString();
            }
        }

        Assert.NotNull(link);
        Assert.True(Fragment(link).Length <= AdmissionSeal.MaxLength);
        using HttpResponseMessage joined = await RedeemAsync(factory.CreateBrowserClient(), link);
        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
    }

    [Fact]
    public async Task Admission_ToNoMeeting_OrUnreadableOne_OrAnotherIntegrations_IsRefused()
    {
        using MeetyFactory factory = Factory();
        IntegrationApiTests.Enable(factory, "other", "Pq7wE2rT9yU4iO1pA6sD3fG8hJ5kL0zX", index: 1);
        using HttpClient client = IntegrationApiTests.Caller(factory);
        using HttpClient other = IntegrationApiTests.Caller(factory, "Pq7wE2rT9yU4iO1pA6sD3fG8hJ5kL0zX");
        factory.IntegrationRooms.Add(new LiveKitRoomSpec(Room(factory, "call:8"), "sealed-by-a-lost-key-ring", 0, 0, 0));
        await CreateAsync(client, new { reference = "call:9" });

        using HttpResponseMessage absent = await AdmitAsync(client, "call:none", new { displayName = "A" });
        using HttpResponseMessage unknown = await AdmitAsync(client, "call:8", new { displayName = "A" });
        using HttpResponseMessage foreign = await AdmitAsync(other, "call:9", new { displayName = "A" });

        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        Assert.Equal("urn:meety:conference-not-found", await ProblemTypeAsync(absent));
        Assert.Equal("urn:meety:policies-unknown", await ProblemTypeAsync(unknown));
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
    }

    [Fact]
    public async Task RemoveConnection_DisconnectsThatOneOnly_AndIsRepeatable()
    {
        using MeetyFactory factory = Factory();
        IntegrationApiTests.Enable(factory, "other", "Pq7wE2rT9yU4iO1pA6sD3fG8hJ5kL0zX", index: 1);
        using HttpClient client = IntegrationApiTests.Caller(factory);
        using HttpClient other = IntegrationApiTests.Caller(factory, "Pq7wE2rT9yU4iO1pA6sD3fG8hJ5kL0zX");
        await CreateAsync(client, new { reference = "call:10" });
        string room = Room(factory, "call:10");
        factory.IntegrationRooms.Join(room, "p_AAAAAAAAAAAAAAAAAAAAAA.c_AAAAAAAAAAAAAAAA");
        factory.IntegrationRooms.Join(room, "p_AAAAAAAAAAAAAAAAAAAAAA.c_BBBBBBBBBBBBBBBB");

        using HttpResponseMessage foreign = await other.DeleteAsync(new Uri("/integration/v1/meetings/call:10/connections/c_AAAAAAAAAAAAAAAA", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.NoContent, foreign.StatusCode);
        Assert.Empty(factory.IntegrationRooms.Removed);

        foreach (int _ in Enumerable.Range(0, 2))
        {
            using HttpResponseMessage removed = await client.DeleteAsync(new Uri("/integration/v1/meetings/call:10/connections/c_AAAAAAAAAAAAAAAA", UriKind.Relative), Ct);
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        }

        Assert.Equal([(room, "p_AAAAAAAAAAAAAAAAAAAAAA.c_AAAAAAAAAAAAAAAA")], factory.IntegrationRooms.Removed);
        JsonElement status = await BodyAsync(await client.GetAsync(new Uri("/integration/v1/meetings/call:10", UriKind.Relative), Ct));
        Assert.Equal("c_BBBBBBBBBBBBBBBB", Assert.Single(status.GetProperty("connections").EnumerateArray()).GetProperty("connection").GetString());
    }

    [Fact]
    public async Task Admissions_LogNoLinksNamesOrParticipantValues()
    {
        using MeetyFactory factory = Factory();
        factory.Overrides["Logging:LogLevel:Default"] = "Debug";
        using HttpClient client = IntegrationApiTests.Caller(factory);
        JsonElement open = await CreateAsync(client, new { reference = "call:secret-reference-11" });
        JsonElement admission = await BodyAsync(await AdmitAsync(client, "call:secret-reference-11", new { deliver = "both", participant = "secret-participant", displayName = "Secret Name" }));
        string link = admission.GetProperty("link").GetString()!;
        using HttpClient browser = factory.CreateBrowserClient();
        (await RedeemAsync(browser, link)).Dispose();
        (await RedeemAsync(browser, open.GetProperty("link").GetString()!)).Dispose();
        await factory.DisposeAsync();

        string token = admission.GetProperty("credentials").GetProperty("accessToken").GetString()!;
        string[] records = [.. factory.Logs.Records];
        Assert.NotEmpty(records);
        foreach (string secret in (string[])[Fragment(link)[..24], Fragment(open.GetProperty("link").GetString()!)[..24], "secret-participant", "Secret Name", "secret-reference", token.Split('.')[2]])
        {
            Assert.DoesNotContain(records, record => record.Contains(secret, StringComparison.Ordinal));
        }
    }
}
