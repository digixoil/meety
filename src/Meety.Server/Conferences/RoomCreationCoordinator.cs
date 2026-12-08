using System.Diagnostics;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Meety.Server.Media;
using Microsoft.Extensions.Options;

namespace Meety.Server.Conferences;

/// <summary>Result of an attempt to create a room.</summary>
public enum RoomCreation
{
    /// <summary>The room was created (or its lost creation confirmed).</summary>
    Created,

    /// <summary>Only when missing was asked: the room existed already; nothing was created.</summary>
    AlreadyExists,

    /// <summary>The active-meeting cap is reached; nothing was created.</summary>
    CapacityReached,

    /// <summary>Other starts are waiting too long for their turn; nothing was created.</summary>
    Busy,

    /// <summary>The start was no longer allowed when its turn came (a scheduled meeting's end
    /// passed while it waited); nothing was created.</summary>
    NotAllowed,
}

/// <summary>One turn at a time for counting and creating rooms. Waiting is bounded twice: a start
/// that does not get its turn within <see cref="TurnTimeout"/> is refused as busy, and so is one
/// that finds <see cref="DefaultMaxWaiting"/> starts already waiting. Waiting starts hold their
/// conference request permit (<see cref="Api.UpstreamAdmission"/>), so this keeps slow creations
/// from taking the permits that lookups and joins of running meetings need.</summary>
public sealed class RoomCreationGate(TimeSpan? turnTimeout = null, int maxWaiting = RoomCreationGate.DefaultMaxWaiting) : IDisposable
{
    /// <summary>A quarter of the default conference request bound: a turn normally takes
    /// milliseconds, so more waiters would only wait out their timeout.</summary>
    public const int DefaultMaxWaiting = 16;

    /// <summary>Longest wait for a turn. One turn takes at most two LiveKit calls (count and
    /// create, 5 s timeout each) plus a check when the creation's answer was unclear.</summary>
    public static readonly TimeSpan TurnTimeout = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private readonly TimeSpan _turnTimeout = turnTimeout ?? TurnTimeout;
    private int _waiting;

    /// <summary>The turn, or null when too many starts wait already or it did not come within
    /// <see cref="TurnTimeout"/>.</summary>
    public async Task<IDisposable?> EnterAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref _waiting) > maxWaiting)
        {
            Interlocked.Decrement(ref _waiting);
            return null;
        }

        try
        {
            return await _semaphore.WaitAsync(_turnTimeout, cancellationToken).ConfigureAwait(false) ? new Turn(_semaphore) : null;
        }
        finally
        {
            Interlocked.Decrement(ref _waiting);
        }
    }

    public void Dispose() => _semaphore.Dispose();

    private sealed class Turn(SemaphoreSlim semaphore) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                semaphore.Release();
            }
        }
    }
}

/// <summary>The only way rooms are created: new meetings and the test meeting go through here, so
/// the active-meeting cap applies the same way to both.
/// <para>Counting and creating are one turn, so simultaneous starts cannot pass the cap together.
/// The cap is exact for this instance while LiveKit's answers arrive; rooms created elsewhere are
/// counted but not serialized. A creation whose answer is lost (timeout, broken connection,
/// unusable body) may still have happened: the room is looked up once, and if it is not found the
/// start fails. Such a room, if it appears later, is empty and LiveKit removes it after its
/// empty timeout; until then it counts against the cap. A failed start is never retried with a new
/// key.</para></summary>
public sealed class RoomCreationCoordinator(ILiveKitRooms rooms, RoomCreationGate gate, IOptions<MeetyOptions> options, MeetyMetrics metrics, ILogger<RoomCreationCoordinator> logger)
{
    /// <summary>Creates <paramref name="room"/> unless the cap is reached. With
    /// <paramref name="onlyIfMissing"/> nothing is counted or created when the room exists by the
    /// time this request's turn comes (simultaneous joins of the test meeting).
    /// <paramref name="stillAllowed"/>, when given, is asked inside the turn before counting and
    /// again after the count's answer, right before creating: a start that waited (for its turn or
    /// for LiveKit) past its moment creates nothing.
    /// Throws <see cref="LiveKitUnavailableException"/> when LiveKit cannot answer.</summary>
    public async Task<RoomCreation> CreateAsync(string room, bool onlyIfMissing, CancellationToken cancellationToken, Func<bool>? stillAllowed = null)
    {
        // One span for the whole creation (the turn wait shows as the gap before its LiveKit calls);
        // its only tag is the outcome, never the room name.
        using Activity? activity = MeetyMetrics.Activities.StartActivity("meety.room.create");
        try
        {
            RoomCreation outcome = await CreateInTurnAsync(room, onlyIfMissing, stillAllowed, cancellationToken).ConfigureAwait(false);
            metrics.RoomCreation(outcome);
            activity?.SetTag("meety.outcome", MeetyMetrics.OutcomeName(outcome));
            return outcome;
        }
        catch (LiveKitUnavailableException)
        {
            metrics.RoomCreationFailed();
            activity?.SetTag("meety.outcome", "media_unavailable").SetStatus(ActivityStatusCode.Error);
            throw;
        }
    }

    private async Task<RoomCreation> CreateInTurnAsync(string room, bool onlyIfMissing, Func<bool>? stillAllowed, CancellationToken cancellationToken)
    {
        int cap = options.Value.Abuse.MaxActiveRooms;
        IDisposable? turn = null;
        if (cap > 0 || onlyIfMissing)
        {
            long waitStarted = Stopwatch.GetTimestamp();
            turn = await gate.EnterAsync(cancellationToken).ConfigureAwait(false);
            metrics.TurnWait(Stopwatch.GetElapsedTime(waitStarted), entered: turn is not null);
            if (turn is null)
            {
                logger.RoomCreationBusy();
                return RoomCreation.Busy;
            }
        }

        using (turn)
        {
            if (onlyIfMissing && await rooms.RoomExistsAsync(room, cancellationToken).ConfigureAwait(false))
            {
                return RoomCreation.AlreadyExists;
            }

            if (stillAllowed is not null && !stillAllowed())
            {
                return RoomCreation.NotAllowed;
            }

            if (cap > 0 && await rooms.CountRoomsAsync(cancellationToken).ConfigureAwait(false) >= cap)
            {
                logger.ActiveRoomCapReached(cap);
                return RoomCreation.CapacityReached;
            }

            // Counting awaited LiveKit: ask again as close to the creation as possible.
            if (stillAllowed is not null && !stillAllowed())
            {
                return RoomCreation.NotAllowed;
            }

            try
            {
                await rooms.CreateRoomAsync(room, cancellationToken).ConfigureAwait(false);
            }
            catch (LiveKitUnavailableException exception) when (exception.Failure != LiveKitFailure.Refused)
            {
                // The room may exist although the answer was lost: look once, never create again.
                bool found = await rooms.RoomExistsAsync(room, cancellationToken).ConfigureAwait(false);
                metrics.LostCreationAnswer(found);
                if (!found)
                {
                    throw;
                }

                logger.RoomCreationConfirmed();
            }

            return RoomCreation.Created;
        }
    }
}
