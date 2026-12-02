using Meety.Server.Hosting;
using Microsoft.Extensions.Options;

namespace Meety.Server.Api;

/// <summary>Protections for every <c>/api</c> request:
/// responses are never cached (they carry names and tokens), and state-changing requests must come
/// from the application's own origin and send JSON bodies only (cross-site request forgery
/// protection on top of SameSite: HTML forms cannot send JSON).</summary>
public sealed class ApiProtectionMiddleware(RequestDelegate next, IOptions<MeetyOptions> options, IProblemDetailsService problemDetails, ILogger<ApiProtectionMiddleware> logger)
{
    private readonly string _publicOrigin = new Uri(options.Value.PublicBaseUrl).GetLeftPart(UriPartial.Authority);

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.Request.Path.StartsWithSegments("/api"))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        context.Response.OnStarting(() =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        });

        if (IsStateChanging(context.Request.Method) && !IsSameOrigin(context.Request))
        {
            logger.CrossOriginRequestRejected(context.Request.Method);
            // The configured origin is public information; the request's own origin is not echoed.
            await RejectAsync(
                context,
                StatusCodes.Status403Forbidden,
                "Cross-origin request rejected",
                $"Changes are accepted only from {_publicOrigin}. Open Meety at that address.",
                "urn:meety:wrong-origin").ConfigureAwait(false);
            return;
        }

        if (HasBody(context.Request) && !IsJson(context.Request.ContentType))
        {
            await RejectAsync(context, StatusCodes.Status415UnsupportedMediaType, "Request body must be JSON").ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    }

    private Task RejectAsync(HttpContext context, int status, string title, string? detail = null, string? type = null)
    {
        context.Response.StatusCode = status;
        return problemDetails.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = { Status = status, Title = title, Detail = detail, Type = type },
        }).AsTask();
    }

    private static bool HasBody(HttpRequest request) =>
        request.ContentLength > 0 || (request.ContentLength is null && request.Headers.TransferEncoding.Count > 0);

    private static bool IsJson(string? contentType) =>
        contentType is not null
        && Microsoft.Net.Http.Headers.MediaTypeHeaderValue.TryParse(contentType, out var mediaType)
        && (mediaType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || mediaType.MediaType.Value?.EndsWith("+json", StringComparison.OrdinalIgnoreCase) == true);

    internal static bool IsStateChanging(string method) =>
        !(HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method));

    /// <summary>Origin must equal the configured public origin. Without Origin (some same-origin
    /// requests), the browser's Sec-Fetch-Site must say same-origin. Neither header: rejected.</summary>
    private bool IsSameOrigin(HttpRequest request)
    {
        string? origin = request.Headers.Origin;
        if (!string.IsNullOrEmpty(origin))
        {
            return string.Equals(origin.TrimEnd('/'), _publicOrigin, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(request.Headers["Sec-Fetch-Site"], "same-origin", StringComparison.OrdinalIgnoreCase);
    }
}
