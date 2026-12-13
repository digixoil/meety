namespace Meety.Server.Hosting;

/// <summary>Response headers for every response: no third-party origins, no referrer, media
/// permissions limited to this origin (consent is still asked by the browser per use).</summary>
public static class SecurityHeaders
{
    /// <summary>Builds the Content-Security-Policy. <paramref name="liveKitPublicUrl"/> is the
    /// only extra origin: browsers open the signaling WebSocket there.</summary>
    public static string BuildContentSecurityPolicy(string liveKitPublicUrl)
    {
        string connect = "'self'";
        if (Uri.TryCreate(liveKitPublicUrl, UriKind.Absolute, out Uri? liveKit))
        {
            string origin = liveKit.GetLeftPart(UriPartial.Authority);
            string httpOrigin = (liveKit.Scheme == Uri.UriSchemeWss ? "https://" : "http://") + liveKit.Authority;
            // The LiveKit client uses the WebSocket origin and its HTTP(S) twin (region/validation requests).
            connect = $"'self' {origin} {httpOrigin}";
        }

        return string.Join("; ",
            "default-src 'self'",
            "script-src 'self'",
            "style-src 'self' 'unsafe-inline'",
            "img-src 'self' data: blob:",
            "media-src 'self' blob:",
            "font-src 'self'",
            $"connect-src {connect}",
            "worker-src 'self' blob:",
            "object-src 'none'",
            "base-uri 'none'",
            "form-action 'self'",
            "frame-ancestors 'none'");
    }

    /// <summary>HSTS value when the public origin is HTTPS (one year; this host only, no preload).</summary>
    public const string StrictTransportSecurity = "max-age=31536000";

    public static IApplicationBuilder UseMeetySecurityHeaders(this IApplicationBuilder app, string liveKitPublicUrl, string publicBaseUrl)
    {
        string csp = BuildContentSecurityPolicy(liveKitPublicUrl);
        // Browsers only honour HSTS over HTTPS; the app sits behind a TLS-terminating proxy, so the
        // public origin decides, not the request scheme.
        bool https = publicBaseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        return app.Use(async (context, next) =>
        {
            IHeaderDictionary headers = context.Response.Headers;
            headers.ContentSecurityPolicy = csp;
            headers["Referrer-Policy"] = "no-referrer";
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Permissions-Policy"] = "camera=(self), microphone=(self), display-capture=(self), screen-wake-lock=(self), geolocation=(), payment=(), usb=()";
            headers["Cross-Origin-Opener-Policy"] = "same-origin";
            if (https)
            {
                headers.StrictTransportSecurity = StrictTransportSecurity;
            }
            await next(context).ConfigureAwait(false);
        });
    }
}
