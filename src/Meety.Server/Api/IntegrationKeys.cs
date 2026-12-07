using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Meety.Server.Hosting;
using Microsoft.Extensions.Options;

namespace Meety.Server.Api;

/// <summary>Outcome of checking an integration request's key.</summary>
public enum IntegrationKeyResult
{
    Accepted,

    /// <summary>Missing or wrong; counted against the client address.</summary>
    Rejected,

    /// <summary>Missing or wrong, and the address used up its budget of failures.</summary>
    Limited,
}

/// <summary>The shared keys of the integration API (<c>Authorization: Bearer &lt;key&gt;</c>).
/// Keys are compared as SHA-256 hashes in constant time, so neither their length nor their content
/// shows in the timing. Failures are counted per address with the creation code's budget; a right
/// key is always accepted, so other clients' mistakes cannot lock out a working application.</summary>
public sealed class IntegrationKeys : IDisposable
{
    private readonly byte[][] _hashes;
    private readonly PartitionedRateLimiter<string> _failures;

    public IntegrationKeys(IOptions<MeetyOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _hashes = [.. options.Value.Integration.EffectiveKeys().Select(key => SHA256.HashData(Encoding.UTF8.GetBytes(key)))];
        int budget = options.Value.Abuse.FailedCodesPerQuarterHour;
        _failures = PartitionedRateLimiter.Create<string, string>(client =>
            RateLimitPartition.GetFixedWindowLimiter(client, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = budget,
                Window = TimeSpan.FromMinutes(15),
                QueueLimit = 0,
            }));
    }

    public bool Enabled => _hashes.Length > 0;

    public int Count => _hashes.Length;

    public IntegrationKeyResult Evaluate(string client, string? authorization)
    {
        if (TryReadBearer(authorization) is { } key)
        {
            byte[] actual = SHA256.HashData(Encoding.UTF8.GetBytes(key));
            bool match = false;
            foreach (byte[] expected in _hashes)
            {
                // Every key is compared, so the timing does not tell which one matched.
                match |= CryptographicOperations.FixedTimeEquals(actual, expected);
            }

            if (match)
            {
                return IntegrationKeyResult.Accepted;
            }
        }

        using RateLimitLease lease = _failures.AttemptAcquire(client);
        return lease.IsAcquired ? IntegrationKeyResult.Rejected : IntegrationKeyResult.Limited;
    }

    private static string? TryReadBearer(string? authorization)
    {
        const string scheme = "Bearer ";
        if (authorization is null || !authorization.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string key = authorization[scheme.Length..].Trim();
        return key.Length is > 0 and <= IntegrationOptions.MaximumKeyLength ? key : null;
    }

    public void Dispose() => _failures.Dispose();
}

/// <summary>Endpoint filter: only requests with a configured key reach the integration operations.</summary>
public sealed class IntegrationKeyFilter(IntegrationKeys keys, ILogger<IntegrationKeyFilter> logger) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        HttpContext http = context.HttpContext;
        switch (keys.Evaluate(RateLimitPolicies.ClientKey(http), http.Request.Headers.Authorization))
        {
            case IntegrationKeyResult.Accepted:
                return await next(context).ConfigureAwait(false);
            case IntegrationKeyResult.Rejected:
                logger.IntegrationKeyRejected();
                http.Response.Headers.WWWAuthenticate = "Bearer";
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status401Unauthorized, title: "API key required",
                    detail: "Send a valid key as Authorization: Bearer <key>.", type: "urn:meety:api-key-invalid");
            default:
                // Not logged: a client that keeps failing would otherwise fill the log.
                http.Response.Headers.RetryAfter = "900";
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status429TooManyRequests, title: "Too many wrong keys",
                    detail: "Too many wrong keys. Try again in 15 minutes.", type: RateLimitPolicies.RateLimitedType);
        }
    }
}
