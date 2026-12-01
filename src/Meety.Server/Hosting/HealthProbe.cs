namespace Meety.Server.Hosting;

/// <summary>Container health probe: <c>dotnet Meety.Server.dll --probe</c> calls the local liveness
/// endpoint and exits 0 (healthy) or 1. The chiseled runtime image has no shell or curl.</summary>
public static class HealthProbe
{
    public const string Argument = "--probe";

    public static bool IsRequested(string[] args) => args.Length > 0 && args[0] == Argument;

    public static async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        string port = (Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS") ?? "8080")
            .Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? "8080";
        using HttpClient client = new() { Timeout = TimeSpan.FromSeconds(3) };
        try
        {
            using HttpResponseMessage response = await client
                .GetAsync(new Uri($"http://127.0.0.1:{port}/health/live"), cancellationToken)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (HttpRequestException)
        {
            return 1;
        }
        catch (TaskCanceledException)
        {
            return 1;
        }
    }
}
