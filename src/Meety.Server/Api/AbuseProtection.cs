using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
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
    public const string RateLimitedType = "urn:meety:rate-limited";

    public static IServiceCollection AddMeetyRateLimits(this IServiceCollection services, AbuseOptions abuse)
    {
        ArgumentNullException.ThrowIfNull(abuse);
        return services.AddRateLimiter(options =>
        {
            options.AddPolicy(Create, context => PerMinute(context, Create, abuse.CreatePerMinute));
            options.AddPolicy(Join, context => PerMinute(context, Join, abuse.JoinPerMinute));
            // Looking a meeting up reaches LiveKit too; same budget as joining, counted separately
            // so opening a link and joining it never compete for the same permits.
            options.AddPolicy(Lookup, context => PerMinute(context, Lookup, abuse.JoinPerMinute));
            options.AddPolicy(Identity, context => PerMinute(context, Identity, abuse.IdentityPerMinute));
            options.OnRejected = async (context, cancellationToken) =>
            {
                HttpResponse response = context.HttpContext.Response;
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

/// <summary>The optional code for starting meetings. Compared in constant time; wrong codes are
/// counted per client address and lock that address out for the rest of a 15-minute window.</summary>
public sealed class CreationCodeGuard : IDisposable
{
    private readonly byte[]? _expected;
    private readonly PartitionedRateLimiter<string> _failures;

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

    /// <summary>True when this client used up its wrong attempts for the current window.</summary>
    public bool IsLockedOut(string client) => _failures.GetStatistics(client)?.CurrentAvailablePermits == 0;

    /// <summary>Checks a code; a wrong code counts against the client.</summary>
    public bool Check(string client, string? code)
    {
        if (_expected is null)
        {
            return true;
        }

        byte[] actual = SHA256.HashData(Encoding.UTF8.GetBytes((code ?? string.Empty).Trim()));
        if (CryptographicOperations.FixedTimeEquals(actual, _expected))
        {
            return true;
        }

        using RateLimitLease lease = _failures.AttemptAcquire(client);
        return false;
    }

    public void Dispose() => _failures.Dispose();
}
