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
}
