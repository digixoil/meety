using Meety.Server.Hosting;
using Microsoft.Extensions.Options;

namespace Meety.UnitTests;

public sealed class MeetyOptionsValidatorTests
{
    private static MeetyOptions Valid()
    {
        MeetyOptions options = new()
        {
            PublicBaseUrl = "https://meet.example.com",
            LiveKit = new LiveKitOptions
            {
                PublicUrl = "wss://rtc.example.com",
                ApiUrl = "http://livekit:7880",
                ApiKey = "key",
                ApiSecret = new string('s', LiveKitOptions.MinimumSecretLength),
            },
        };
        options.Proxy.TrustedNetworks.Add("172.16.0.0/12");
        return options;
    }

    private static ValidateOptionsResult Validate(MeetyOptions options) => new MeetyOptionsValidator().Validate(null, options);

    [Fact]
    public void Validate_CompleteSettings_Succeeds() => Assert.True(Validate(Valid()).Succeeded);

    [Theory]
    [InlineData("Standard", true)]
    [InlineData(" diagnostic ", true)]
    [InlineData("Verbose", false)]
    [InlineData("", false)]
    public void Validate_ObservabilityProfile_IsStandardOrDiagnostic(string profile, bool valid)
    {
        MeetyOptions options = Valid();
        options.Observability.Profile = profile;

        ValidateOptionsResult result = Validate(options);

        Assert.Equal(valid, result.Succeeded);
        if (!valid)
        {
            Assert.Contains("Meety:Observability:Profile", result.FailureMessage, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Validate_EmptySettings_NamesEveryRequiredKey()
    {
        ValidateOptionsResult result = Validate(new MeetyOptions());

        Assert.True(result.Failed);
        string message = result.FailureMessage;
        Assert.Contains("Meety:PublicBaseUrl", message, StringComparison.Ordinal);
        Assert.Contains("Meety:LiveKit:PublicUrl", message, StringComparison.Ordinal);
        Assert.Contains("Meety:LiveKit:ApiUrl", message, StringComparison.Ordinal);
        Assert.Contains("Meety:LiveKit:ApiKey", message, StringComparison.Ordinal);
        Assert.Contains("Meety:LiveKit:ApiSecret", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://meet.example.com/path")]
    [InlineData("https://meet.example.com/?q=1")]
    [InlineData("ftp://meet.example.com")]
    [InlineData("meet.example.com")]
    public void Validate_PublicBaseUrlNotAnHttpOrigin_Fails(string value)
    {
        MeetyOptions options = Valid();
        options.PublicBaseUrl = value;

        Assert.True(Validate(options).Failed);
    }

    [Fact]
    public void Validate_PublicBaseUrlWithTrailingSlash_Succeeds()
    {
        MeetyOptions options = Valid();
        options.PublicBaseUrl = "https://meet.example.com/";

        Assert.True(Validate(options).Succeeded);
    }

    [Theory]
    [InlineData("https://rtc.example.com")]
    [InlineData("rtc.example.com")]
    public void Validate_LiveKitPublicUrlNotWebSocket_Fails(string value)
    {
        MeetyOptions options = Valid();
        options.LiveKit.PublicUrl = value;

        Assert.True(Validate(options).Failed);
    }

    [Theory]
    [InlineData("http://meet.example.com", "wss://rtc.example.com", "Meety:PublicBaseUrl must use https")]
    [InlineData("http://192.168.1.20:8080", "wss://rtc.example.com", "Meety:PublicBaseUrl must use https")]
    [InlineData("https://meet.example.com", "ws://rtc.example.com", "Meety:LiveKit:PublicUrl must use wss")]
    public void Validate_PlainHttpOrWsForAnotherComputer_Fails(string baseUrl, string signalingUrl, string expected)
    {
        MeetyOptions options = Valid();
        options.PublicBaseUrl = baseUrl;
        options.LiveKit.PublicUrl = signalingUrl;

        ValidateOptionsResult result = Validate(options);

        Assert.True(result.Failed);
        Assert.Contains(expected, result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://127.0.0.1:8080", "ws://127.0.0.1:7880")]
    [InlineData("http://localhost:5173", "ws://localhost:7880")]
    [InlineData("http://meet.localhost", "ws://rtc.localhost")]
    [InlineData("http://[::1]:8080", "ws://[::1]:7880")]
    public void Validate_PlainHttpOrWsOnThisComputer_Succeeds(string baseUrl, string signalingUrl)
    {
        MeetyOptions options = Valid();
        options.PublicBaseUrl = baseUrl;
        options.LiveKit.PublicUrl = signalingUrl;
        options.LiveKit.ApiUrl = "http://livekit:7880"; // internal management traffic stays plain HTTP

        Assert.True(Validate(options).Succeeded);
    }

    [Fact]
    public void Validate_ShortSecret_FailsWithoutEchoingTheSecret()
    {
        MeetyOptions options = Valid();
        options.LiveKit.ApiSecret = "short-secret-value";

        ValidateOptionsResult result = Validate(options);

        Assert.True(result.Failed);
        Assert.DoesNotContain("short-secret-value", result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_InvalidTrustedNetwork_NamesTheIndex()
    {
        MeetyOptions options = Valid();
        options.Proxy.TrustedNetworks.Add("not-a-network");

        ValidateOptionsResult result = Validate(options);

        Assert.True(result.Failed);
        Assert.Contains("Meety:Proxy:TrustedNetworks:1", result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("   seven  ")]
    public void Validate_ShortCreationCode_Fails(string code)
    {
        MeetyOptions options = Valid();
        options.Abuse.CreationCode = code;

        ValidateOptionsResult result = Validate(options);

        Assert.True(result.Failed);
        Assert.Contains("Meety:Abuse:CreationCode", result.FailureMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(code.Trim(), result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_EmptyCreationCode_MeansOpen() => Assert.True(Validate(Valid()).Succeeded);

    [Theory]
    [InlineData("CreatePerMinute")]
    [InlineData("JoinPerMinute")]
    [InlineData("IdentityPerMinute")]
    [InlineData("FailedCodesPerQuarterHour")]
    public void Validate_ZeroRate_Fails(string key)
    {
        MeetyOptions options = Valid();
        typeof(AbuseOptions).GetProperty(key)!.SetValue(options.Abuse, 0);

        Assert.Contains($"Meety:Abuse:{key}", Validate(options).FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_NegativeRoomCap_Fails()
    {
        MeetyOptions options = Valid();
        options.Abuse.MaxActiveRooms = -1;

        Assert.True(Validate(options).Failed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("kVppDbvqgLLKU7y93I2hMQ")]
    [InlineData(" kVppDbvqgLLKU7y93I2hMQ\n")] // a line end from a secrets file
    public void Validate_TestMeetingKey_OffOrGenerated_Succeeds(string key)
    {
        MeetyOptions options = Valid();
        options.TestMeeting.Key = key;

        Assert.True(Validate(options).Succeeded);
    }

    [Theory]
    [InlineData("my-test-meeting")] // too short
    [InlineData("kVppDbvqgLLKU7y93I2hMQA")] // too long
    [InlineData("kVppDbvqgLLKU7y93I2hMR")] // not a canonical encoding
    [InlineData("kVppDbvqgLLK+7y93I2hMQ")] // standard base64
    [InlineData("kVppDbvqgLLKU7y93I2hM=")] // padding
    [InlineData("AAAAAAAAAAAAAAAAAAAAAA")] // a typed pattern, not random
    [InlineData("abcabcabcabcabcabcabcA")]
    public void Validate_TestMeetingKey_NotAGeneratedKey_FailsWithoutShowingIt(string key)
    {
        MeetyOptions options = Valid();
        options.TestMeeting.Key = key;

        ValidateOptionsResult result = Validate(options);

        Assert.True(result.Failed);
        Assert.Contains("Meety:TestMeeting:Key", result.FailureMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(key, result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://user:pass@meet.example.com", "Meety:PublicBaseUrl must not contain a user name")]
    [InlineData("https://meet.example.com:443", null)]
    public void Validate_PublicBaseUrl_UserInfo(string value, string? expected)
    {
        MeetyOptions options = Valid();
        options.PublicBaseUrl = value;

        AssertResult(Validate(options), expected);
    }

    [Theory]
    [InlineData("wss://rtc.example.com/livekit", null)]
    [InlineData("wss://rtc.example.com/?token=x", "Meety:LiveKit:PublicUrl must not contain a query or fragment")]
    [InlineData("wss://rtc.example.com/#x", "Meety:LiveKit:PublicUrl must not contain a query or fragment")]
    [InlineData("wss://u:p@rtc.example.com", "Meety:LiveKit:PublicUrl must not contain a user name")]
    [InlineData("ws://localhost:7880", "Meety:LiveKit:PublicUrl must use wss when Meety:PublicBaseUrl uses https")]
    public void Validate_SignalingUrl(string value, string? expected)
    {
        MeetyOptions options = Valid();
        options.LiveKit.PublicUrl = value;

        AssertResult(Validate(options), expected);
    }

    [Theory]
    [InlineData("http://livekit:7880/", null)]
    [InlineData("http://livekit:7880/prefix", "Meety:LiveKit:ApiUrl must be an origin")]
    [InlineData("http://livekit:7880/?a=b", "Meety:LiveKit:ApiUrl must be an origin")]
    [InlineData("http://key:secret@livekit:7880", "Meety:LiveKit:ApiUrl must not contain a user name")]
    public void Validate_ApiUrl(string value, string? expected)
    {
        MeetyOptions options = Valid();
        options.LiveKit.ApiUrl = value;

        AssertResult(Validate(options), expected);
    }

    [Fact]
    public void Validate_UserInfo_IsNeverEchoed()
    {
        MeetyOptions options = Valid();
        options.LiveKit.ApiUrl = "http://key:hidden-password-x@livekit:7880";

        Assert.DoesNotContain("hidden-password-x", Validate(options).FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://meet.example.com", "wss://rtc.example.com", false)]
    [InlineData("http://127.0.0.1:8080", "ws://127.0.0.1:7880", true)]
    [InlineData("https://meet.localhost", "wss://rtc.localhost", true)]
    public void Validate_DevelopmentSecret_OnlyOnThisComputer(string origin, string signaling, bool allowed)
    {
        MeetyOptions options = Valid();
        options.PublicBaseUrl = origin;
        options.LiveKit.PublicUrl = signaling;
        options.LiveKit.ApiSecret = LiveKitOptions.DevelopmentSecret;

        ValidateOptionsResult result = Validate(options);

        Assert.Equal(allowed, result.Succeeded);
        if (!allowed)
        {
            Assert.Contains("published development secret", result.FailureMessage, StringComparison.Ordinal);
            Assert.DoesNotContain(LiveKitOptions.DevelopmentSecret, result.FailureMessage, StringComparison.Ordinal);
        }
    }

    private static void AssertResult(ValidateOptionsResult result, string? expected)
    {
        if (expected is null)
        {
            Assert.True(result.Succeeded, result.FailureMessage);
        }
        else
        {
            Assert.True(result.Failed);
            Assert.Contains(expected, result.FailureMessage, StringComparison.Ordinal);
        }
    }

    private const string GoodSigningSecret = "q8Vh0Zr3xT2mB9kLw4Yp6sN1cF7jD5aE0uR8iO3gH2M=";
    private const string GoodApiKey = "Zk3vQ9pL2mX7wR4tY8nB1cF6hJ0sD5gA";

    private static IntegrationClient AddIntegration(MeetyOptions options, string id = "app", params string[] keys)
    {
        IntegrationClient client = new() { Id = id };
        foreach (string key in keys)
        {
            client.Keys.Add(key);
        }

        options.Integrations.Add(client);
        return client;
    }

    [Fact]
    public void Validate_SchedulingAndIntegrationOff_Succeeds() => Assert.True(Validate(Valid()).Succeeded);

    [Fact]
    public void Validate_GoodSigningSecretAndKey_Succeed()
    {
        MeetyOptions options = Valid();
        options.Scheduling.SigningSecret = GoodSigningSecret;
        AddIntegration(options, "app", GoodApiKey);
        Assert.True(Validate(options).Succeeded);
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("under_score")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456")] // 33 characters
    public void Validate_BadIntegrationId_Fails(string id)
    {
        MeetyOptions options = Valid();
        AddIntegration(options, id, GoodApiKey);
        Assert.Contains("Meety:Integrations:0:Id", Validate(options).FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_IntegrationWithoutKey_OrRepeatedId_Fails()
    {
        MeetyOptions none = Valid();
        AddIntegration(none, "app", " ");
        Assert.Contains("Meety:Integrations:0:Keys needs", Validate(none).FailureMessage, StringComparison.Ordinal);

        MeetyOptions twice = Valid();
        AddIntegration(twice, "app", GoodApiKey);
        AddIntegration(twice, "app", "Pq7wE2rT9yU4iO1pA6sD3fG8hJ5kL0zX");
        Assert.Contains("Meety:Integrations:1:Id repeats", Validate(twice).FailureMessage, StringComparison.Ordinal);
    }

    /// <summary>The Compose file passes every integration variable, also when they are empty.</summary>
    [Fact]
    public void Validate_BlankIntegrationEntry_IsIgnored()
    {
        MeetyOptions options = Valid();
        IntegrationClient blank = AddIntegration(options, " ", " ", "");
        blank.ReturnOrigins.Add("");
        Assert.True(Validate(options).Succeeded, Validate(options).FailureMessage);
    }

    [Theory]
    [InlineData("https://app.example.com", true)]
    [InlineData("http://localhost:5173", true)]
    [InlineData("https://app.example.com/", false)]
    [InlineData("https://app.example.com/path", false)]
    [InlineData("ftp://app.example.com", false)]
    [InlineData("app.example.com", false)]
    public void Validate_ReturnOrigins(string origin, bool valid)
    {
        MeetyOptions options = Valid();
        AddIntegration(options, "app", GoodApiKey).ReturnOrigins.Add(origin);
        Assert.Equal(valid, Validate(options).Succeeded);
    }

    [Fact]
    public void Validate_NotificationsNeedASecret_OfTheirOwn_AndLiveKitsWebhooks()
    {
        MeetyOptions options = Valid();
        IntegrationClient client = AddIntegration(options, "app", GoodApiKey);
        client.NotificationUrl = "https://app.example.com/meety";
        Assert.Contains("NotificationSecret", Validate(options).FailureMessage, StringComparison.Ordinal);
        client.NotificationSecret = GoodApiKey;
        Assert.Contains("NotificationSecret", Validate(options).FailureMessage, StringComparison.Ordinal);
        client.NotificationSecret = "Hn4tW8qZ2vK6xP0rB5mC9yD3fG7jL1sA";
        Assert.Contains("needs Meety:Observability:LiveKitWebhooks", Validate(options).FailureMessage, StringComparison.Ordinal);
        options.Observability.LiveKitWebhooks = true;
        Assert.True(Validate(options).Succeeded, Validate(options).FailureMessage);
    }

    [Fact]
    public void Validate_IntegrationLimitsWithinTheOperators()
    {
        MeetyOptions options = Valid();
        options.Integration.MaxDurationMinutes = 60;
        IntegrationClient client = AddIntegration(options, "app", GoodApiKey);
        client.MaxDurationMinutes = 61;
        Assert.Contains("Meety:Integrations:0:MaxDurationMinutes", Validate(options).FailureMessage, StringComparison.Ordinal);
        client.MaxDurationMinutes = 60;
        Assert.True(Validate(options).Succeeded);

        options.Integration.MaxDurationMinutes = 0;
        Assert.Contains("Meety:Integration:MaxDurationMinutes", Validate(options).FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_ShortRoomSecret_Fails()
    {
        MeetyOptions options = Valid();
        options.Integration.RoomSecrets.Add("short");
        Assert.Contains("Meety:Integration:RoomSecrets:0", Validate(options).FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not base64 at all!")]
    [InlineData("c2hvcnQ=")]                                      // 5 bytes
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]   // 32 zero bytes: a pattern
    public void Validate_BadSigningSecret_FailsWithoutEchoingIt(string secret)
    {
        MeetyOptions options = Valid();
        options.Scheduling.SigningSecret = secret;
        ValidateOptionsResult result = Validate(options);
        Assert.True(result.Failed);
        Assert.Contains("Meety:Scheduling:SigningSecret", result.FailureMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 12)]
    [InlineData(90, 0)]
    [InlineData(4000, 12)]
    [InlineData(90, 200)]
    public void Validate_SchedulingLimitsOutOfRange_Fail(int days, int hours)
    {
        MeetyOptions options = Valid();
        options.Scheduling.MaxDaysAhead = days;
        options.Scheduling.MaxHours = hours;
        Assert.True(Validate(options).Failed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1441)]
    public void Validate_LaunchMinutesOutOfRange_Fails(int minutes)
    {
        MeetyOptions options = Valid();
        options.Integration.LaunchMinutes = minutes;
        Assert.True(Validate(options).Failed);
    }

    [Fact]
    public void Validate_LongestApiKey_IsValid()
    {
        MeetyOptions options = Valid();
        AddIntegration(options, "app", Base64Like(IntegrationOptions.MaximumKeyLength));
        Assert.False(Validate(options).Failed);
    }

    internal static string Base64Like(int length) =>
        string.Concat(Enumerable.Range(0, length).Select(i => "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_"[(i * 7) % 64]));

    [Theory]
    [InlineData("too-short")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("Zk3vQ9pL2mX7wR4t Y8nB1cF6hJ0sD5gA")]
    [InlineData("Zk3vQ9pL2mX7wR4tÄY8nB1cF6hJ0sD5gA")]
    [InlineData(null)] // 513 characters, longer than a request may present
    public void Validate_WeakApiKey_FailsWithoutEchoingIt(string? key)
    {
        key ??= Base64Like(IntegrationOptions.MaximumKeyLength + 1);
        MeetyOptions options = Valid();
        AddIntegration(options, "app", key);
        ValidateOptionsResult result = Validate(options);
        Assert.True(result.Failed);
        Assert.Contains("Meety:Integrations:0:Keys:0", result.FailureMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(key, result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_RepeatedOrSharedSecrets_Fail()
    {
        MeetyOptions repeated = Valid();
        AddIntegration(repeated, "one", GoodApiKey);
        AddIntegration(repeated, "two", GoodApiKey);
        Assert.Contains("repeats a key", Validate(repeated).FailureMessage, StringComparison.Ordinal);

        MeetyOptions shared = Valid();
        shared.Scheduling.SigningSecret = GoodSigningSecret;
        AddIntegration(shared, "app", GoodSigningSecret);
        Assert.Contains("must differ", Validate(shared).FailureMessage, StringComparison.Ordinal);
    }
}
