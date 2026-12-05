using System.Diagnostics;
using Meety.Server.Hosting;

namespace Meety.IntegrationTests;

/// <summary>Refused settings end the real server process with a defined exit code and a message
/// naming the settings, never their values (not an unhandled exception that aborts the runtime).</summary>
public sealed class StartupRefusalTests
{
    private const string DevelopmentSecret = LiveKitOptions.DevelopmentSecret;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MissingSettings_ExitsWithSettingsRefusedCode()
    {
        (int exitCode, string output) = await RunServerAsync(new Dictionary<string, string>());

        Assert.Equal(StartupExitCodes.SettingsRefused, exitCode);
        Assert.Contains("Settings refused, not starting", output, StringComparison.Ordinal);
        Assert.Contains("Meety:PublicBaseUrl is required.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled exception", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Meety__LiveKit__ApiSecret", "", "Meety:LiveKit:ApiSecret", null)]
    [InlineData("Meety__LiveKit__ApiSecret", DevelopmentSecret, "published development secret", DevelopmentSecret)]
    [InlineData("Meety__LiveKit__ApiUrl", "http://user:pass-0123@livekit.internal:7880/path", "Meety:LiveKit:ApiUrl", "pass-0123")]
    [InlineData("Meety__TestMeeting__Key", "my-test-meeting", "Meety:TestMeeting:Key", "my-test-meeting")]
    public async Task InvalidSetting_NamesTheSettingButNotTheValue(string name, string value, string expected, string? secret)
    {
        Dictionary<string, string> settings = ValidSettings();
        settings[name] = value;

        (int exitCode, string output) = await RunServerAsync(settings);

        Assert.Equal(StartupExitCodes.SettingsRefused, exitCode);
        Assert.Contains("Settings refused, not starting", output, StringComparison.Ordinal);
        Assert.Contains(expected, output, StringComparison.Ordinal);
        if (secret is not null)
        {
            Assert.DoesNotContain(secret, output, StringComparison.Ordinal);
        }
    }

    private static Dictionary<string, string> ValidSettings() => new()
    {
        ["Meety__PublicBaseUrl"] = MeetyFactory.PublicOrigin,
        ["Meety__LiveKit__PublicUrl"] = MeetyFactory.LiveKitPublicUrl,
        ["Meety__LiveKit__ApiUrl"] = "http://127.0.0.1:7880",
        ["Meety__LiveKit__ApiKey"] = "APIstartuptest",
        ["Meety__LiveKit__ApiSecret"] = MeetyFactory.LiveKitApiSecret,
    };

    private static async Task<(int ExitCode, string Output)> RunServerAsync(IReadOnlyDictionary<string, string> settings)
    {
        ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Meety.Server.dll"));
        foreach (string name in start.Environment.Keys.Where(k => k.StartsWith("Meety__", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(name);
        }

        // Production: no development settings fill the gaps. Port 0 in case validation ever passes.
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        start.Environment["ASPNETCORE_HTTP_PORTS"] = "0";
        start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        foreach ((string name, string value) in settings)
        {
            start.Environment[name] = value;
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("server did not start");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(Ct);
        Task<string> stderr = process.StandardError.ReadToEndAsync(Ct);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        return (process.ExitCode, await stdout + await stderr);
    }
}
