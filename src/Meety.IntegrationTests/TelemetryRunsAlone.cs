namespace Meety.IntegrationTests;

/// <summary>
/// Telemetry is captured by process-wide listeners, so tests that read it run alone:
/// spans and logs of tests running in parallel would otherwise land in their exporters.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TelemetryRunsAlone
{
    public const string Name = "Telemetry";
}
