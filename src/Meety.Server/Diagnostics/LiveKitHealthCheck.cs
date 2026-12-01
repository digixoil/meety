using Meety.Server.Hosting;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Meety.Server.Diagnostics;

/// <summary>Readiness: the LiveKit server answers on its private HTTP port (GET / returns 200 "OK").
/// Bounded by the client timeout; the result never contains URLs or credentials.</summary>
public sealed class LiveKitHealthCheck(IHttpClientFactory httpClientFactory, IOptions<MeetyOptions> options) : IHealthCheck
{
    public const string HttpClientName = "livekit-health";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        HttpClient client = httpClientFactory.CreateClient(HttpClientName);
        try
        {
            using HttpResponseMessage response = await client
                .GetAsync(new Uri(options.Value.LiveKit.ApiUrl), cancellationToken)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy("LiveKit reachable")
                : HealthCheckResult.Unhealthy($"LiveKit returned {(int)response.StatusCode}");
        }
        catch (HttpRequestException)
        {
            return HealthCheckResult.Unhealthy("LiveKit unreachable");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("LiveKit timeout");
        }
    }
}
