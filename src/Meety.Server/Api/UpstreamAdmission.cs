using System.Threading.RateLimiting;
using Meety.Server.Hosting;

namespace Meety.Server.Api;

/// <summary>Bounds the conference requests (they call LiveKit) handled at the same time, across all
/// visitors: the per-address rate limits keep one visitor fair but do not bound the total. A request
/// beyond the bound is refused at once (no queue) as busy. Health, identity and static files are
/// not counted.</summary>
public sealed class UpstreamAdmission(int permits = UpstreamAdmission.DefaultPermits) : IDisposable
{
    /// <summary>Generous for a small server: each request makes one to four LiveKit calls of at
    /// most 5 s each, and normally finishes in milliseconds.</summary>
    public const int DefaultPermits = 64;

    private readonly ConcurrencyLimiter _limiter = new(new ConcurrencyLimiterOptions
    {
        PermitLimit = permits,
        QueueLimit = 0,
    });

    /// <summary>Lease to hold while the request runs; not acquired when the bound is reached.</summary>
    public RateLimitLease TryEnter() => _limiter.AttemptAcquire();

    public void Dispose() => _limiter.Dispose();
}

/// <summary>Endpoint filter applying <see cref="UpstreamAdmission"/>.</summary>
public sealed class UpstreamAdmissionFilter(UpstreamAdmission admission, ILogger<UpstreamAdmissionFilter> logger) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        using RateLimitLease lease = admission.TryEnter();
        if (!lease.IsAcquired)
        {
            logger.ServerBusy();
            return ApiProblems.Busy(context.HttpContext);
        }

        return await next(context).ConfigureAwait(false);
    }
}

/// <summary>Problems shared by several endpoints.</summary>
public static class ApiProblems
{
    public const string BusyType = "urn:meety:server-busy";

    /// <summary>Too much work right now; a retry in a moment is likely to succeed.</summary>
    public static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult Busy(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Response.Headers.RetryAfter = "2";
        return TypedResults.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable, title: "Server busy",
            detail: "The server is busy. Try again in a moment.", type: BusyType);
    }
}
