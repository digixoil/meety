using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Meety.AppHost;

/// <summary>Checks Node.js before the web resources start. npm refuses an older Node.js for the web
/// client (engine-strict), and Aspire would report that only as a failed installer deep in its
/// output; this says it in one line. The minimum comes from the web client's package.json.</summary>
internal static partial class NodeRuntime
{
    private static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(15);

    public static void Require(string webDirectory)
    {
        int minimum = MinimumMajor(webDirectory);
        string? version = InstalledVersion();
        if (version is null)
        {
            throw new InvalidOperationException($"Node.js not found. Install Node.js {minimum} or later and start again.");
        }

        Match major = LeadingMajor().Match(version);
        if (!major.Success || int.Parse(major.Groups[1].Value, CultureInfo.InvariantCulture) < minimum)
        {
            throw new InvalidOperationException(
                $"Node.js {version} is too old: the web client needs {minimum} or later. Install it, or switch with your Node.js version manager, and start again.");
        }
    }

    private static int MinimumMajor(string webDirectory)
    {
        string path = Path.Combine(webDirectory, "package.json");
        using JsonDocument package = JsonDocument.Parse(File.ReadAllText(path));
        string? range = package.RootElement.TryGetProperty("engines", out JsonElement engines)
            && engines.TryGetProperty("node", out JsonElement node) ? node.GetString() : null;
        Match minimum = range is null ? Match.Empty : MinimumRange().Match(range);
        return minimum.Success
            ? int.Parse(minimum.Groups[1].Value, CultureInfo.InvariantCulture)
            : throw new InvalidOperationException($"{path}: engines.node must be '>=<major>', not '{range}'.");
    }

    private static string? InstalledVersion()
    {
        ProcessStartInfo start = new("node") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add("--version");
        try
        {
            using Process process = Process.Start(start) ?? throw new InvalidOperationException("node did not start");
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(VersionTimeout))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }

            return output.GetAwaiter().GetResult().Trim();
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return null; // not on PATH
        }
    }

    [GeneratedRegex(@"^>=\s*(\d+)")]
    private static partial Regex MinimumRange();

    [GeneratedRegex(@"^v?(\d+)\.")]
    private static partial Regex LeadingMajor();
}
