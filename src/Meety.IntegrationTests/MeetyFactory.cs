using System.Net;
using Meety.Server.Diagnostics;
using Meety.Server.Media;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Meety.IntegrationTests;

/// <summary>Hosts the server in memory with valid settings, a temporary web root holding a
/// stand-in SPA page, and a stub for the LiveKit health endpoint.</summary>
public sealed class MeetyFactory : WebApplicationFactory<Program>
{
    public const string SpaMarker = "<!-- meety-spa-test -->";
    public const string PublicOrigin = "https://meet.example.test";
    public const string LiveKitPublicUrl = "wss://rtc.example.test";
    public const string LiveKitApiSecret = "test-secret-0123456789-0123456789-0123";

    private readonly string _webRoot = Directory.CreateTempSubdirectory("meety-webroot-").FullName;

    /// <summary>Status the stubbed LiveKit health endpoint returns; null simulates an unreachable server.</summary>
    public HttpStatusCode? LiveKitStatus { get; set; } = HttpStatusCode.OK;

    /// <summary>Every log record the application writes (all levels).</summary>
    public CapturingLoggerProvider Logs { get; } = new();

    /// <summary>The server's clock: real time until a test moves it.</summary>
    public MovableTime Time { get; } = new();

    /// <summary>In-memory stand-in for the LiveKit room API.</summary>
    public FakeRooms Rooms { get; } = new();

    /// <summary>In-memory stand-in for the rooms of integration meetings.</summary>
    public FakeIntegrationRooms IntegrationRooms => _integrationRooms ??= new FakeIntegrationRooms(Time);

    private FakeIntegrationRooms? _integrationRooms;

    /// <summary>Address of the direct peer (the nearest proxy), as the server sees the connection.
    /// Null: the test server leaves it unset.</summary>
    public string? PeerAddress { get; set; }

    /// <summary>Status questions allowed at the same time (the server's bound by default).</summary>
    public int StatusPermits { get; set; } = Meety.Server.Api.StatusAdmission.DefaultPermits;

    /// <summary>Conference requests allowed at the same time (the server's bound by default).</summary>
    public int UpstreamPermits { get; set; } = Meety.Server.Api.UpstreamAdmission.DefaultPermits;

    /// <summary>The whole server-side budget of one conference request (the server's by default).</summary>
    public TimeSpan? OperationBudget { get; set; }

    /// <summary>Starts allowed to wait for a creation turn (the server's bound by default).</summary>
    public int CreationWaiters { get; set; } = Meety.Server.Conferences.RoomCreationGate.DefaultMaxWaiting;

    /// <summary>Use the real LiveKit room client (against the configured, unreachable address)
    /// instead of <see cref="Rooms"/>.</summary>
    public bool RealRoomClient { get; set; }

    /// <summary>Requests the stubbed LiveKit health endpoint received.</summary>
    public List<HttpRequestMessage> HealthRequests { get; } = [];

    /// <summary>Services added after the factory's own (for example telemetry exporters).</summary>
    public Action<IServiceCollection>? ExtraServices { get; set; }

    /// <summary>Settings applied on top of the valid defaults (value null removes nothing; use "" to blank).</summary>
    public Dictionary<string, string> Overrides { get; } = [];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        File.WriteAllText(Path.Combine(_webRoot, "index.html"), $"<!doctype html><html><body>{SpaMarker}</body></html>");

        Dictionary<string, string> settings = new()
        {
            ["Meety:PublicBaseUrl"] = PublicOrigin,
            ["Meety:LiveKit:PublicUrl"] = LiveKitPublicUrl,
            ["Meety:LiveKit:ApiUrl"] = "http://livekit.invalid:7880",
            ["Meety:LiveKit:ApiKey"] = "test-key",
            ["Meety:LiveKit:ApiSecret"] = LiveKitApiSecret,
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

        builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(Logs));
        builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient(LiveKitHealthCheck.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new StubHandler(() => LiveKitStatus, HealthRequests));
            if (!RealRoomClient)
            {
                services.AddSingleton<ILiveKitRooms>(Rooms);
                services.AddSingleton<IIntegrationRooms>(IntegrationRooms);
            }

            services.AddSingleton<TimeProvider>(Time);
            services.AddSingleton(_ => new Meety.Server.Api.UpstreamAdmission(UpstreamPermits, OperationBudget));
            services.AddSingleton(_ => new Meety.Server.Api.StatusAdmission(StatusPermits, OperationBudget));
            services.AddSingleton(_ => new Meety.Server.Conferences.RoomCreationGate(maxWaiting: CreationWaiters));
            services.AddSingleton<IStartupFilter>(new PeerAddressFilter(() => PeerAddress));
            ExtraServices?.Invoke(services);
        });
    }

    /// <summary>A browser-like client: HTTPS base address (secure cookies flow), the application's
    /// Origin on every request, cookies kept between requests.</summary>
    public HttpClient CreateBrowserClient(string? origin = PublicOrigin)
    {
        HttpClient client = CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true });
        if (origin is not null)
        {
            client.DefaultRequestHeaders.Add("Origin", origin);
        }

        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(_webRoot))
        {
            Directory.Delete(_webRoot, recursive: true);
        }
    }

    /// <summary>Sets the connection's remote address before any application middleware runs,
    /// as a real server would from the TCP connection.</summary>
    private sealed class PeerAddressFilter(Func<string?> peer) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (peer() is { } address)
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse(address);
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }

    private sealed class StubHandler(Func<HttpStatusCode?> status, List<HttpRequestMessage> requests) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (requests)
            {
                requests.Add(request);
            }

            HttpStatusCode? code = status();
            return code is null
                ? throw new HttpRequestException("simulated: connection refused")
                : Task.FromResult(new HttpResponseMessage(code.Value) { Content = new StringContent("OK") });
        }
    }
}

/// <summary>A clock that starts at the real time and moves only when a test says so.</summary>
public sealed class MovableTime : TimeProvider
{
    private long _ticks = DateTimeOffset.UtcNow.UtcTicks;

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

    public void Set(DateTimeOffset value) => Interlocked.Exchange(ref _ticks, value.UtcTicks);

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
}

/// <summary>Rooms kept in memory; <see cref="Unavailable"/> simulates LiveKit being down.</summary>
public sealed class FakeRooms : ILiveKitRooms
{
    private readonly HashSet<string> _rooms = [];
    private readonly Lock _lock = new();

    public bool Unavailable { get; set; }

    /// <summary>Participants reported for every room, and the room limit (0: none).</summary>
    public int Participants { get; set; }

    public int MaxParticipants { get; set; }

    /// <summary>Identities that are in a room now, whichever it is.</summary>
    public HashSet<string> Inside { get; } = new(StringComparer.Ordinal);

    /// <summary>How often somebody asked who is in a room.</summary>
    public int ParticipantQuestions { get; private set; }

    public async Task<bool> HasParticipantAsync(string room, string identity, CancellationToken cancellationToken)
    {
        Check();
        ParticipantQuestions++;
        await Task.Delay(CallDelay, cancellationToken).ConfigureAwait(false);
        return Contains(room) && Inside.Contains(identity);
    }

    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    /// <summary>When set, counts wait for it to complete (a slow LiveKit, held by the test).</summary>
    public TaskCompletionSource? HoldCount { get; set; }

    /// <summary>Counts currently waiting on <see cref="HoldCount"/>.</summary>
    public int CountsWaiting => Volatile.Read(ref _countsWaiting);

    private int _countsWaiting;

    /// <summary>When set, every call throws it (an unexpected defect, not an outage).</summary>
    public Exception? Defect { get; set; }

    /// <summary>Delay before every LiveKit answer that observes the request's token (a slow LiveKit).</summary>
    public TimeSpan CallDelay { get; set; }

    public async Task CreateRoomAsync(string name, CancellationToken cancellationToken)
    {
        Check();
        if (CallDelay > TimeSpan.Zero)
        {
            await Task.Delay(CallDelay, cancellationToken).ConfigureAwait(false);
        }

        lock (_lock)
        {
            _rooms.Add(name);
        }
    }

    /// <summary>Runs before every lookup (exists or occupancy): a slow LiveKit, held by the test.</summary>
    public Func<Task>? BeforeLookup { get; set; }

    public async Task<bool> RoomExistsAsync(string name, CancellationToken cancellationToken)
    {
        Check();
        if (CallDelay > TimeSpan.Zero)
        {
            await Task.Delay(CallDelay, cancellationToken).ConfigureAwait(false);
        }

        if (BeforeLookup is { } before)
        {
            await before().ConfigureAwait(false);
        }

        return Contains(name);
    }

    public async Task<RoomOccupancy?> GetOccupancyAsync(string name, CancellationToken cancellationToken)
    {
        Check();
        if (CallDelay > TimeSpan.Zero)
        {
            await Task.Delay(CallDelay, cancellationToken).ConfigureAwait(false);
        }

        if (BeforeLookup is { } before)
        {
            await before().ConfigureAwait(false);
        }

        return Contains(name) ? new RoomOccupancy(Participants, MaxParticipants) : null;
    }

    /// <summary>Delay before a count is answered: widens the window between counting and creating.</summary>
    public TimeSpan CountDelay { get; set; }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _rooms.Count;
            }
        }
    }

    public async Task<int> CountRoomsAsync(CancellationToken cancellationToken)
    {
        Check();
        if (CallDelay > TimeSpan.Zero)
        {
            await Task.Delay(CallDelay, cancellationToken).ConfigureAwait(false);
        }

        int count = Count;
        if (HoldCount is { } hold)
        {
            Interlocked.Increment(ref _countsWaiting);
            try
            {
                await hold.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _countsWaiting);
            }
        }

        if (CountDelay > TimeSpan.Zero)
        {
            await Task.Delay(CountDelay, cancellationToken).ConfigureAwait(false);
        }

        return count;
    }

    public bool Contains(string name)
    {
        lock (_lock)
        {
            return _rooms.Contains(name);
        }
    }

    /// <summary>The rooms that exist now.</summary>
    public IReadOnlyList<string> Names
    {
        get
        {
            lock (_lock)
            {
                return [.. _rooms];
            }
        }
    }

    public void Remove(string name)
    {
        lock (_lock)
        {
            _rooms.Remove(name);
        }
    }

    private void Check()
    {
        Interlocked.Increment(ref _calls);
        if (Defect is { } defect)
        {
            throw defect;
        }

        if (Unavailable)
        {
            throw new LiveKitUnavailableException("simulated");
        }
    }
}
