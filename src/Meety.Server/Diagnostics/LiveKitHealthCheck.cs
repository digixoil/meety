using System.Net.Http.Headers;
using System.Text;
using Meety.Server.Hosting;
using Meety.Server.Media;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Meety.Server.Diagnostics;

/// <summary>Readiness: LiveKit's room API accepts Meety's credentials. One authenticated call that
/// changes nothing (a room list for a name that is never used), so a wrong key or secret, a wrong
/// address or a proxy in between shows as not ready instead of only failing meetings. It proves
/// neither media nor TURN. Results are reused for <see cref="CacheFor"/>, so frequent probes (or a
/// visitor calling the endpoint) cause at most one LiveKit call per interval. Bounded by the client
/// timeout; the result never contains URLs or credentials.</summary>
public sealed class LiveKitHealthCheck(IHttpClientFactory httpClientFactory, LiveKitAccessTokens tokens, IOptions<MeetyOptions> options, TimeProvider time)
    : IHealthCheck, IDisposable
{
    public const string HttpClientName = "livekit-health";

    public static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(5);

    // Room names Meety creates are derived from invitation keys and never contain this.
    private const string ProbeBody = """{"names":["meety-readiness-probe"]}""";

    private readonly SemaphoreSlim _single = new(1, 1);
    private (HealthCheckResult Result, DateTimeOffset At)? _last;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (CachedResultIfFresh() is { } cached)
        {
            return cached;
        }

        await _single.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (CachedResultIfFresh() is { } coalesced)
            {
                return coalesced;
            }

            HealthCheckResult result = await ProbeAsync(cancellationToken).ConfigureAwait(false);
            _last = (result, time.GetUtcNow());
            return result;
        }
        finally
        {
            _single.Release();
        }
    }

    public void Dispose() => _single.Dispose();

    private HealthCheckResult? CachedResultIfFresh() =>
        _last is { } last && time.GetUtcNow() - last.At < CacheFor ? last.Result : null;

    private async Task<HealthCheckResult> ProbeAsync(CancellationToken cancellationToken)
    {
        HttpClient client = httpClientFactory.CreateClient(HttpClientName);
        Uri uri = new(new Uri(options.Value.LiveKit.ApiUrl), "/twirp/livekit.RoomService/ListRooms");
        using HttpRequestMessage request = new(HttpMethod.Post, uri)
        {
            Content = new StringContent(ProbeBody, Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.CreateAdminToken());
        try
        {
            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            return status switch
            {
                >= 200 and < 300 => HealthCheckResult.Healthy("LiveKit room API answers"),
                401 or 403 => HealthCheckResult.Unhealthy("LiveKit rejected the credentials"),
                _ => HealthCheckResult.Unhealthy($"LiveKit returned {status}"),
            };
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
