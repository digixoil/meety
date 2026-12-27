using Meety.Server.Hosting;
using Meety.Server.Media;
using Microsoft.Extensions.Options;

namespace Meety.Server.Integrations;

/// <summary>Ends integration meetings at their latest end: at start and every minute, it looks at
/// LiveKit's rooms in the integration form (<c>i_…</c>) only and deletes those past <c>endsBy</c>.
/// A room whose metadata cannot be read ends at its creation time plus the operator's maximum.
/// The state is LiveKit's alone, so every server can sweep and a restart loses nothing. It runs
/// while the integration API is on.</summary>
public sealed class IntegrationMeetingSweep(
    IServiceScopeFactory scopes, Api.IntegrationKeys keys, MeetingSeal seal, IOptions<MeetyOptions> options, TimeProvider time,
    ILogger<IntegrationMeetingSweep> logger)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>After so many failed deletions in a row the pass stops: LiveKit is likely failing for
    /// every room, and the next pass tries again.</summary>
    public const int FailuresInARow = 3;

    /// <summary>One pass. A failed listing ends nothing. A room that cannot be deleted does not
    /// stop the others; each overdue room is read again first, so a replaced occurrence or a
    /// longer deadline is respected and nothing is deleted on a failed read.</summary>
    public async Task<SweepResult> SweepOnceAsync(CancellationToken cancellationToken)
    {
        using IServiceScope scope = scopes.CreateScope();
        IIntegrationRooms rooms = scope.ServiceProvider.GetRequiredService<IIntegrationRooms>();
        IReadOnlyList<LiveKitRoom> listed;
        try
        {
            listed = await rooms.ListRoomsAsync([], cancellationToken).ConfigureAwait(false);
        }
        catch (LiveKitUnavailableException)
        {
            logger.IntegrationSweepUnavailable();
            return SweepResult.NotListed;
        }

        int attempted = 0, ended = 0, failed = 0, inARow = 0;
        TimeSpan oldest = TimeSpan.Zero;
        foreach (LiveKitRoom snapshot in listed)
        {
            if (!MeetingNames.IsMeetingRoom(snapshot.Name) || Overdue(snapshot) is not { } found)
            {
                continue;
            }

            attempted++;
            oldest = found.By > oldest ? found.By : oldest;
            try
            {
                // Read again: the snapshot may be old, and LiveKit deletes by name only.
                LiveKitRoom? room = (await rooms.ListRoomsAsync([snapshot.Name], cancellationToken).ConfigureAwait(false))
                    .FirstOrDefault(found => string.Equals(found.Name, snapshot.Name, StringComparison.Ordinal));
                if (room is null || Overdue(room) is not { } overdue)
                {
                    inARow = 0;
                    continue;
                }

                await rooms.DeleteAsync(room.Name, cancellationToken).ConfigureAwait(false);
                logger.IntegrationMeetingExpired(overdue.Readable ? "endsBy" : "creation and the server's maximum");
                ended++;
                inARow = 0;
            }
            catch (LiveKitUnavailableException)
            {
                failed++;
                inARow++;
                logger.IntegrationMeetingNotEnded();
                if (inARow >= FailuresInARow)
                {
                    logger.IntegrationSweepStopped(FailuresInARow);
                    break;
                }
            }
        }

        SweepResult result = new(true, attempted, ended, failed, oldest);
        if (attempted > 0)
        {
            logger.IntegrationSweepDone(attempted, ended, failed, (long)oldest.TotalSeconds);
        }

        return result;
    }

    /// <summary>How long the room is past its latest end, or null when it is not.</summary>
    private (TimeSpan By, bool Readable)? Overdue(LiveKitRoom room)
    {
        bool readable = seal.TryOpen(room.Metadata, out MeetingRecord record);
        DateTimeOffset endsBy = readable ? record.EndsBy : room.CreatedAt.AddMinutes(options.Value.Integration.MaxDurationMinutes);
        TimeSpan by = time.GetUtcNow() - endsBy;
        return by >= TimeSpan.Zero ? (by, readable) : null;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!keys.Enabled)
        {
            return;
        }

        using PeriodicTimer timer = new(Interval, time);
        do
        {
            try
            {
                await SweepOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A defect must not stop the host (which a failing background service does): try again next time.
                logger.IntegrationSweepFailed(exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}

/// <summary>What one pass did. <paramref name="Listed"/>: LiveKit listed its rooms;
/// <paramref name="OldestOverdue"/>: how long past its end the most overdue room found was.</summary>
public sealed record SweepResult(bool Listed, int Attempted, int Ended, int Failed, TimeSpan OldestOverdue)
{
    public static readonly SweepResult NotListed = new(false, 0, 0, 0, TimeSpan.Zero);
}
