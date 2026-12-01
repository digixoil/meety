using System.Net;
using Meety.Server.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.IntegrationTests;

/// <summary>Hosts the server in memory with valid settings, a temporary web root holding a
/// stand-in SPA page, and a stub for the LiveKit health endpoint.</summary>
public sealed class MeetyFactory : WebApplicationFactory<Program>
{
    public const string SpaMarker = "<!-- meety-spa-test -->";

    private readonly string _webRoot = Directory.CreateTempSubdirectory("meety-webroot-").FullName;

    /// <summary>Status the stubbed LiveKit health endpoint returns; null simulates an unreachable server.</summary>
    public HttpStatusCode? LiveKitStatus { get; set; } = HttpStatusCode.OK;

    /// <summary>Settings applied on top of the valid defaults (value null removes nothing; use "" to blank).</summary>
    public Dictionary<string, string> Overrides { get; } = [];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        File.WriteAllText(Path.Combine(_webRoot, "index.html"), $"<!doctype html><html><body>{SpaMarker}</body></html>");

        Dictionary<string, string> settings = new()
        {
            ["Meety:PublicBaseUrl"] = "https://meet.example.test",
            ["Meety:LiveKit:PublicUrl"] = "wss://rtc.example.test",
            ["Meety:LiveKit:ApiUrl"] = "http://livekit.invalid:7880",
            ["Meety:LiveKit:ApiKey"] = "test-key",
            ["Meety:LiveKit:ApiSecret"] = "test-secret-0123456789-0123456789-0123",
        };
        foreach ((string key, string value) in Overrides)
        {
            settings[key] = value;
        }

        builder.UseEnvironment("Testing");
        builder.UseWebRoot(_webRoot);
        foreach ((string key, string value) in settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
            services.AddHttpClient(LiveKitHealthCheck.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new StubHandler(() => LiveKitStatus)));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(_webRoot))
        {
            Directory.Delete(_webRoot, recursive: true);
        }
    }

    private sealed class StubHandler(Func<HttpStatusCode?> status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpStatusCode? code = status();
            return code is null
                ? throw new HttpRequestException("simulated: connection refused")
                : Task.FromResult(new HttpResponseMessage(code.Value) { Content = new StringContent("OK") });
        }
    }
}
