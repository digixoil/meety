using Meety.Server.Diagnostics;

namespace Meety.UnitTests;

public sealed class ComponentIdentityTests
{
    [Theory]
    [InlineData("refs/heads/main", "main")]
    [InlineData("refs/tags/v0.1.0", "v0.1.0")]
    [InlineData("origin/feature/x", "feature/x")]
    [InlineData(" main ", "main")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void NormalizeBranch_KnownPrefixes_AreRemoved(string? input, string? expected) =>
        Assert.Equal(expected, ComponentIdentity.NormalizeBranch(input));

    [Fact]
    public void ToString_AllParts_FormatsSingleLine()
    {
        ComponentIdentity identity = new("Meety.Server", "Meety", "0.1.0", "abc1234567", "main", null);

        Assert.Equal("Meety v0.1.0 (commit abc1234567) [main]", identity.ToString());
    }

    [Fact]
    public void ToString_NoCommitOrBranch_OmitsThem()
    {
        ComponentIdentity identity = new("Meety.Server", "Meety", "0.1.0-dev", null, null, null);

        Assert.Equal("Meety v0.1.0-dev", identity.ToString());
    }

    [Fact]
    public void Current_ServerAssembly_ReportsProductAndVersion()
    {
        ComponentIdentity identity = ComponentIdentity.Current;

        Assert.Equal("Meety.Server", identity.Component);
        Assert.Equal("Meety", identity.Product);
        Assert.StartsWith("0.", identity.Version, StringComparison.Ordinal);
        Assert.DoesNotContain("+", identity.Version, StringComparison.Ordinal);
    }
}
