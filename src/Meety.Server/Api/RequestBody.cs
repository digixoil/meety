using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Meety.Server.Api;

/// <summary>Request bodies of the JSON APIs. The API middleware has already enforced the content
/// type and the size limit; these helpers read the body and turn every unreadable one into a
/// ProblemDetails answer, so endpoints never see an exception for a bad body.</summary>
public static class RequestBody
{
    /// <summary>Whether a request carries a body, by the server's view of the protocol: HTTP/1.1
    /// Content-Length or chunked, HTTP/2 and HTTP/3 data frames.</summary>
    public static bool CanHaveBody(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>()?.CanHaveBody
            ?? (context.Request.ContentLength > 0 || context.Request.Headers.TransferEncoding.Count > 0);
    }

    /// <summary>An optional body: no body, an empty body and JSON null all give a null value.
    /// (Read by the endpoint, not declared: a declared optional body would make routing skip the
    /// endpoint for requests without a content type.)</summary>
    public static async Task<(T? Value, ProblemHttpResult? Problem)> ReadOptionalAsync<T>(HttpContext context, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!CanHaveBody(context))
        {
            return (null, null);
        }

        try
        {
            return (await context.Request.ReadFromJsonAsync<T>(cancellationToken).ConfigureAwait(false), null);
        }
        catch (JsonException)
        {
            return (null, InvalidBody());
        }
        catch (BadHttpRequestException exception)
        {
            return (null, BodyRejected(exception));
        }
    }

    /// <summary>A required JSON object: no body or JSON null is an invalid body.</summary>
    public static async Task<(T? Value, ProblemHttpResult? Problem)> ReadRequiredAsync<T>(HttpContext context, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!CanHaveBody(context))
        {
            return (null, InvalidBody());
        }

        (T? value, ProblemHttpResult? problem) = await ReadOptionalAsync<T>(context, cancellationToken).ConfigureAwait(false);
        return problem is not null ? (null, problem) : value is null ? (null, InvalidBody()) : (value, null);
    }

    public static ProblemHttpResult InvalidBody() => TypedResults.Problem(
        statusCode: StatusCodes.Status400BadRequest, title: "Invalid request body");

    /// <summary>The server stopped reading the body: too large (413) or malformed framing (400).</summary>
    private static ProblemHttpResult BodyRejected(BadHttpRequestException exception) => TypedResults.Problem(
        statusCode: exception.StatusCode,
        title: exception.StatusCode == StatusCodes.Status413PayloadTooLarge ? "Request body too large" : "Invalid request body");
}
