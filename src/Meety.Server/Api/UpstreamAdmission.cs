using System.Threading.RateLimiting;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;

namespace Meety.Server.Api;

/// <summary>Bounds the conference requests (they call LiveKit) handled at the same time, across all
/// visitors: the per-address rate limits keep one visitor fair but do not bound the total. A request
/// beyond the bound is refused at once (no queue) as busy. Health, identity and static files are
/// not counted. Each admitted request also gets <see cref="OperationBudget"/> for all its work.</summary>
public class UpstreamAdmission(int permits = UpstreamAdmission.DefaultPermits, TimeSpan? operationBudget = null) : IDisposable
{
    /// <summary>The whole server-side budget of one conference request: its LiveKit calls (5 s each
    /// at most) and its wait for a creation turn (10 s at most) together. Shorter than the web app's
    /// 20 s request limit, so the browser gets an answer instead of giving up.</summary>
    public static readonly TimeSpan DefaultOperationBudget = TimeSpan.FromSeconds(15);

    public TimeSpan OperationBudget { get; } = operationBudget ?? DefaultOperationBudget;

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

    /// <summary>Requests holding a lease now (for the metrics).</summary>
    public long ActiveRequests => permits - (_limiter.GetStatistics()?.CurrentAvailablePermits ?? permits);

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _limiter.Dispose();
        }
    }
}

/// <summary>The bound for status questions of other applications, apart from
/// <see cref="UpstreamAdmission"/>: they never take a place that starting or joining a meeting
/// needs, and few of them reach LiveKit at once. A question is one quick call, so its time is
/// short too: the caller asks again anyway.</summary>
public sealed class StatusAdmission(int permits = StatusAdmission.DefaultPermits, TimeSpan? operationBudget = null)
    : UpstreamAdmission(permits, operationBudget ?? TimeSpan.FromSeconds(5))
{
    public new const int DefaultPermits = 8;
}

/// <summary>Endpoint filter applying <see cref="UpstreamAdmission"/>.</summary>
public class UpstreamAdmissionFilter(UpstreamAdmission admission, MeetyMetrics metrics, ILogger<UpstreamAdmissionFilter> logger) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        using RateLimitLease lease = admission.TryEnter();
        if (!lease.IsAcquired)
        {
            logger.ServerBusy();
            metrics.RequestRefused(budgetExceeded: false);
            RequestOutcome.Set(context.HttpContext, "server_busy");
            return ApiProblems.Busy(context.HttpContext);
        }

        // One deadline for everything the request does: every LiveKit call and the creation turn
        // wait observe it through the request's token, so each step gets what is left. The handler's
        // token was bound before this filter ran: replaced here too.
        HttpContext http = context.HttpContext;
        CancellationToken aborted = http.RequestAborted;
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        deadline.CancelAfter(admission.OperationBudget);
        http.RequestAborted = deadline.Token;
        for (int i = 0; i < context.Arguments.Count; i++)
        {
            if (context.Arguments[i] is CancellationToken)
            {
                context.Arguments[i] = deadline.Token;
            }
        }

        try
        {
            return await next(context).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !aborted.IsCancellationRequested)
        {
            // Out of time. A creation cut off here may still have happened: an invitation key's room
            // stays empty and LiveKit removes it; a scheduled meeting's next join finds it.
            logger.OperationBudgetExceeded();
            metrics.RequestRefused(budgetExceeded: true);
            RequestOutcome.Set(http, "budget_exceeded");
            return ApiProblems.MediaUnavailable();
        }
        finally
        {
            http.RequestAborted = aborted;
        }
    }
}

/// <summary>Endpoint filter applying <see cref="StatusAdmission"/>.</summary>
public sealed class StatusAdmissionFilter(StatusAdmission admission, MeetyMetrics metrics, ILogger<UpstreamAdmissionFilter> logger)
    : UpstreamAdmissionFilter(admission, metrics, logger);

/// <summary>Problems shared by several endpoints.</summary>
public static class ApiProblems
{
    /// <summary>LiveKit did not answer, or not in time; nothing to fix on the caller's side.</summary>
    public static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult MediaUnavailable() => TypedResults.Problem(
        statusCode: StatusCodes.Status503ServiceUnavailable, title: "Media server unavailable", detail: "Try again in a moment.", type: "urn:meety:media-unavailable");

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
