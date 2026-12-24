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

    /// <summary>One pass; the number of meetings ended.</summary>
    public async Task<int> SweepOnceAsync(CancellationToken cancellationToken)
    {
        using IServiceScope scope = scopes.CreateScope();
        IIntegrationRooms rooms = scope.ServiceProvider.GetRequiredService<IIntegrationRooms>();
        try
        {
            DateTimeOffset now = time.GetUtcNow();
            int ended = 0;
            foreach (LiveKitRoom room in await rooms.ListRoomsAsync([], cancellationToken).ConfigureAwait(false))
            {
                if (!MeetingNames.IsMeetingRoom(room.Name))
                {
                    continue;
                }

                bool readable = seal.TryOpen(room.Metadata, out MeetingRecord record);
                DateTimeOffset endsBy = readable ? record.EndsBy : room.CreatedAt.AddMinutes(options.Value.Integration.MaxDurationMinutes);
                if (now < endsBy)
                {
                    continue;
                }

                await rooms.DeleteAsync(room.Name, cancellationToken).ConfigureAwait(false);
                logger.IntegrationMeetingExpired(readable ? "endsBy" : "creation and the server's maximum");
                ended++;
            }

            return ended;
        }
        catch (LiveKitUnavailableException)
        {
            logger.IntegrationSweepUnavailable();
            return 0;
        }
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
