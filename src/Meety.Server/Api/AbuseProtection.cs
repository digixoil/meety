using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Meety.Server.Api;

/// <summary>Rate-limit policies (per client address, after trusted forwarded headers) and their
/// ProblemDetails rejection.</summary>
public static class RateLimitPolicies
{
    public const string Create = "create";
    public const string Join = "join";
    public const string Lookup = "lookup";
    public const string Identity = "identity";
    public const string Diagnostics = "diagnostics";
    public const string RateLimitedType = "urn:meety:rate-limited";

    /// <summary>Budgets come from the validated <see cref="MeetyOptions"/>.</summary>
    public static IServiceCollection AddMeetyRateLimits(this IServiceCollection services)
    {
        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>().Configure<IOptions<MeetyOptions>>((options, meety) =>
        {
            AbuseOptions abuse = meety.Value.Abuse;
            options.AddPolicy(Create, context => PerMinute(context, Create, abuse.CreatePerMinute));
            options.AddPolicy(Join, context => PerMinute(context, Join, abuse.JoinPerMinute));
            // Looking a meeting up reaches LiveKit too; same budget as joining, counted separately
            // so opening a link and joining it never compete for the same permits.
            options.AddPolicy(Lookup, context => PerMinute(context, Lookup, abuse.JoinPerMinute));
            options.AddPolicy(Identity, context => PerMinute(context, Identity, abuse.IdentityPerMinute));
            // Browser reports (Diagnostic profile only): a meeting tab reports every few seconds.
            options.AddPolicy(Diagnostics, context => PerMinute(context, Diagnostics, BrowserDiagnostics.ReportsPerMinute));
            options.OnRejected = async (context, cancellationToken) =>
            {
                HttpResponse response = context.HttpContext.Response;
                RequestOutcome.Set(context.HttpContext, "rate_limited");
                string policy = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName ?? "global";
                context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger(typeof(RateLimitPolicies)).RateLimited(policy);
                int? seconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter)
                    ? (int)Math.Ceiling(retryAfter.TotalSeconds)
                    : null;
                if (seconds is not null)
                {
                    response.Headers.RetryAfter = seconds.Value.ToString(CultureInfo.InvariantCulture);
                }

                response.StatusCode = StatusCodes.Status429TooManyRequests;
                IProblemDetailsService problems = context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
                await problems.WriteAsync(new ProblemDetailsContext
                {
                    HttpContext = context.HttpContext,
                    ProblemDetails =
                    {
                        Status = StatusCodes.Status429TooManyRequests,
                        Title = "Too many requests",
                        Detail = seconds is null ? "Try again in a moment." : $"Try again in {seconds} seconds.",
                        Type = RateLimitedType,
                    },
                }).ConfigureAwait(false);
            };
        });
        return services;
    }

    public static string ClientKey(HttpContext context) =>
        context?.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static RateLimitPartition<string> PerMinute(HttpContext context, string policy, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter($"{policy}:{ClientKey(context)}", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        });
}

/// <summary>Outcome of checking the creation code.</summary>
public enum CreationCodeResult
{
    /// <summary>No code needed, or the right code.</summary>
    Accepted,

    /// <summary>A code is needed but none was sent (not counted as a wrong attempt).</summary>
    Missing,

    /// <summary>Wrong code; counted against the client.</summary>
    Wrong,

    /// <summary>The client used up its wrong attempts; even the right code is refused for now.</summary>
    LockedOut,
}

/// <summary>The optional code for starting meetings. Compared in constant time; wrong codes are
/// counted per client address and lock that address out for the rest of a 15-minute window.
/// The lockout check, the comparison and the counting are one step (under one lock, microseconds),
/// so simultaneous attempts cannot pass after the last allowed wrong one.</summary>
public sealed class CreationCodeGuard : IDisposable
{
    private readonly byte[]? _expected;
    private readonly PartitionedRateLimiter<string> _failures;
    private readonly Lock _lock = new();

    public CreationCodeGuard(IOptions<MeetyOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        AbuseOptions abuse = options.Value.Abuse;
        string code = abuse.CreationCode.Trim();
        _expected = code.Length == 0 ? null : SHA256.HashData(Encoding.UTF8.GetBytes(code));
        _failures = PartitionedRateLimiter.Create<string, string>(client =>
            RateLimitPartition.GetFixedWindowLimiter(client, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = abuse.FailedCodesPerQuarterHour,
                Window = TimeSpan.FromMinutes(15),
                QueueLimit = 0,
            }));
    }

    public bool Required => _expected is not null;

    /// <summary>Checks the code sent by <paramref name="client"/>.</summary>
    public CreationCodeResult Evaluate(string client, string? code)
    {
        if (_expected is null)
        {
            return CreationCodeResult.Accepted;
        }

        lock (_lock)
        {
            if (_failures.GetStatistics(client)?.CurrentAvailablePermits == 0)
            {
                return CreationCodeResult.LockedOut;
            }

            if (string.IsNullOrWhiteSpace(code))
            {
                return CreationCodeResult.Missing;
            }

            byte[] actual = SHA256.HashData(Encoding.UTF8.GetBytes(code.Trim()));
            if (CryptographicOperations.FixedTimeEquals(actual, _expected))
            {
                return CreationCodeResult.Accepted;
            }

            using RateLimitLease lease = _failures.AttemptAcquire(client);
            return CreationCodeResult.Wrong;
        }
    }

    public void Dispose() => _failures.Dispose();
}
