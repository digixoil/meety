using System.Diagnostics;
using Meety.Server.Hosting;

namespace Meety.Server.Diagnostics;

/// <summary>One completion log per request to the server's own endpoints (API, integration API,
/// system), named by route template, in place of ASP.NET Core's request logs. Those print the raw
/// path, and with it invitation keys and scheduled links, so they are kept below Information in
/// <see cref="Telemetry.AddMeetyTelemetry"/>. Static files, the web app's pages and health probes are
/// not logged: they are frequent and say nothing about Meety's behaviour.</summary>
public static class RequestLogging
{
    public const string Category = "Meety.Server.Requests";

    public static IApplicationBuilder UseRequestCompletionLog(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        ILogger logger = app.ApplicationServices.GetRequiredService<ILoggerFactory>().CreateLogger(Category);
        return app.Use(async (context, next) =>
        {
            long started = Stopwatch.GetTimestamp();
            bool failed = false;
            try
            {
                await next(context).ConfigureAwait(false);
            }
            catch
            {
                failed = true;
                throw;
            }
            finally
            {
                if (logger.IsEnabled(LogLevel.Information) && Route(context) is { } route)
                {
                    int status = failed && !context.Response.HasStarted ? StatusCodes.Status500InternalServerError : context.Response.StatusCode;
                    logger.RequestCompleted(
                        context.Request.Method,
                        route,
                        status,
                        Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                        Activity.Current?.TraceId.ToHexString() ?? context.TraceIdentifier);
                }
            }
        });
    }

    /// <summary>Probe traffic, which stays out of traces and request logs.</summary>
    public static bool IsProbe(PathString path) => path.StartsWithSegments("/health");

    /// <summary>The matched route template of one of the server's own endpoints; null for static files,
    /// the web app's pages (the fallback route) and probes.</summary>
    private static string? Route(HttpContext context) =>
        !IsProbe(context.Request.Path)
        && context.GetEndpoint() is RouteEndpoint endpoint
        && endpoint.RoutePattern.RawText is { } template
        && template.StartsWith('/')
            ? template
            : null;
}
