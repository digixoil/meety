using System.Net.Http.Json;
using System.Text.Json;
using Meety.Server.Integrations;
using Meety.Server.Media;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.IntegrationTests;

/// <summary>The published table of what each request answers in each state of a meeting
/// (doc/api/meeting-states.json) is what the server does: every row is driven against it.</summary>
public sealed class MeetingStatesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonElement Table()
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(IntegrationReferenceTests.RepositoryRoot(), "doc", "api", "meeting-states.json")));
        return document.RootElement.Clone();
    }

    private static string? Text(JsonElement row, string name) =>
        row.GetProperty(name).ValueKind == JsonValueKind.Null ? null : row.GetProperty(name).GetString();

    [Fact]
    public void Table_NamesEveryStateWithEveryRequest_ExceptConflictsOfAbsentMeetings()
    {
        JsonElement table = Table();
        string[] requests = [.. table.GetProperty("requests").EnumerateArray().Select(request => request.GetProperty("request").GetString()!)];
        string[] expected = [.. table.GetProperty("states").EnumerateArray()
            .SelectMany(state => requests
                .Where(request => !(Text(state, "state") == "absent" && request == "createOther"))
                .Select(request => $"{Text(state, "state")}/{Text(state, "policies")}/{request}"))];
        string[] listed = [.. table.GetProperty("answers").EnumerateArray()
            .Select(row => $"{Text(row, "state")}/{Text(row, "policies")}/{Text(row, "request")}")];

        Assert.Equal(expected, listed);
    }

    [Fact]
    public async Task EveryAnswer_IsTheServers()
    {
        using MeetyFactory factory = new();
        IntegrationApiTests.Enable(factory);
        using HttpClient client = IntegrationApiTests.Caller(factory);
        MeetingNames names = factory.Services.GetRequiredService<MeetingNames>();

        int index = 0;
        foreach (JsonElement row in Table().GetProperty("answers").EnumerateArray())
        {
            string reference = $"states:{index++}";
            string path = $"/integration/v1/meetings/{reference}";
            string state = Text(row, "state")!;
            if (Text(row, "policies") == "known")
            {
                using HttpResponseMessage created = await client.PostAsJsonAsync(new Uri("/integration/v1/meetings", UriKind.Relative), new { reference }, Ct);
                created.EnsureSuccessStatusCode();
            }
            else if (Text(row, "policies") == "unknown")
            {
                factory.IntegrationRooms.Add(new LiveKitRoomSpec(names.For("app", reference), "sealed-by-a-lost-key-ring", 0, 0, 0));
            }

            using HttpResponseMessage answer = Text(row, "request") switch
            {
                "create" => await client.PostAsJsonAsync(new Uri("/integration/v1/meetings", UriKind.Relative), new { reference }, Ct),
                "createOther" => await client.PostAsJsonAsync(new Uri("/integration/v1/meetings", UriKind.Relative), new { reference, access = "restricted" }, Ct),
                "status" => await client.GetAsync(new Uri(path, UriKind.Relative), Ct),
                "admit" => await client.PostAsJsonAsync(new Uri($"{path}/admissions", UriKind.Relative), new { displayName = "Alice" }, Ct),
                "removeConnection" => await client.DeleteAsync(new Uri($"{path}/connections/c_AAAAAAAAAAAAAAAA", UriKind.Relative), Ct),
                "end" => await client.DeleteAsync(new Uri(path, UriKind.Relative), Ct),
                var other => throw new InvalidOperationException($"No request {other} in this test."),
            };
            string body = await answer.Content.ReadAsStringAsync(Ct);
            string where = $"{state}/{Text(row, "policies")}/{Text(row, "request")}";

            Assert.True(row.GetProperty("status").GetInt32() == (int)answer.StatusCode, $"{where}: {(int)answer.StatusCode} {body}");
            string? type = body.Length > 0 && answer.Content.Headers.ContentType?.MediaType == "application/problem+json"
                ? JsonDocument.Parse(body).RootElement.GetProperty("type").GetString()
                : null;
            Assert.True(Text(row, "type") == type, $"{where}: type {type}");
            if (Text(row, "request") == "status")
            {
                Assert.Equal(state, JsonDocument.Parse(body).RootElement.GetProperty("state").GetString());
            }

            using HttpResponseMessage after = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
            using JsonDocument then = JsonDocument.Parse(await after.Content.ReadAsStringAsync(Ct));
            Assert.True(Text(row, "then") == then.RootElement.GetProperty("state").GetString(), $"{where}: then");
        }
    }
}
