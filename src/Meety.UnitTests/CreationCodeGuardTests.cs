using Meety.Server.Api;
using Meety.Server.Hosting;
using Microsoft.Extensions.Options;

namespace Meety.UnitTests;

/// <summary>The creation code under simultaneous attempts: the lockout is exact.</summary>
public sealed class CreationCodeGuardTests
{
    private const string Code = "right-code-123";

    private static CreationCodeGuard Guard(int failures = 5) =>
        new(Options.Create(new MeetyOptions { Abuse = new AbuseOptions { CreationCode = Code, FailedCodesPerQuarterHour = failures } }));

    [Fact]
    public void NoCodeConfigured_AcceptsAnything()
    {
        using CreationCodeGuard guard = new(Options.Create(new MeetyOptions()));

        Assert.False(guard.Required);
        Assert.Equal(CreationCodeResult.Accepted, guard.Evaluate("a", null));
    }

    [Fact]
    public void MissingCode_IsNotCountedAsWrong()
    {
        using CreationCodeGuard guard = Guard(failures: 1);

        Assert.Equal(CreationCodeResult.Missing, guard.Evaluate("a", " "));
        Assert.Equal(CreationCodeResult.Missing, guard.Evaluate("a", null));
        Assert.Equal(CreationCodeResult.Accepted, guard.Evaluate("a", $" {Code} "));
    }

    [Fact]
    public void SimultaneousWrongAttempts_CountExactlyTheAllowance_ThenEvenTheRightCodeIsLockedOut()
    {
        using CreationCodeGuard guard = Guard(failures: 5);
        CreationCodeResult[] results = new CreationCodeResult[50];

        Parallel.For(0, results.Length, i => results[i] = guard.Evaluate("a", $"wrong-{i}"));

        Assert.Equal(5, results.Count(r => r == CreationCodeResult.Wrong));
        Assert.Equal(45, results.Count(r => r == CreationCodeResult.LockedOut));
        Assert.Equal(CreationCodeResult.LockedOut, guard.Evaluate("a", Code));
        Assert.Equal(CreationCodeResult.Accepted, guard.Evaluate("b", Code));
    }
}
