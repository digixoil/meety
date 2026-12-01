using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace Meety.Server.Diagnostics;

public static class DiagnosticsEndpoints
{
    public const string ReadyTag = "ready";

    public static IEndpointRouteBuilder MapDiagnosticsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Liveness: the process answers; no dependency checks.
        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });

        // Readiness: dependencies (LiveKit) reachable.
        endpoints.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains(ReadyTag),
        });

        endpoints.MapGet("/system/component-identity", () => TypedResults.Ok(ComponentIdentity.Current))
            .WithName("GetComponentIdentity");

        return endpoints;
    }
}
