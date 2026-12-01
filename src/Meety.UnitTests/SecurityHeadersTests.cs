using Meety.Server.Hosting;

namespace Meety.UnitTests;

public sealed class SecurityHeadersTests
{
    [Fact]
    public void BuildContentSecurityPolicy_SecureLiveKit_AllowsOnlySelfAndLiveKitOrigin()
    {
        string csp = SecurityHeaders.BuildContentSecurityPolicy("wss://rtc.example.com");

        Assert.Contains("connect-src 'self' wss://rtc.example.com https://rtc.example.com", csp, StringComparison.Ordinal);
        Assert.Contains("script-src 'self'", csp, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("*", csp, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildContentSecurityPolicy_LocalLiveKitWithPort_KeepsPort()
    {
        string csp = SecurityHeaders.BuildContentSecurityPolicy("ws://127.0.0.1:7880");

        Assert.Contains("connect-src 'self' ws://127.0.0.1:7880 http://127.0.0.1:7880", csp, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildContentSecurityPolicy_InvalidUrl_FallsBackToSelf()
    {
        string csp = SecurityHeaders.BuildContentSecurityPolicy("not a url");

        Assert.Contains("connect-src 'self';", csp, StringComparison.Ordinal);
    }
}
