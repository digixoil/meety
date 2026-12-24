using Aspire.Hosting.Dotnet;
using Meety.AppHost;
using Microsoft.Extensions.Configuration;

// Development stack: LiveKit in a container, the server and the Vite dev server as native processes,
// with the Aspire dashboard for their state, logs and telemetry. It reproduces the manual
// development setup (doc/developer-guide.md) and does not replace it: the browser uses Vite on
// 127.0.0.1:5173, Vite forwards the API to the server, and the browser talks to LiveKit directly.
//
// Fixed ports on purpose: browsers reach LiveKit for signaling and media at the numbers LiveKit
// advertises, and the server accepts state-changing API calls only from the origin in
// Meety:PublicBaseUrl. The ports equal the Compose defaults, so this stack and the Compose one do
// not run side by side.
IDistributedApplicationBuilder builder = DistributedApplication.CreateBuilder(args);

DevelopmentCredentials credentials;
string mediaAddress;
LiveKitRoomSettings rooms;
try
{
    credentials = DevelopmentCredentials.Load(builder.AppHostDirectory);
    mediaAddress = MediaAddress.Resolve(builder.Configuration["LiveKit:MediaAddress"]);
    rooms = LiveKitRoomSettings.From(builder.Configuration.GetSection("LiveKit:Room"));
    NodeRuntime.Require(Path.Combine(builder.AppHostDirectory, "..", "Meety.Web"));
}
catch (InvalidOperationException problem)
{
    // A setting to fix, not a crash: one line that says which and how.
    await Console.Error.WriteLineAsync($"Meety development stack not started: {problem.Message}").ConfigureAwait(false);
    return 1;
}

IResourceBuilder<ContainerResource> livekit = builder.AddContainer("livekit", LiveKitDevelopment.Image, LiveKitDevelopment.Tag)
    .WithHttpEndpoint(port: LiveKitDevelopment.HttpPort, targetPort: LiveKitDevelopment.HttpPort, name: "http", isProxied: false)
    .WithHttpHealthCheck("/", endpointName: "http")
    // Media goes straight to the container, published on every interface with equal host and
    // container ports: LiveKit advertises these numbers with the media address.
    .WithContainerRuntimeArgs(LiveKitDevelopment.MediaPortArgs())
    .WithUrlForEndpoint("http", url => url.DisplayLocation = UrlDisplayLocation.DetailsOnly);

IResourceBuilder<DotnetProjectResource> server = builder.AddDotnetProject("server", "../Meety.Server/Meety.Server.csproj")
    .WithEnvironment("Meety__PublicBaseUrl", Web.Origin)
    .WithEnvironment("Meety__LiveKit__PublicUrl", LiveKitDevelopment.PublicUrl)
    .WithEnvironment("Meety__LiveKit__ApiUrl", LiveKitDevelopment.ApiUrl)
    .WithEnvironment("Meety__LiveKit__ApiKey", credentials.ApiKey)
    .WithEnvironment("Meety__LiveKit__ApiSecret", credentials.ApiSecret)
    .WithEnvironment(context =>
    {
        // Scenario settings (launch profiles, user secrets): Server:Meety:X:Y becomes Meety__X__Y.
        foreach ((string key, string? value) in builder.Configuration.GetSection("Server").AsEnumerable(makePathsRelative: true))
        {
            if (value is not null)
            {
                context.EnvironmentVariables[key.Replace(":", "__", StringComparison.Ordinal)] = value;
            }
        }
    })
    .WithHttpHealthCheck("/health/ready")
    .WaitFor(livekit);

// Development is where the server observes the most (doc/observability.md): its Diagnostic profile
// logs its decisions and takes the browsers' reports.
server.WithEnvironment("Meety__Observability__Profile", "Diagnostic");

// LiveKit's own view, when its container can reach the host (Aspire's container tunnel, built with
// Docker buildx): its webhooks go to the server, which records rooms and participants coming and
// going, and an OpenTelemetry Collector forwards its Prometheus metrics to the dashboard.
bool liveKitObserved = ContainerTunnel.IsAvailable(out string? tunnelProblem);
livekit.WithEnvironment("LIVEKIT_CONFIG", LiveKitDevelopment.Config(
    credentials, mediaAddress, rooms, builder.Configuration["LiveKit:LogLevel"] ?? "info", liveKitObserved ? server.GetEndpoint("http") : null));
if (liveKitObserved)
{
    server.WithEnvironment("Meety__Observability__LiveKitWebhooks", "true");
    builder.AddContainer("livekit-metrics", LiveKitDevelopment.CollectorImage, LiveKitDevelopment.CollectorTag)
        .WithArgs("--config=env:COLLECTOR_CONFIG")
        .WithEnvironment("COLLECTOR_CONFIG", LiveKitDevelopment.CollectorConfig)
        .WithOtlpExporter()
        .WithEnvironment(context =>
        {
            // The dashboard's OTLP key, in the header form the collector's configuration takes.
            if (context.EnvironmentVariables.TryGetValue("OTEL_EXPORTER_OTLP_HEADERS", out object? headers) && headers is string text)
            {
                context.EnvironmentVariables["MEETY_OTLP_API_KEY"] = text.Split('=', 2) is [_, string key] ? key : string.Empty;
            }
        })
        .WaitFor(livekit);
}
else
{
    await Console.Error.WriteLineAsync($"LiveKit's webhooks and metrics are not wired: {tunnelProblem}").ConfigureAwait(false);
}

// The server's root answers 404 in development (the web client is on Vite), so its link in the
// dashboard opens a page that exists: the API reference with the integration scenario, otherwise
// the server's version.
bool integration = builder.Configuration.GetValue<bool>("Scenarios:Integration");
server.WithUrlForEndpoint("http", url =>
{
    url.Url = url.Url.TrimEnd('/') + (integration ? "/integration/reference" : "/system/component-identity");
    url.DisplayText = integration ? "API reference" : "Server version";
});

// Scheduled meetings and the integration API, with a signing secret and an API key generated once
// per machine and kept in the AppHost's secret store (stable across restarts, never committed;
// `aspire secret list`). The dashboard shows both under Parameters; the integration API is called
// on the server's port.
if (integration)
{
    // 44 letters and digits are valid base64 of 33 bytes, as the signing secret must be.
    IResourceBuilder<ParameterResource> signingSecret = builder.AddParameter(
        "scheduling-signing-secret", new GenerateParameterDefault { MinLength = 44, Special = false }, secret: true, persist: true);
    IResourceBuilder<ParameterResource> integrationKey = builder.AddParameter(
        "integration-api-key", new GenerateParameterDefault { MinLength = 43, Special = false }, secret: true, persist: true);
    server
        .WithEnvironment("Meety__Scheduling__SigningSecret", signingSecret)
        .WithEnvironment("Meety__Integrations__0__Id", "aspire")
        .WithEnvironment("Meety__Integrations__0__Keys__0", integrationKey)
        .WithEnvironment("Meety__Integration__ReferencePage", "true");
}

builder.AddViteApp("web", "../Meety.Web")
    .WithEndpoint("http", endpoint =>
    {
        endpoint.Port = Web.Port;
        endpoint.TargetPort = Web.Port;
        endpoint.IsProxied = false;
    })
    .WithEnvironment("MEETY_API_URL", server.GetEndpoint("http"))
    .WithHttpHealthCheck("/")
    .WithUrlForEndpoint("http", url =>
    {
        url.Url = Web.Origin;
        url.DisplayText = "Meety";
    })
    .WaitFor(server);

await builder.Build().RunAsync().ConfigureAwait(false);
return 0;
