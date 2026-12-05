using Meety.Server.Api;
using Meety.Server.Conferences;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Meety.Server.Identity;
using Meety.Server.Media;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Options;

if (HealthProbe.IsRequested(args))
{
    return await HealthProbe.RunAsync().ConfigureAwait(false);
}

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Settings: bound, validated at startup; the host refuses to start with a clear message.
builder.Services.AddSingleton<IValidateOptions<MeetyOptions>, MeetyOptionsValidator>();
builder.Services.AddOptions<MeetyOptions>()
    .Bind(builder.Configuration.GetSection(MeetyOptions.SectionName))
    .ValidateOnStart();
MeetyOptions settings = builder.Configuration.GetSection(MeetyOptions.SectionName).Get<MeetyOptions>() ?? new MeetyOptions();

// Data Protection protects the display-name cookie; the key ring must survive container recreation.
IDataProtectionBuilder dataProtection = builder.Services.AddDataProtection().SetApplicationName("Meety");
if (!string.IsNullOrWhiteSpace(settings.DataProtection.KeysPath))
{
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(settings.DataProtection.KeysPath));
}

// Forwarded headers are trusted only from configured proxy networks (plus loopback). The chain is
// walked from the right for as long as each hop is a trusted proxy, so the visitor's address is
// found behind several proxies (an edge proxy in front of a cluster's ingress controller); the
// first untrusted address is the client, and anything a visitor adds to the left of it is ignored.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = null;
    foreach (string network in settings.Proxy.TrustedNetworks)
    {
        if (System.Net.IPNetwork.TryParse(network, out System.Net.IPNetwork parsed))
        {
            options.KnownIPNetworks.Add(parsed);
        }
    }
});

builder.Services.AddProblemDetails();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<VisitorIdentity>();
builder.Services.AddSingleton<LiveKitAccessTokens>();
builder.Services.AddSingleton<CreationCodeGuard>();
builder.Services.AddSingleton<RoomCreationGate>();
builder.Services.AddSingleton<TestMeeting>();
builder.Services.AddMeetyRateLimits(settings.Abuse);
builder.Services.AddHttpClient<ILiveKitRooms, LiveKitRoomClient>(LiveKitRoomClient.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(5));
builder.Services.AddHttpClient(LiveKitHealthCheck.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(3));
builder.Services.AddHealthChecks()
    .AddCheck<LiveKitHealthCheck>("livekit", tags: [DiagnosticsEndpoints.ReadyTag]);

WebApplication app = builder.Build();

app.Logger.Starting(ComponentIdentity.Current);
if (TestMeeting.Normalize(settings.TestMeeting.Key).Length > 0)
{
    app.Logger.TestMeetingEnabled();
}

app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseMeetySecurityHeaders(settings.LiveKit.PublicUrl, settings.PublicBaseUrl);

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context =>
    {
        // Vite emits content-hashed files under /assets: cache them forever; everything else revalidates.
        context.Context.Response.Headers.CacheControl = context.Context.Request.Path.StartsWithSegments("/assets")
            ? "public, max-age=31536000, immutable"
            : "no-cache";
    },
});

app.UseMiddleware<ApiProtectionMiddleware>();
app.UseRateLimiter();

app.MapDiagnosticsEndpoints();
app.MapGroup("/api")
    .MapIdentityEndpoints()
    .MapConferenceEndpoints();

// Unknown API, health and system paths answer with ProblemDetails 404, never with the SPA page.
foreach (string prefix in (string[])["/api", "/health", "/system"])
{
    app.Map(prefix + "/{**rest}", () => Results.Problem(statusCode: StatusCodes.Status404NotFound));
}

// Client-side routes (/conference/{key}, ...) are served by the SPA.
app.MapFallbackToFile("index.html", new StaticFileOptions
{
    ContentTypeProvider = new FileExtensionContentTypeProvider(),
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache",
});

await app.RunAsync().ConfigureAwait(false);
return 0;

/// <summary>Entry point; public for WebApplicationFactory in integration tests.</summary>
public partial class Program;
