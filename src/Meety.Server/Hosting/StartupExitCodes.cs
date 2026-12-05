namespace Meety.Server.Hosting;

/// <summary>Process exit codes of the server besides 0 (stopped normally). The health probe has
/// its own (0 healthy, 1 not).</summary>
public static class StartupExitCodes
{
    /// <summary>Settings failed validation; the log line (event 1002) names them.</summary>
    public const int SettingsRefused = 2;
}
