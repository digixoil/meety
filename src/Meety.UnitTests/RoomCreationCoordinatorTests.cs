using System.Diagnostics;
using Meety.Server.Conferences;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Meety.Server.Media;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Meety.UnitTests;

/// <summary>Room creation: cap, bounded turns, and creations whose answer was lost.</summary>
public sealed class RoomCreationCoordinatorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static RoomCreationCoordinator Coordinator(ScriptedRooms rooms, RoomCreationGate gate, int cap = 10, MeetyMetrics? metrics = null) =>
        new(rooms, gate, Options.Create(new MeetyOptions { Abuse = new AbuseOptions { MaxActiveRooms = cap } }),
            metrics ?? MetricsProbe.Unobserved, NullLogger<RoomCreationCoordinator>.Instance);

    /// <summary>Contention shows in the trace: the wait for the turn is its own span, with how many
    /// waited, and the creation says how many meetings were active against the cap.</summary>
    [Fact]
    public async Task Contention_IsVisible_InTheTraceAndTheWaitingGauge()
    {
        List<Activity> spans = [];
        using ActivityListener listener = new()
        {
            ShouldListenTo = source => source.Name == MeetyMetrics.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = span =>
            {
                lock (spans)
                {
                    spans.Add(span);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        using RoomCreationGate gate = new();
        using MetricsProbe probe = new(gate: gate);
        ScriptedRooms rooms = new();
        IDisposable held = (await gate.EnterAsync(Ct))!;

        Task<RoomCreation> waiting = Coordinator(rooms, gate, cap: 5, metrics: probe.Metrics).CreateAsync("contended-room", onlyIfMissing: false, Ct);
        while (gate.Waiting == 0)
        {
            await Task.Delay(5, Ct);
        }

        probe.Observe();
        held.Dispose();
        Assert.Equal(RoomCreation.Created, await waiting);

        Assert.Contains(probe.Measurements, measurement => measurement.Instrument == "meety.room.creation.waiting" && measurement.Value == 1);
        Activity create;
        lock (spans)
        {
            create = Assert.Single(spans, span => span.OperationName == "meety.room.create" && span.TagObjects.Any(tag => tag.Key == "meety.rooms.cap" && Equals(tag.Value, 5)));
            Activity turn = Assert.Single(spans, span => span.OperationName == "meety.room.creation.turn" && span.ParentSpanId == create.SpanId);
            Assert.Equal("entered", turn.GetTagItem("meety.outcome"));
        }

        Assert.Equal(0, create.GetTagItem("meety.rooms.active"));
    }

    [Fact]
    public async Task Gate_RefusesAtOnce_WhenEnoughStartsWaitAlready()
    {
        using RoomCreationGate gate = new(TimeSpan.FromSeconds(30), maxWaiting: 1);
        IDisposable held = (await gate.EnterAsync(Ct))!;
        Task<IDisposable?> waiting = gate.EnterAsync(Ct);

        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        IDisposable? refused = await gate.EnterAsync(Ct);
        clock.Stop();

        Assert.Null(refused);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
        held.Dispose();
        using IDisposable? next = await waiting;
        Assert.NotNull(next);
    }

    [Theory]
    [InlineData(LiveKitFailure.Unreachable)]
    [InlineData(LiveKitFailure.InvalidResponse)]
    [InlineData(LiveKitFailure.ServerError)]
    public async Task LostAnswer_RoomFound_CountsAsCreated_WithoutCreatingAgain(LiveKitFailure failure)
    {
        ScriptedRooms rooms = new() { CreateFailure = failure, CommitDespiteFailure = true };
        using RoomCreationGate gate = new();

        Assert.Equal(RoomCreation.Created, await Coordinator(rooms, gate).CreateAsync("r", onlyIfMissing: false, Ct));
        Assert.Equal(1, rooms.Creates);
    }

    [Fact]
    public async Task LostAnswer_RoomNotFound_Fails_WithoutCreatingAgain()
    {
        ScriptedRooms rooms = new() { CreateFailure = LiveKitFailure.Unreachable };
        using RoomCreationGate gate = new();

        await Assert.ThrowsAsync<LiveKitUnavailableException>(() => Coordinator(rooms, gate).CreateAsync("r", onlyIfMissing: false, Ct));
        Assert.Equal(1, rooms.Creates);
        Assert.Equal(1, rooms.Lookups);
    }

    [Fact]
    public async Task Refusal_Fails_WithoutLookingAgain()
    {
        ScriptedRooms rooms = new() { CreateFailure = LiveKitFailure.Refused };
        using RoomCreationGate gate = new();

        await Assert.ThrowsAsync<LiveKitUnavailableException>(() => Coordinator(rooms, gate).CreateAsync("r", onlyIfMissing: false, Ct));
        Assert.Equal(0, rooms.Lookups);
    }

    [Fact]
    public async Task CountFailure_IsNeverRoomToSpare()
    {
        ScriptedRooms rooms = new() { CountFails = true };
        using RoomCreationGate gate = new();

        await Assert.ThrowsAsync<LiveKitUnavailableException>(() => Coordinator(rooms, gate).CreateAsync("r", onlyIfMissing: false, Ct));
        Assert.Equal(0, rooms.Creates);
    }

    [Fact]
    public async Task TurnNotComing_IsBusy_AndCreatesNothing()
    {
        ScriptedRooms rooms = new();
        using RoomCreationGate gate = new(TimeSpan.FromMilliseconds(50));
        using IDisposable? held = await gate.EnterAsync(Ct);

        Assert.Equal(RoomCreation.Busy, await Coordinator(rooms, gate).CreateAsync("r", onlyIfMissing: false, Ct));
        Assert.Equal(0, rooms.Creates);
    }

    [Fact]
    public async Task CanceledWhileWaiting_LeavesTheTurnFree()
    {
        ScriptedRooms rooms = new();
        using RoomCreationGate gate = new();
        IDisposable? held = await gate.EnterAsync(Ct);
        using CancellationTokenSource cancel = new();

        Task<RoomCreation> waiting = Coordinator(rooms, gate).CreateAsync("r", onlyIfMissing: false, cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        held!.Dispose();

        Assert.Equal(RoomCreation.Created, await Coordinator(rooms, gate).CreateAsync("r2", onlyIfMissing: false, Ct));
    }

    [Fact]
    public async Task FailureInsideTheTurn_ReleasesIt()
    {
        ScriptedRooms rooms = new() { CountFails = true };
        using RoomCreationGate gate = new(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAsync<LiveKitUnavailableException>(() => Coordinator(rooms, gate).CreateAsync("r", onlyIfMissing: false, Ct));
        rooms.CountFails = false;

        Assert.Equal(RoomCreation.Created, await Coordinator(rooms, gate).CreateAsync("r", onlyIfMissing: false, Ct));
    }

    [Fact]
    public async Task OnlyIfMissing_ExistingRoom_CreatesNothing()
    {
        ScriptedRooms rooms = new();
        rooms.Existing.Add("r");
        using RoomCreationGate gate = new();

        Assert.Equal(RoomCreation.AlreadyExists, await Coordinator(rooms, gate).CreateAsync("r", onlyIfMissing: true, Ct));
        Assert.Equal(0, rooms.Creates);
    }

    [Fact]
    public async Task AtTheCap_CreatesNothing()
    {
        ScriptedRooms rooms = new();
        rooms.Existing.Add("a");
        using RoomCreationGate gate = new();

        Assert.Equal(RoomCreation.CapacityReached, await Coordinator(rooms, gate, cap: 1).CreateAsync("r", onlyIfMissing: false, Ct));
        Assert.Equal(0, rooms.Creates);
    }

    [Fact]
    public async Task NoLongerAllowed_WhenTheTurnComes_CreatesNothing()
    {
        ScriptedRooms rooms = new();
        using RoomCreationGate gate = new();

        Assert.Equal(RoomCreation.NotAllowed, await Coordinator(rooms, gate).CreateAsync("s", onlyIfMissing: true, Ct, stillAllowed: () => false));
        Assert.Equal(0, rooms.Creates);
    }

    [Fact]
    public async Task NoLongerAllowed_ButCreatedMeanwhile_JoinsTheExistingRoom()
    {
        ScriptedRooms rooms = new();
        rooms.Existing.Add("s");
        using RoomCreationGate gate = new();
        bool asked = false;

        Assert.Equal(RoomCreation.AlreadyExists, await Coordinator(rooms, gate).CreateAsync("s", onlyIfMissing: true, Ct, stillAllowed: () => asked = true));
        Assert.False(asked);
    }

    [Fact]
    public async Task StillAllowed_IsAskedInsideTheTurn_AfterWaiting()
    {
        ScriptedRooms rooms = new();
        using RoomCreationGate gate = new();
        IDisposable held = (await gate.EnterAsync(Ct))!;
        bool allowed = true;
        Task<RoomCreation> waiting = Coordinator(rooms, gate).CreateAsync("s", onlyIfMissing: true, Ct, stillAllowed: () => allowed);

        allowed = false; // the end passes while the start waits for its turn
        held.Dispose();

        Assert.Equal(RoomCreation.NotAllowed, await waiting);
        Assert.Equal(0, rooms.Creates);
    }

    [Fact]
    public async Task StillAllowed_IsAskedAgainAfterCounting_RightBeforeCreating()
    {
        bool allowed = true;
        ScriptedRooms rooms = new() { OnCount = () => allowed = false }; // the end passes while LiveKit counts
        using RoomCreationGate gate = new();

        Assert.Equal(RoomCreation.NotAllowed, await Coordinator(rooms, gate).CreateAsync("s", onlyIfMissing: true, Ct, stillAllowed: () => allowed));
        Assert.Equal(0, rooms.Creates);
    }

    [Fact]
    public async Task Metrics_RecordEachOutcome_WithBoundedTagsOnly()
    {
        using MetricsProbe probe = new();
        using RoomCreationGate gate = new(TimeSpan.FromMilliseconds(50));

        Assert.Equal(RoomCreation.Created, await Coordinator(new ScriptedRooms(), gate, metrics: probe.Metrics).CreateAsync("r_secret", onlyIfMissing: false, Ct));
        Assert.Equal(RoomCreation.CapacityReached, await Coordinator(new ScriptedRooms { Existing = { "a" } }, gate, cap: 1, metrics: probe.Metrics).CreateAsync("r_secret", onlyIfMissing: false, Ct));
        await Assert.ThrowsAsync<LiveKitUnavailableException>(() =>
            Coordinator(new ScriptedRooms { CountFails = true }, gate, metrics: probe.Metrics).CreateAsync("r_secret", onlyIfMissing: false, Ct));
        using (IDisposable? held = await gate.EnterAsync(Ct))
        {
            Assert.Equal(RoomCreation.Busy, await Coordinator(new ScriptedRooms(), gate, metrics: probe.Metrics).CreateAsync("r_secret", onlyIfMissing: false, Ct));
        }

        Assert.Equal(
            ["meety.outcome=created", "meety.outcome=capacity_reached", "meety.outcome=media_unavailable", "meety.outcome=busy"],
            probe.Tags("meety.room.creations"));
        Assert.Equal(
            ["meety.outcome=entered", "meety.outcome=entered", "meety.outcome=entered", "meety.outcome=busy"],
            probe.Tags("meety.room.creation.turn.wait"));
        Assert.DoesNotContain(probe.Measurements, measurement => measurement.Tags.Contains("secret", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Metrics_CountLostAnswers_ByWhetherTheRoomExists(bool committed)
    {
        using MetricsProbe probe = new();
        using RoomCreationGate gate = new();
        ScriptedRooms rooms = new() { CreateFailure = LiveKitFailure.ServerError, CommitDespiteFailure = committed };

        try
        {
            await Coordinator(rooms, gate, metrics: probe.Metrics).CreateAsync("r", onlyIfMissing: false, Ct);
        }
        catch (LiveKitUnavailableException) when (!committed)
        {
        }

        Assert.Equal([$"meety.room.found={committed}"], probe.Tags("meety.room.creation.lost_answers"));
        Assert.Equal([committed ? "meety.outcome=created" : "meety.outcome=media_unavailable"], probe.Tags("meety.room.creations"));
    }

    private sealed class ScriptedRooms : ILiveKitRooms
    {
        public Action? OnCount { get; init; }

        public HashSet<string> Existing { get; } = [];

        public LiveKitFailure? CreateFailure { get; init; }

        /// <summary>The creation takes effect although its answer fails.</summary>
        public bool CommitDespiteFailure { get; init; }

        public bool CountFails { get; set; }

        public int Creates { get; private set; }

        public int Lookups { get; private set; }

        public Task CreateRoomAsync(string name, CancellationToken cancellationToken)
        {
            Creates++;
            if (CreateFailure is { } failure)
            {
                if (CommitDespiteFailure)
                {
                    Existing.Add(name);
                }

                throw new LiveKitUnavailableException(failure, "simulated");
            }

            Existing.Add(name);
            return Task.CompletedTask;
        }

        public Task<bool> RoomExistsAsync(string name, CancellationToken cancellationToken)
        {
            Lookups++;
            return Task.FromResult(Existing.Contains(name));
        }

        public Task<RoomOccupancy?> GetOccupancyAsync(string name, CancellationToken cancellationToken) =>
            Task.FromResult(Existing.Contains(name) ? new RoomOccupancy(0, 0) : null);

        public Task<int> CountRoomsAsync(CancellationToken cancellationToken)
        {
            OnCount?.Invoke();
            return CountFails ? throw new LiveKitUnavailableException(LiveKitFailure.Unreachable, "simulated") : Task.FromResult(Existing.Count);
        }
    }
}
