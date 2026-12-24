using Meety.Server.Api;
using Meety.Server.Conferences;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Meety.Server.Identity;
using Meety.Server.Integrations;
using Meety.Server.Media;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Options;

if (HealthProbe.IsRequested(args))
{
    return await HealthProbe.RunAsync().ConfigureAwait(false);
}

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Settings: bound and validated once; the host refuses to start with a clear message. Everything
// below reads this one validated snapshot (no live reload).
builder.Services.AddSingleton<IValidateOptions<MeetyOptions>, MeetyOptionsValidator>();
builder.Services.AddOptions<MeetyOptions>()
    .Bind(builder.Configuration.GetSection(MeetyOptions.SectionName))
    .ValidateOnStart();

// Data Protection protects the display-name cookie; the key ring must survive container recreation.
builder.Services.AddDataProtection().SetApplicationName("Meety");
builder.Services.AddOptions<KeyManagementOptions>().Configure<IOptions<MeetyOptions>, ILoggerFactory>((keys, meety, loggers) =>
{
    if (!string.IsNullOrWhiteSpace(meety.Value.DataProtection.KeysPath))
    {
        keys.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(meety.Value.DataProtection.KeysPath), loggers);
    }
});

// Forwarded headers are trusted only from configured proxy networks (plus loopback). The chain is
// walked from the right for as long as each hop is a trusted proxy, so the visitor's address is
// found behind several proxies (an edge proxy in front of a cluster's ingress controller); the
// first untrusted address is the client, and anything a visitor adds to the left of it is ignored.
// Trust only networks that hold nothing but those proxies, and keep the app's port reachable only
// through them: anything else inside a trusted network can claim any client address.
builder.Services.AddOptions<ForwardedHeadersOptions>().Configure<IOptions<MeetyOptions>>((forwarded, meety) =>
{
    forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    forwarded.ForwardLimit = null;
    foreach (string network in meety.Value.Proxy.TrustedNetworks)
    {
        forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    }
});

builder.Services.AddProblemDetails();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<VisitorIdentity>();
builder.Services.AddSingleton<LiveKitAccessTokens>();
builder.Services.AddSingleton<CreationCodeGuard>();
builder.Services.AddSingleton(_ => new RoomCreationGate());
builder.Services.AddTransient<RoomCreationCoordinator>();
builder.Services.AddSingleton(_ => new UpstreamAdmission());
builder.Services.AddSingleton(_ => new StatusAdmission());
builder.Services.AddSingleton<TestMeeting>();
builder.Services.AddSingleton<ScheduledMeetings>();
builder.Services.AddTransient<ParticipantAdmission>(); // like the room client it asks
builder.Services.AddSingleton<LaunchLinks>();
builder.Services.AddSingleton<IntegrationKeys>();
builder.Services.AddSingleton<MeetingNames>();
builder.Services.AddSingleton<MeetingSeal>();
builder.Services.AddSingleton<ParticipantHandles>();
builder.Services.AddTransient<IntegrationMeetings>(); // like the room client it asks
builder.Services.AddSingleton<AdmissionSeal>();
builder.Services.AddTransient<IntegrationAdmissions>();
builder.Services.AddSingleton<IntegrationMeetingSweep>();
builder.Services.AddHostedService(services => services.GetRequiredService<IntegrationMeetingSweep>());
builder.Services.AddSingleton<IntegrationNotifications>();
builder.Services.AddHostedService(services => services.GetRequiredService<IntegrationNotifications>());
builder.Services.AddHttpClient(IntegrationNotifications.HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan) // each attempt has its own
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton<SessionCorrelation>();
builder.Services.AddSingleton<BrowserReportCapability>();
builder.Services.AddSingleton<LiveKitEvents>();
builder.Services.AddIntegrationOpenApi();
builder.Services.AddMeetyRateLimits();
builder.AddMeetyTelemetry();

// LiveKit is a private service: no redirects are followed (an answer from elsewhere is a failure)
// and answers are size-bounded.
builder.Services.AddHttpClient<ILiveKitRooms, LiveKitRoomClient>(LiveKitRoomClient.HttpClientName, client =>
    {
        client.Timeout = TimeSpan.FromSeconds(5);
        client.MaxResponseContentBufferSize = LiveKitRoomClient.MaxResponseBytes;
    })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
// Integration meetings use the same client (same name, so the same settings) through their own interface.
builder.Services.AddHttpClient<IIntegrationRooms, LiveKitRoomClient>(LiveKitRoomClient.HttpClientName);
builder.Services.AddHttpClient(LiveKitHealthCheck.HttpClientName, client =>
    {
        client.Timeout = TimeSpan.FromSeconds(3);
        client.MaxResponseContentBufferSize = LiveKitRoomClient.MaxResponseBytes;
    })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton<LiveKitHealthCheck>();
builder.Services.AddHealthChecks()
    .AddCheck<LiveKitHealthCheck>("livekit", tags: [DiagnosticsEndpoints.ReadyTag]);

WebApplication app = builder.Build();

app.Logger.Starting(ComponentIdentity.Current);

// Validates now, before anything uses the settings (the same check ValidateOnStart runs). Refused
// settings end the process with a defined exit code and one log line naming the settings (never
// their values), instead of an unhandled exception that aborts the runtime.
MeetyOptions settings;
try
{
    settings = app.Services.GetRequiredService<IOptions<MeetyOptions>>().Value;
}
catch (OptionsValidationException refused)
{
    string failures = string.Join(" ", refused.Failures);
    app.Logger.SettingsRefused(failures);
    await app.DisposeAsync().ConfigureAwait(false); // flushes the console logger
    return StartupExitCodes.SettingsRefused;
}

if (TestMeeting.Normalize(settings.TestMeeting.Key).Length > 0)
{
    app.Logger.TestMeetingEnabled();
}

ScheduledMeetings scheduledMeetings = app.Services.GetRequiredService<ScheduledMeetings>();
if (scheduledMeetings.Enabled)
{
    app.Logger.SchedulingEnabled();
}

IntegrationKeys integrationKeys = app.Services.GetRequiredService<IntegrationKeys>();
if (integrationKeys.Enabled)
{
    app.Logger.IntegrationEnabled(integrationKeys.Count);
}

if (settings.Observability.IsDiagnostic)
{
    app.Logger.DiagnosticProfile();
}

if (settings.Observability.LiveKitWebhooks)
{
    app.Logger.LiveKitWebhooksEnabled(LiveKitWebhook.Path);
}

app.UseForwardedHeaders();
app.UseRequestCompletionLog(); // outside the exception handler: sees its final status
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseMeetySecurityHeaders(settings.LiveKit.PublicUrl, settings.PublicBaseUrl);
app.UseIntegrationReferencePolicy(integrationKeys, settings.Integration.ReferencePage);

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
RouteGroupBuilder api = app.MapGroup("/api").AddEndpointFilter<RequestOutcomeFilter>();
api.MapIdentityEndpoints().MapConferenceEndpoints().MapAdmissionJoin();
if (settings.Observability.IsDiagnostic)
{
    api.MapBrowserDiagnostics();
}

if (settings.Observability.LiveKitWebhooks)
{
    app.MapLiveKitWebhook();
}

app.MapIntegrationEndpoints(integrationKeys);
app.MapIntegrationReference(integrationKeys, settings.Integration.ReferencePage);

// Unknown API, integration, health and system paths answer with ProblemDetails 404, never with the SPA page.
foreach (string prefix in (string[])["/api", IntegrationEndpoints.Prefix, "/health", "/system"])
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
