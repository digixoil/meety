using System.Diagnostics.Metrics;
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
/// timeout; the result never contains URLs or credentials.
/// <para>Changes are logged once (lost, with the reason; back), not on every probe, and the last
/// result is the metric <c>meety.livekit.ready</c> (1 ready, 0 not; absent before the first check).
/// Probe requests stay out of traces, so these are where readiness shows.</para></summary>
public sealed class LiveKitHealthCheck : IHealthCheck, IDisposable
{
    public const string HttpClientName = "livekit-health";

    public static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(5);

    // Room names Meety creates are derived from invitation keys and never contain this.
    private const string ProbeBody = """{"names":["meety-readiness-probe"]}""";

    private readonly SemaphoreSlim _single = new(1, 1);
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly LiveKitAccessTokens _tokens;
    private readonly IOptions<MeetyOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<LiveKitHealthCheck> _logger;
    // Replaced whole (never mutated), read without the lock by the gauge and the cache.
    private Snapshot? _last;

    public LiveKitHealthCheck(
        IHttpClientFactory httpClientFactory, LiveKitAccessTokens tokens, IOptions<MeetyOptions> options, TimeProvider time,
        IMeterFactory meters, ILogger<LiveKitHealthCheck> logger)
    {
        ArgumentNullException.ThrowIfNull(meters);
        _httpClientFactory = httpClientFactory;
        _tokens = tokens;
        _options = options;
        _time = time;
        _logger = logger;
        meters.Create(MeetyMetrics.MeterName).CreateObservableGauge(
            "meety.livekit.ready",
            () => Volatile.Read(ref _last) is { } last ? [new Measurement<int>(last.Result.Status == HealthStatus.Healthy ? 1 : 0)] : Array.Empty<Measurement<int>>(),
            description: "Whether LiveKit's room API accepted Meety's credentials at the last readiness check (1) or not (0).");
    }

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
            HealthStatus? before = Volatile.Read(ref _last)?.Result.Status;
            Volatile.Write(ref _last, new Snapshot(result, _time.GetUtcNow()));
            if (before != result.Status)
            {
                if (result.Status == HealthStatus.Healthy)
                {
                    _logger.LiveKitReady();
                }
                else
                {
                    _logger.LiveKitNotReady(result.Description ?? "unknown");
                }
            }

            return result;
        }
        finally
        {
            _single.Release();
        }
    }

    public void Dispose() => _single.Dispose();

    private HealthCheckResult? CachedResultIfFresh() =>
        Volatile.Read(ref _last) is { } last && _time.GetUtcNow() - last.At < CacheFor ? last.Result : null;

    private async Task<HealthCheckResult> ProbeAsync(CancellationToken cancellationToken)
    {
        HttpClient client = _httpClientFactory.CreateClient(HttpClientName);
        Uri uri = new(new Uri(_options.Value.LiveKit.ApiUrl), "/twirp/livekit.RoomService/ListRooms");
        using HttpRequestMessage request = new(HttpMethod.Post, uri)
        {
            Content = new StringContent(ProbeBody, Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _tokens.CreateAdminToken());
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

    private sealed record Snapshot(HealthCheckResult Result, DateTimeOffset At);
}
