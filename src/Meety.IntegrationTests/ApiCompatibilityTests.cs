using System.Text.Json.Nodes;

namespace Meety.IntegrationTests;

/// <summary>Within <c>/integration/v1</c>, a caller written for the last release keeps working, unless
/// a change is announced. From Meety 1.0.0 on nothing may be announced here any more.
/// <c>Released/integration-openapi-v1.json</c> is the description of that release; the release
/// steps in doc/development.md replace it. The other tests show that the comparison finds what the
/// guide forbids and accepts what it allows.</summary>
public sealed class ApiCompatibilityTests
{
    private const string Start = "/integration/v1/meetings";
    private const string Schedule = "/integration/v1/scheduled-meetings";

    private static JsonNode Released() => Read("src", "Meety.IntegrationTests", "Released", "integration-openapi-v1.json");

    private static JsonNode Read(params string[] path) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine([IntegrationReferenceTests.RepositoryRoot(), .. path])))!;

    /// <summary>Breaking changes since the last release that are wanted and at the top of the changelog,
    /// as the comparison words them. Empty again after each release.</summary>
    private static readonly string[] Announced =
    [
        "POST /integration/v1/scheduled-meetings 201.launch: removed",
        "POST /integration/v1/meetings: operationId changed (generated clients use it as a name)",
        "POST /integration/v1/meetings body.camera: removed",
        "POST /integration/v1/meetings body.microphone: removed",
        "POST /integration/v1/meetings body.joinDirectly: removed",
        "POST /integration/v1/meetings body.closeOnLeave: removed",
        "POST /integration/v1/meetings 201.key: removed",
        "POST /integration/v1/meetings 201.url: removed",
        "POST /integration/v1/meetings 201.testMeeting: removed",
        "POST /integration/v1/meetings 201.schedule: removed",
        "POST /integration/v1/meetings 201.launch: removed",
        "POST /integration/v1/meetings 503: urn:meety:capacity-reached is no longer named",
        "GET /integration/v1/meetings/{key}: removed",
        "POST /integration/v1/meetings/{key}/media-credentials: removed",
    ];

    /// <summary>The snapshot equals what the server serves (<see cref="IntegrationReferenceTests"/>).</summary>
    [Fact]
    public void CurrentDescription_BreaksOnlyWhatIsAnnounced() =>
        Assert.Equal(Announced, ApiCompatibility.BreakingChanges(Released(), Read("doc", "api", "integration-openapi-v1.json")));

    private static JsonObject Schemas(JsonNode document) => document["components"]!["schemas"]!.AsObject();

    private static JsonObject Fields(JsonNode document, string schema) => Schemas(document)[schema]!["properties"]!.AsObject();

    public static TheoryData<string, Action<JsonNode>> Breaking => new()
    {
        { $"POST {Start}: removed", document => document["paths"]!.AsObject().Remove(Start) },
        { "operationId changed", document => document["paths"]![Start]!["post"]!["operationId"] = "CreateMeeting" },
        { "security changed", document => document["paths"]![Start]!["post"]!["security"] = new JsonArray() },
        { $"POST {Start}: a body is now required", document => document["paths"]![Start]!["post"]!["requestBody"]!["required"] = true },
        { "new required parameter query region", document => document["paths"]![Start]!["post"]!["parameters"] = Parameter("region", required: true) },
        { "answer 201 removed", document => Responses(document, Start).Remove("201") },
        { "header Retry-After is no longer sent always", document => Responses(document, Start)["429"]!["headers"]!["Retry-After"]!["required"] = false },
        { "201.url: removed", document => Fields(document, "ConferenceResponse").Remove("url") },
        { "201.url: type string became null or string", document => Fields(document, "ConferenceResponse")["url"]!["type"] = new JsonArray("null", "string") },
        { "201.url: may now be missing", document => Schemas(document)["ConferenceResponse"]!["required"] = new JsonArray("key") },
        { "201.testMeeting: type boolean became string", document => Fields(document, "ConferenceResponse")["testMeeting"]!["type"] = "string" },
        { "201.schedule.state: list of values changed", document => Fields(document, "ScheduleInfo")["state"]!["enum"]!.AsArray().Add("paused") },
        { "201.schedule.startsAt: format or pattern changed", document => Fields(document, "ScheduleInfo")["startsAt"]!["format"] = "date" },
        { "body.opensAt: now required", document => Schemas(document)["IntegrationScheduleRequest"]!["required"]!.AsArray().Add("opensAt") },
        { "body.camera: removed", document => Fields(document, "IntegrationMeetingRequest").Remove("camera") },
        { "body.camera: type boolean or null became boolean", document => Fields(document, "IntegrationMeetingRequest")["camera"]!["type"] = "boolean" },
        { "503: urn:meety:capacity-reached is no longer named", document => Responses(document, Start)["503"]!["description"] = "Try again later." },
        { "'maxLength' is not supported by this check", document => Fields(document, "ConferenceResponse")["url"]!["maxLength"] = 10 },
    };

    [Theory]
    [MemberData(nameof(Breaking), DisableDiscoveryEnumeration = true)]
    public void BreakingChange_IsFound(string expected, Action<JsonNode> change)
    {
        JsonNode changed = Released();
        change(changed);

        Assert.Contains(ApiCompatibility.BreakingChanges(Released(), changed), found => found.Contains(expected, StringComparison.Ordinal));
    }

    public static TheoryData<string, Action<JsonNode>> Allowed => new()
    {
        { "new operation", document => document["paths"]!["/integration/v1/other"] = document["paths"]![Start]!.DeepClone() },
        { "new optional parameter", document => document["paths"]![Start]!["post"]!["parameters"] = Parameter("region", required: false) },
        { "new error status", document => Responses(document, Start)["409"] = Responses(document, Start)["400"]!.DeepClone() },
        { "new answer field", document => Fields(document, "ConferenceResponse")["title"] = new JsonObject { ["type"] = "string" } },
        { "new optional request field", document => Fields(document, "IntegrationMeetingRequest")["title"] = new JsonObject { ["type"] = "string" } },
        { "request field that may now be left out", document => Schemas(document)["IntegrationScheduleRequest"]!["required"] = new JsonArray("startsAt") },
        { "request field that may now be null", document => Fields(document, "IntegrationScheduleRequest")["endsAt"]!["type"] = new JsonArray("null", "string") },
        { "other words", document => document["paths"]![Schedule]!["post"]!["description"] = "Plans a meeting." },
        { "new problem type", document => Responses(document, Start)["503"]!["description"] += " urn:meety:paused: the server is being updated." },
    };

    [Theory]
    [MemberData(nameof(Allowed), DisableDiscoveryEnumeration = true)]
    public void AllowedChange_Passes(string what, Action<JsonNode> change)
    {
        JsonNode changed = Released();
        change(changed);

        Assert.False(JsonNode.DeepEquals(Released(), changed), what);
        Assert.Empty(ApiCompatibility.BreakingChanges(Released(), changed));
    }

    private static JsonObject Responses(JsonNode document, string path) => document["paths"]![path]!["post"]!["responses"]!.AsObject();

    private static JsonArray Parameter(string name, bool required) =>
        [new JsonObject { ["name"] = name, ["in"] = "query", ["required"] = required, ["schema"] = new JsonObject { ["type"] = "string" } }];
}
