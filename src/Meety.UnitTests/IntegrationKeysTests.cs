using Meety.Server.Api;
using Meety.Server.Hosting;
using Microsoft.Extensions.Options;

namespace Meety.UnitTests;

public sealed class IntegrationKeysTests
{
    private const string First = "Zk3vQ9pL2mX7wR4tY8nB1cF6hJ0sD5gA";
    private const string Second = "Pq7wE2rT9yU4iO1pA6sD3fG8hJ5kL0zX";

    private static IntegrationKeys Keys(int budget = 2, params string[] keys)
    {
        MeetyOptions options = new() { Abuse = new AbuseOptions { FailedCodesPerQuarterHour = budget } };
        IntegrationClient client = new() { Id = "app" };
        foreach (string key in keys)
        {
            client.Keys.Add(key);
        }

        options.Integrations.Add(client);
        return new IntegrationKeys(Options.Create(options));
    }

    [Fact]
    public void LongestValidKey_IsAccepted_LongerHeaderValue_IsNot()
    {
        string longest = MeetyOptionsValidatorTests.Base64Like(IntegrationOptions.MaximumKeyLength);
        using IntegrationKeys keys = Keys(5, longest);
        Assert.Equal(IntegrationKeyResult.Accepted, keys.Evaluate("a", "Bearer " + longest));
        Assert.Equal(IntegrationKeyResult.Rejected, keys.Evaluate("a", "Bearer " + longest + "x"));
    }

    [Fact]
    public void NoKeys_IsOff()
    {
        using IntegrationKeys keys = Keys(2, "", " ");
        Assert.False(keys.Enabled);
    }

    [Theory]
    [InlineData("Bearer " + First)]
    [InlineData("bearer " + Second)]
    [InlineData("Bearer  " + First + " ")]
    public void AnyConfiguredKey_IsAccepted(string header)
    {
        using IntegrationKeys keys = Keys(2, First, Second);
        Assert.Equal(IntegrationKeyResult.Accepted, keys.Evaluate("a", header));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(First)]
    [InlineData("Basic " + First)]
    [InlineData("Bearer ")]
    [InlineData("Bearer " + First + "x")]
    public void MissingOrWrongKey_IsRejected(string? header)
    {
        using IntegrationKeys keys = Keys(5, First);
        Assert.Equal(IntegrationKeyResult.Rejected, keys.Evaluate("a", header));
    }

    [Fact]
    public void Failures_AreLimitedPerAddress_ButARightKeyStillWorks()
    {
        using IntegrationKeys keys = Keys(2, First);
        Assert.Equal(IntegrationKeyResult.Rejected, keys.Evaluate("a", "Bearer wrong"));
        Assert.Equal(IntegrationKeyResult.Rejected, keys.Evaluate("a", "Bearer wrong"));
        Assert.Equal(IntegrationKeyResult.Limited, keys.Evaluate("a", "Bearer wrong"));
        Assert.Equal(IntegrationKeyResult.Rejected, keys.Evaluate("b", "Bearer wrong"));
        Assert.Equal(IntegrationKeyResult.Accepted, keys.Evaluate("a", "Bearer " + First));
    }

    [Fact]
    public void AKey_IdentifiesItsIntegration()
    {
        MeetyOptions options = new();
        IntegrationClient one = new() { Id = "one" };
        one.Keys.Add(First);
        IntegrationClient two = new() { Id = "two" };
        two.Keys.Add(Second);
        options.Integrations.Add(one);
        options.Integrations.Add(two);
        using IntegrationKeys keys = new(Options.Create(options));

        Assert.Equal(IntegrationKeyResult.Accepted, keys.Evaluate("a", "Bearer " + Second, out IntegrationClient? caller));
        Assert.Same(two, caller);
        Assert.Equal(IntegrationKeyResult.Rejected, keys.Evaluate("a", "Bearer wrong", out caller));
        Assert.Null(caller);
    }
}
