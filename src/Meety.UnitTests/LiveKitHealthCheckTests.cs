using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Meety.Server.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Meety.UnitTests;

/// <summary>Readiness under concurrency: probes, the cache and the gauge read one consistent result,
/// and changes are logged once each.</summary>
public sealed class LiveKitHealthCheckTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ConcurrentProbesAndGaugeReads_SeeConsistentResults_AndLogEachChangeOnce()
    {
        using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory meters = services.GetRequiredService<IMeterFactory>();
        IOptions<MeetyOptions> options = Options.Create(new MeetyOptions
        {
            LiveKit = new LiveKitOptions { ApiUrl = "http://livekit:7880", ApiKey = "key", ApiSecret = new string('s', 40) },
        });
        SteppingTime time = new();
        Flipping handler = new();
        Changes logger = new();
        using LiveKitHealthCheck check = new(new Factory(handler), new LiveKitAccessTokens(options, TimeProvider.System), options, time, meters, logger);

        ConcurrentBag<int> gauge = [];
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (ReferenceEquals(instrument.Meter.Scope, meters) && instrument.Name == "meety.livekit.ready")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<int>((_, value, _, _) => gauge.Add(value));
        listener.Start();

        using CancellationTokenSource done = new();
        Task reader = Task.Run(async () =>
        {
            while (!done.IsCancellationRequested)
            {
                listener.RecordObservableInstruments();
                await Task.Yield();
            }
        }, Ct);
        HealthCheckResult[][] results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            List<HealthCheckResult> seen = [];
            for (int i = 0; i < 200; i++)
            {
                time.Step(TimeSpan.FromSeconds(1)); // the cache expires every few probes
                seen.Add(await check.CheckHealthAsync(new HealthCheckContext(), Ct));
            }

            return seen.ToArray();
        }, Ct)));
        await done.CancelAsync();
        await reader;

        // Each result is whole: its status and its description belong together.
        Assert.All(results.SelectMany(r => r), result => Assert.Equal(
            result.Status == HealthStatus.Healthy ? "LiveKit room API answers" : "LiveKit rejected the credentials", result.Description));
        Assert.All(gauge, value => Assert.InRange(value, 0, 1));
        Assert.Contains(0, gauge);
        Assert.Contains(1, gauge);

        // Logged on change only: ready and not ready alternate, one log per real probe at most.
        Assert.InRange(logger.Events.Count, 2, handler.Calls);
        for (int i = 1; i < logger.Events.Count; i++)
        {
            Assert.NotEqual(logger.Events[i - 1], logger.Events[i]);
        }
    }

    /// <summary>LiveKit accepts, then refuses, then accepts the credentials, one answer each.</summary>
    private sealed class Flipping : HttpMessageHandler
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int call = Interlocked.Increment(ref _calls);
            await Task.Yield();
            return new HttpResponseMessage(call % 2 == 0 ? HttpStatusCode.Unauthorized : HttpStatusCode.OK);
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class SteppingTime : TimeProvider
    {
        private long _ticks = DateTimeOffset.UtcNow.UtcTicks;

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

        public void Step(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
    }

    private sealed class Changes : ILogger<LiveKitHealthCheck>
    {
        private readonly Lock _lock = new();

        public List<int> Events { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_lock)
            {
                Events.Add(eventId.Id);
            }
        }
    }
}
