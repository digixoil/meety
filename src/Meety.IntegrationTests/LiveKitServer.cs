using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace Meety.IntegrationTests;

/// <summary>A real LiveKit server for contract tests. Uses the server named by
/// MEETY_IT_LIVEKIT_URL (CI service container), otherwise starts the pinned image with
/// Testcontainers on the local Docker. Without Docker the tests are skipped locally and fail in CI.</summary>
public sealed class LiveKitServer : IAsyncLifetime
{
    /// <summary>Keep equal to MEETY_LIVEKIT_IMAGE in deploy/compose (and the CI service image).</summary>
    public const string Image = "livekit/livekit-server:v1.13.11";

    /// <summary>Short timeouts so expiry is observable in tests; same values in the CI service.</summary>
    public const int EmptyTimeoutSeconds = 3;
    public const int DepartureTimeoutSeconds = 2;
    public const int MaxParticipants = 4;

    private IContainer? _container;

    public string ApiUrl { get; private set; } = string.Empty;
    public string ApiKey { get; private set; } = "it-key";
    public string ApiSecret { get; private set; } = "it-secret-0123456789-0123456789-0123456";
    public string? UnavailableReason { get; private set; }

    public static string Config(string key, string secret) => $"""
        port: 7880
        logging:
          level: warn
        keys:
          "{key}": "{secret}"
        room:
          auto_create: false
          empty_timeout: {EmptyTimeoutSeconds}
          departure_timeout: {DepartureTimeoutSeconds}
          max_participants: {MaxParticipants}
        """;

    public async ValueTask InitializeAsync()
    {
        string? external = Environment.GetEnvironmentVariable("MEETY_IT_LIVEKIT_URL");
        if (!string.IsNullOrWhiteSpace(external))
        {
            ApiUrl = external.TrimEnd('/');
            ApiKey = Environment.GetEnvironmentVariable("MEETY_IT_LIVEKIT_API_KEY") ?? ApiKey;
            ApiSecret = Environment.GetEnvironmentVariable("MEETY_IT_LIVEKIT_API_SECRET") ?? ApiSecret;
            await WaitUntilReadyAsync().ConfigureAwait(false);
            return;
        }

        try
        {
            _container = new ContainerBuilder(Image)
                .WithEnvironment("LIVEKIT_CONFIG", Config(ApiKey, ApiSecret))
                .WithPortBinding(7880, assignRandomHostPort: true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(7880).ForPath("/")))
                .Build();
            await _container.StartAsync().ConfigureAwait(false);
            ApiUrl = $"http://{_container.Hostname}:{_container.GetMappedPublicPort(7880)}";
        }
        catch (Exception exception) when (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")) && exception is not OutOfMemoryException)
        {
            UnavailableReason = $"No LiveKit for contract tests: set MEETY_IT_LIVEKIT_URL or start Docker ({exception.GetType().Name}).";
        }
    }

    public void SkipIfUnavailable()
    {
        if (UnavailableReason is not null)
        {
            Assert.Skip(UnavailableReason);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>A CI service container starts in parallel with the test step.</summary>
    private async Task WaitUntilReadyAsync()
    {
        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(2) };
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (true)
        {
            try
            {
                using HttpResponseMessage response = await http.GetAsync(new Uri(ApiUrl + "/")).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (HttpRequestException) when (DateTimeOffset.UtcNow < deadline)
            {
            }
            catch (TaskCanceledException) when (DateTimeOffset.UtcNow < deadline)
            {
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException($"LiveKit at {ApiUrl} not ready within 60 s.");
            }

            await Task.Delay(500).ConfigureAwait(false);
        }
    }
}
