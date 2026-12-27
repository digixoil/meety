using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Meety.Server.Hosting;
using Meety.Server.Media;
using Microsoft.Extensions.Options;

namespace Meety.Server.Integrations;

/// <summary>Notifications to integrations about their meetings, built by Meety from LiveKit's
/// webhooks: <c>connection.joined</c>, <c>connection.left</c> and <c>meeting.ended</c>. Hints, best
/// effort: retried in memory for about two minutes, then dropped, and lost on a restart. Each is
/// signed (<see cref="SignatureHeader"/>). An attempt takes one of <see cref="ConcurrentDeliveries"/>
/// slots, and at most <see cref="ConcurrentPerIntegration"/> per integration, only while it sends:
/// a pause before a retry holds none, so a slow or failing integration cannot keep the others
/// waiting. At most <see cref="Capacity"/> notifications wait or are under way. LiveKit's payload is never forwarded, kept or logged: it
/// carries the room's TURN password.</summary>
public sealed class IntegrationNotifications(
    IOptions<MeetyOptions> options, MeetingNames names, MeetingSeal seal, IHttpClientFactory clients, TimeProvider time,
    ILogger<IntegrationNotifications> logger) : BackgroundService
{
    public const string HttpClientName = "meety-notifications";
    public const string SignatureHeader = "Meety-Signature";
    public const int Capacity = 1000;
    public const int ConcurrentDeliveries = 16;
    public const int ConcurrentPerIntegration = 4;

    /// <summary>Pauses between attempts: five attempts within about two minutes.</summary>
    public static readonly IReadOnlyList<TimeSpan> DefaultRetryDelays =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];

    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(10);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly Channel<Pending> _queue = Channel.CreateBounded<Pending>(new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.Wait });
    private readonly SemaphoreSlim _slots = new(ConcurrentDeliveries);
    private readonly SemaphoreSlim _underWay = new(Capacity);
    private readonly Dictionary<string, SemaphoreSlim> _perIntegration = options.Value.Integrations.Where(HasNotifications)
        .GroupBy(client => client.Id, StringComparer.Ordinal)
        .ToDictionary(group => group.Key, _ => new SemaphoreSlim(ConcurrentPerIntegration), StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Task, byte> _running = new();
    private readonly LiveKitEvents.RecentIds _seen = new(time);
    private readonly IntegrationClient[] _receivers = [.. options.Value.Integrations.Where(HasNotifications)];

    /// <summary>For tests: shorter pauses.</summary>
    public IReadOnlyList<TimeSpan> RetryDelays { get; set; } = DefaultRetryDelays;

    public bool Enabled => _receivers.Length > 0;

    public static bool HasNotifications(IntegrationClient client) =>
        client is not null && !client.IsBlank() && !string.IsNullOrWhiteSpace(client.NotificationUrl);

    /// <summary>Turns one LiveKit event into a notification for the meeting's integration, if it has
    /// notifications. Returns at once; delivery happens in the background.</summary>
    internal void Accept(LiveKitEvent received)
    {
        if (!Enabled || received.RoomName is not { } room || !MeetingNames.IsMeetingRoom(room) || string.IsNullOrEmpty(received.RoomSid)
            || !seal.TryOpen(received.RoomMetadata, out MeetingRecord record)
            || !names.Candidates(record.Integration, record.Reference).Contains(room, StringComparer.Ordinal)
            || _receivers.FirstOrDefault(client => string.Equals(client.Id, record.Integration, StringComparison.Ordinal)) is not { } receiver)
        {
            return;
        }

        (string Type, string? Reason)? kind = received.Name switch
        {
            "participant_joined" => ("connection.joined", null),
            "participant_left" => ("connection.left", LeaveReason(received.DisconnectReason)),
            "participant_connection_aborted" => ("connection.left", "lost"),
            "room_finished" => ("meeting.ended", EndReason(received.EndReason)),
            _ => null,
        };
        if (kind is not { } what)
        {
            return;
        }

        ConnectionIdentity identity = default;
        if (what.Type.StartsWith("connection.", StringComparison.Ordinal) && !ConnectionIdentity.TryParse(received.ParticipantId, out identity))
        {
            return;
        }

        // LiveKit retries a delivery it got no answer for: the same event once.
        if (!_seen.FirstTime(received.Id is null ? null : $"{received.Id}\n{what.Type}"))
        {
            return;
        }

        bool connection = what.Type.StartsWith("connection.", StringComparison.Ordinal);
        DateTimeOffset now = time.GetUtcNow();
        NotificationBody body = new(
            NotificationId(received.Id, what.Type), what.Type,
            received.CreatedMs is { } created ? DateTimeOffset.FromUnixTimeMilliseconds(created) : now,
            record.Reference, MeetingNames.Occurrence(received.RoomSid),
            connection ? identity.Participant : null, connection ? identity.Connection : null,
            what.Type == "connection.joined" && received.JoinedMs is { } joined ? DateTimeOffset.FromUnixTimeMilliseconds(joined) : null,
            what.Reason);
        if (!_queue.Writer.TryWrite(new Pending(receiver, what.Type, JsonSerializer.Serialize(body, Json))))
        {
            logger.NotificationQueueFull(what.Type);
        }
    }

    /// <summary>The signature header for a body sent at <paramref name="at"/>: the receiver recomputes
    /// <c>v1</c> as HMAC-SHA256(secret, "<c>t</c>.<c>body</c>") in lower-case hex and accepts <c>t</c>
    /// within five minutes of its own clock.</summary>
    public static string Sign(string secret, string keyId, string body, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(secret);
        long seconds = at.ToUnixTimeSeconds();
        byte[] mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{seconds}.{body}"));
        return $"t={seconds},k={keyId},v1={Convert.ToHexStringLower(mac)}";
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (Pending pending in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                await _underWay.WaitAsync(stoppingToken).ConfigureAwait(false);
                Task delivery = Task.Run(
                    async () =>
                    {
                        try
                        {
                            await DeliverAsync(pending, stoppingToken).ConfigureAwait(false);
                        }
                        finally
                        {
                            _underWay.Release();
                        }
                    },
                    CancellationToken.None);
                _running.TryAdd(delivery, 0);
                _ = delivery.ContinueWith(done => _running.TryRemove(done, out _), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        finally
        {
            // On shutdown every delivery ends at once (its attempt or pause is cancelled): wait for them.
            await Task.WhenAll(_running.Keys).ConfigureAwait(false);
        }
    }

    public override void Dispose()
    {
        _slots.Dispose();
        _underWay.Dispose();
        foreach (SemaphoreSlim slots in _perIntegration.Values)
        {
            slots.Dispose();
        }

        base.Dispose();
    }

    private async Task DeliverAsync(Pending pending, CancellationToken cancellationToken)
    {
        SemaphoreSlim own = _perIntegration[pending.Receiver.Id];
        for (int attempt = 1; ; attempt++)
        {
            bool delivered, final;
            string outcome;
            try
            {
                // The integration's own slot first: waiting for it holds none of the shared ones.
                await own.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await _slots.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        (delivered, final, outcome) = await SendAsync(pending, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        _slots.Release();
                    }
                }
                finally
                {
                    own.Release();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (delivered)
            {
                logger.NotificationDelivered(pending.Type, attempt);
                return;
            }

            if (final || attempt > RetryDelays.Count)
            {
                logger.NotificationDropped(pending.Type, attempt, outcome);
                return;
            }

            try
            {
                await Task.Delay(RetryDelays[attempt - 1], time, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task<(bool Delivered, bool Final, string Outcome)> SendAsync(Pending pending, CancellationToken cancellationToken)
    {
        IntegrationClient receiver = pending.Receiver;
        using HttpRequestMessage request = new(HttpMethod.Post, receiver.NotificationUrl.Trim())
        {
            Content = new StringContent(pending.Body, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation(
            SignatureHeader, Sign(receiver.NotificationSecret.Trim(), receiver.NotificationKeyId.Trim(), pending.Body, time.GetUtcNow()));
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AttemptTimeout);
        try
        {
            HttpClient http = clients.CreateClient(HttpClientName);
            using HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            int status = (int)response.StatusCode;

            // A refusal that another attempt cannot change ends here; 408 and 429 are worth another try.
            return response.IsSuccessStatusCode
                ? (true, false, "delivered")
                : (false, status is >= 400 and < 500 and not 408 and not 429, $"status {status}");
        }
        catch (HttpRequestException)
        {
            return (false, false, "unreachable");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (false, false, "timeout");
        }
    }

    /// <summary>The same LiveKit event gives the same id, so a receiver can drop a repetition.</summary>
    private static string NotificationId(string? eventId, string type) =>
        "n_" + ConnectionIdentity.Base64Url(eventId is null
            ? RandomNumberGenerator.GetBytes(16)
            : SHA256.HashData(Encoding.UTF8.GetBytes($"{eventId}\n{type}")).AsSpan(0, 16));

    private static string LeaveReason(string? reason) => reason?.ToUpperInvariant() switch
    {
        "CLIENT_INITIATED" => "left",
        "PARTICIPANT_REMOVED" => "removed",
        "DUPLICATE_IDENTITY" => "replaced",
        "ROOM_DELETED" or "ROOM_CLOSED" or "SERVER_SHUTDOWN" => "ended",
        "CONNECTION_TIMEOUT" or "SIGNAL_CLOSE" or "MEDIA_FAILURE" or "STATE_MISMATCH" or "JOIN_FAILURE" => "lost",
        _ => "unknown",
    };

    private static string EndReason(string? reason) => reason?.ToUpperInvariant() switch
    {
        "ROOM_END_API_DELETE" => "deleted",
        "ROOM_END_IDLE_TIMEOUT" => "idle",
        "ROOM_END_SERVER_SHUTDOWN" => "shutdown",
        _ => "unknown",
    };

    private sealed record Pending(IntegrationClient Receiver, string Type, string Body);

    private sealed record NotificationBody(
        string Id, string Type, DateTimeOffset OccurredAt, string Meeting, string Occurrence, string? Participant, string? Connection,
        DateTimeOffset? JoinedAt, string? Reason);
}
