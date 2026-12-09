using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Meety.Server.Media;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Meety.UnitTests;

/// <summary>The fixed vocabularies and checks behind the server's diagnostics: request outcomes,
/// browser reports, LiveKit webhook signatures and events, and the join-trace memory.</summary>
public sealed class DiagnosticsTests
{
    private const string Secret = "unit-secret-0123456789-0123456789-0123";
    private static readonly LiveKitOptions LiveKit = new() { ApiKey = "unit-key", ApiSecret = Secret };

    [Theory]
    [InlineData("urn:meety:conference-full", 409, "conference_full")]
    [InlineData("urn:meety:server-busy", 503, "server_busy")]
    [InlineData("urn:meety:Not Bounded <x>", 400, "other")]
    [InlineData("urn:other:conference-full", 404, "not_found")]
    [InlineData(null, 400, "invalid_request")]
    [InlineData(null, 500, "error")]
    public void ProblemTypes_BecomeBoundedOutcomes(string? type, int status, string expected) =>
        Assert.Equal(expected, RequestOutcome.FromProblem(type, status));

    [Fact]
    public void Results_NamedByTheirProblem_EvenWhenNested()
    {
        Results<Ok<int>, ProblemHttpResult> full = TypedResults.Problem(statusCode: 409, type: "urn:meety:conference-full");
        Results<Ok<int>, ProblemHttpResult> fine = TypedResults.Ok(1);

        Assert.Equal("conference_full", RequestOutcome.FromResult(full));
        Assert.Equal("ok", RequestOutcome.FromResult(fine));
        Assert.Equal("not_found", RequestOutcome.FromResult(TypedResults.NotFound()));
        Assert.Null(RequestOutcome.FromResult("not a result"));
    }

    [Fact]
    public void Outcome_FirstDecisionWins()
    {
        DefaultHttpContext context = new();

        RequestOutcome.Set(context, "server_busy");
        RequestOutcome.Set(context, "media_unavailable");

        Assert.Equal("server_busy", RequestOutcome.Read(context, 503).Outcome);
        Assert.Equal("rate_limited", RequestOutcome.Read(new DefaultHttpContext(), 429).Outcome);
    }

    [Fact]
    public void BrowserEvent_UnknownName_IsDropped() =>
        Assert.Null(BrowserDiagnostics.Accept(new BrowserEvent("visitor.name", 0, 0, null, null)));

    [Fact]
    public void BrowserEvent_KeepsOnlyCatalogValues()
    {
        BrowserDiagnostics.AcceptedEvent accepted = BrowserDiagnostics.Accept(new BrowserEvent(
            "media.stats",
            AgeMs: 3_600_000,
            DurationMs: null,
            Outcome: "anything",
            Attributes: Json("""{"rttMs": 87.26, "jitterMs": -1, "candidate": "relay", "transport": "Alice", "label": "Front camera", "sendLossPercent": "5"}""")))!;

        Assert.Equal("observed", accepted.Outcome);
        Assert.Equal(["candidate", "rttMs"], accepted.Attributes.Keys);
        Assert.Equal(87.3, accepted.Number("rttMs"));
        Assert.Equal(TimeSpan.FromMinutes(10), accepted.Age);
        Assert.Equal(TimeSpan.FromMilliseconds(1), accepted.Duration);
    }

    [Fact]
    public void BrowserEvent_UnknownOutcome_IsOther() =>
        Assert.Equal("other", BrowserDiagnostics.Accept(new BrowserEvent("device.start", 0, 120, "Alice's camera", null))!.Outcome);

    [Fact]
    public void Webhook_SignedByLiveKit_IsAccepted()
    {
        byte[] body = """{"event":"room_started"}"""u8.ToArray();

        Assert.Null(LiveKitWebhook.Verify(Sign(body), body, LiveKit, DateTimeOffset.UtcNow));
        Assert.Null(LiveKitWebhook.Verify("Bearer " + Sign(body), body, LiveKit, DateTimeOffset.UtcNow));
    }

    [Theory]
    [InlineData("tampered", "body does not match")]
    [InlineData("secret", "wrong signature")]
    [InlineData("issuer", "another API key")]
    [InlineData("expired", "expired")]
    [InlineData("unexpiring", "no expiry")]
    [InlineData("early", "not yet valid")]
    [InlineData("algorithm", "wrong algorithm")]
    [InlineData("malformed", "unreadable token")]
    [InlineData("missing", "no token")]
    [InlineData("garbage", "wrong signature")]
    public void Webhook_NotFromThisLiveKit_IsRefused(string change, string reason)
    {
        byte[] body = """{"event":"room_started"}"""u8.ToArray();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string? token = change switch
        {
            "tampered" => Sign("""{"event":"room_finished"}"""u8.ToArray()),
            "secret" => Sign(body, secret: "other-secret-0123456789-0123456789-01"),
            "issuer" => Sign(body, issuer: "other-key"),
            "expired" => Sign(body, expires: now.AddMinutes(-5)),
            "unexpiring" => Sign(body, withExpiry: false),
            "early" => Sign(body, claims: new() { ["nbf"] = now.AddMinutes(5).ToUnixTimeSeconds() }),
            "algorithm" => Sign(body, algorithm: "HS512"),
            "malformed" => Sign(body, claims: new() { ["exp"] = "tomorrow" }),
            "missing" => null,
            _ => "a.b.c",
        };

        Assert.Equal(reason, LiveKitWebhook.Verify(token, body, LiveKit, now));
    }

    [Fact]
    public void WebhookEvent_ReadsProtobufJson()
    {
        LiveKitEvent parsed = LiveKitEvent.Parse("""
            {"event":"participant_left","id":"EV_1","createdAt":"1700000090",
             "room":{"sid":"RM_1","name":"r_abc","numParticipants":2,"creationTime":"1700000000","turnPassword":"x"},
             "participant":{"identity":"p-1","joinedAtMs":"1700000030500","disconnectReason":"CLIENT_INITIATED"},
             "track":{"source":"SCREEN_SHARE"}}
            """u8.ToArray())!;

        Assert.Equal(("participant_left", "r_abc"), (parsed.Name, parsed.RoomName));
        Assert.Equal(1_700_000_000_000, parsed.RoomCreatedMs);
        Assert.Equal(1_700_000_030_500, parsed.JoinedMs);
        Assert.Equal(1_700_000_090_000, parsed.CreatedMs);
        Assert.Equal("EV_1", parsed.Id);
        Assert.Equal(("CLIENT_INITIATED", "SCREEN_SHARE"), (parsed.DisconnectReason, parsed.TrackSource));
        Assert.Null(LiveKitEvent.Parse("""{"room":{}}"""u8.ToArray()));
        Assert.Null(LiveKitEvent.Parse("not json"u8.ToArray()));
    }

    [Fact]
    public void Correlation_OnlyInTheDiagnosticProfile_AndOnlyRecordedTraces()
    {
        ManualTime time = new();
        using Activity recorded = Recorded();
        SessionCorrelation standard = Correlation(ObservabilityOptions.Standard, time);
        SessionCorrelation diagnostic = Correlation(ObservabilityOptions.Diagnostic, time);
        using Activity unrecorded = new("unrecorded");
        unrecorded.Start();
        unrecorded.ActivityTraceFlags = ActivityTraceFlags.None;

        standard.RememberParticipant("p", recorded);
        diagnostic.RememberParticipant("p", recorded);
        diagnostic.RememberParticipant("q", unrecorded);

        Assert.Null(standard.Participant("p"));
        Assert.Equal(recorded.Context, diagnostic.Participant("p"));
        Assert.Null(diagnostic.Participant("q"));
        time.Advance(SessionCorrelation.Lifetime);
        Assert.Null(diagnostic.Participant("p"));
    }

    [Fact]
    public void Correlation_StaysBounded()
    {
        ManualTime time = new();
        SessionCorrelation correlation = Correlation(ObservabilityOptions.Diagnostic, time);
        using Activity recorded = Recorded();

        for (int i = 0; i < SessionCorrelation.Capacity * 2; i++)
        {
            time.Advance(TimeSpan.FromMilliseconds(1));
            correlation.RememberRoom($"room-{i}", recorded);
        }

        Assert.Null(correlation.Room("room-0"));
        Assert.NotNull(correlation.Room($"room-{(SessionCorrelation.Capacity * 2) - 1}"));
    }

    [Fact]
    public async Task Correlation_CapacityHolds_UnderConcurrentJoins()
    {
        SessionCorrelation correlation = Correlation(ObservabilityOptions.Diagnostic, TimeProvider.System);
        using Activity recorded = Recorded();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            for (int i = 0; i < SessionCorrelation.Capacity; i++)
            {
                correlation.RememberParticipant($"p-{worker}-{i}", recorded);
                correlation.RememberRoom($"r-{worker}-{i}", recorded);
            }
        })));

        Assert.InRange(correlation.Counts.Participants, 1, SessionCorrelation.Capacity);
        Assert.InRange(correlation.Counts.Rooms, 1, SessionCorrelation.Capacity);
    }

    [Fact]
    public void Capability_NamesTheParticipant_UntilItExpires()
    {
        ManualTime time = new();
        BrowserReportCapability capabilities = new(new EphemeralDataProtectionProvider(), time);
        // Long enough that the random capability text cannot contain it by chance ("p-1" did, in CI).
        const string Participant = "participant-identity-7f3c9a1e5b";
        string issued = capabilities.Issue(Participant);

        Assert.Equal(Participant, capabilities.ParticipantOf(issued));
        Assert.DoesNotContain(Participant, issued, StringComparison.Ordinal);
        time.Advance(BrowserReportCapability.Lifetime);
        Assert.Null(capabilities.ParticipantOf(issued));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("p-1")]
    [InlineData("not-base64!*")]
    [InlineData("CfDJ8AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void Capability_NotIssuedHere_NamesNoOne(string? capability)
    {
        BrowserReportCapability capabilities = new(new EphemeralDataProtectionProvider(), TimeProvider.System);

        Assert.Null(capabilities.ParticipantOf(capability));
        Assert.Null(capabilities.ParticipantOf(new string('A', 2048)));
        // Another server's keys (another deployment, or keys replaced): refused, not an error.
        string foreign = new BrowserReportCapability(new EphemeralDataProtectionProvider(), TimeProvider.System).Issue("p-1");
        Assert.Null(capabilities.ParticipantOf(foreign));
        string issued = capabilities.Issue("p-1");
        Assert.Null(capabilities.ParticipantOf(issued[..^2] + (issued[^2] == 'A' ? "BB" : "AA")));
    }

    [Fact]
    public void WebhookIds_RetryIsDropped_WithinTheWindow()
    {
        ManualTime time = new();
        LiveKitEvents.RecentIds seen = new(time);

        Assert.True(seen.FirstTime("EV_1"));
        Assert.False(seen.FirstTime("EV_1"));
        Assert.True(seen.FirstTime("EV_2"));
        Assert.True(seen.FirstTime(null));
        Assert.True(seen.FirstTime(null));
        time.Advance(LiveKitEvents.RecentIds.Window);
        Assert.True(seen.FirstTime("EV_1"));
    }

    [Fact]
    public void WebhookIds_StayBounded()
    {
        ManualTime time = new();
        LiveKitEvents.RecentIds seen = new(time);

        for (int i = 0; i < LiveKitEvents.RecentIds.Capacity * 2; i++)
        {
            time.Advance(TimeSpan.FromMilliseconds(1));
            Assert.True(seen.FirstTime($"EV_{i}"));
        }

        Assert.False(seen.FirstTime($"EV_{(LiveKitEvents.RecentIds.Capacity * 2) - 1}"));
        Assert.True(seen.FirstTime("EV_0"));
    }

    private static SessionCorrelation Correlation(string profile, TimeProvider time) =>
        new(Options.Create(new MeetyOptions { Observability = new ObservabilityOptions { Profile = profile } }), time);

    private static Activity Recorded()
    {
        Activity activity = new("recorded");
        activity.ActivityTraceFlags = ActivityTraceFlags.Recorded;
        activity.SetIdFormat(ActivityIdFormat.W3C);
        activity.Start();
        activity.ActivityTraceFlags = ActivityTraceFlags.Recorded;
        return activity;
    }

    private static Dictionary<string, JsonElement> Json(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    private static string Sign(byte[] body, string secret = Secret, string issuer = "unit-key", DateTimeOffset? expires = null, bool withExpiry = true,
        string algorithm = "HS256", Dictionary<string, object>? claims = null)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string header = Base64Url(Encoding.UTF8.GetBytes($$"""{"alg":"{{algorithm}}","typ":"JWT"}"""));
        Dictionary<string, object> payloadClaims = new()
        {
            ["iss"] = issuer,
            ["nbf"] = now.ToUnixTimeSeconds(),
            ["sha256"] = Convert.ToBase64String(SHA256.HashData(body)),
        };
        if (withExpiry)
        {
            payloadClaims["exp"] = (expires ?? now.AddMinutes(5)).ToUnixTimeSeconds();
        }

        foreach ((string name, object value) in claims ?? [])
        {
            payloadClaims[name] = value;
        }

        string payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(payloadClaims));
        string signature = Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.ASCII.GetBytes($"{header}.{payload}")));
        return $"{header}.{payload}.{signature}";
    }

    private static string Base64Url(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
