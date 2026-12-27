using System.Security.Cryptography;
using Meety.Server.Media;

namespace Meety.IntegrationTests;

/// <summary>LiveKit's rooms for integration meetings, in memory, with the behaviour the contract
/// tests show for the real server: a creation for a running room is ignored and returns that room,
/// every creation gets a new <c>sid</c>, deletion and removal of what is missing are no errors.</summary>
public sealed class FakeIntegrationRooms(TimeProvider time) : IIntegrationRooms
{
    private readonly Dictionary<string, Entry> _rooms = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    /// <summary>Simulates LiveKit being down: every call throws.</summary>
    public bool Unavailable { get; set; }

    /// <summary>A deletion of a room for which it answers true fails as if LiveKit did.</summary>
    public Func<string, bool>? FailsToDelete { get; set; }

    /// <summary>Runs before a listing of particular rooms (a room replaced meanwhile).</summary>
    public Action<IReadOnlyList<string>>? BeforeRead { get; set; }

    /// <summary>Runs inside every creation before the room is added (a creation racing another).</summary>
    public Action<LiveKitRoomSpec>? BeforeCreate { get; set; }

    public int Calls => Volatile.Read(ref _calls);

    private int _calls;

    public List<string> Deleted { get; } = [];

    public List<(string Room, string Identity)> Removed { get; } = [];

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

    public IReadOnlyList<LiveKitRoomSpec> Specs
    {
        get
        {
            lock (_lock)
            {
                return [.. _rooms.Values.Select(entry => entry.Spec)];
            }
        }
    }

    /// <summary>Adds a connection to a room as if a client had joined.</summary>
    public void Join(string room, string identity)
    {
        lock (_lock)
        {
            _rooms[room].Participants.Add(new LiveKitParticipant(identity, time.GetUtcNow()));
        }
    }

    /// <summary>Puts a room in place directly (another server's, or one with foreign metadata).</summary>
    public LiveKitRoom Add(LiveKitRoomSpec spec, DateTimeOffset? createdAt = null)
    {
        lock (_lock)
        {
            Entry entry = new(spec, "RM_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(9)).Replace('+', 'a').Replace('/', 'b'), createdAt ?? time.GetUtcNow());
            _rooms[spec.Name] = entry;
            return entry.ToRoom();
        }
    }

    public void Vanish(string room)
    {
        lock (_lock)
        {
            _rooms.Remove(room);
        }
    }

    public Task<LiveKitRoom> CreateAsync(LiveKitRoomSpec spec, CancellationToken cancellationToken)
    {
        Check();
        BeforeCreate?.Invoke(spec);
        lock (_lock)
        {
            return Task.FromResult(_rooms.TryGetValue(spec.Name, out Entry? running) ? running.ToRoom() : Add(spec));
        }
    }

    public Task<IReadOnlyList<LiveKitRoom>> ListRoomsAsync(IReadOnlyList<string> names, CancellationToken cancellationToken)
    {
        Check();
        cancellationToken.ThrowIfCancellationRequested();
        if (names.Count > 0)
        {
            BeforeRead?.Invoke(names);
        }

        lock (_lock)
        {
            IEnumerable<Entry> entries = names.Count == 0 ? _rooms.Values : names.Where(_rooms.ContainsKey).Select(name => _rooms[name]);
            return Task.FromResult<IReadOnlyList<LiveKitRoom>>([.. entries.Select(entry => entry.ToRoom())]);
        }
    }

    public Task<IReadOnlyList<LiveKitParticipant>> ParticipantsAsync(string room, CancellationToken cancellationToken)
    {
        Check();
        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<LiveKitParticipant>>(_rooms.TryGetValue(room, out Entry? entry) ? [.. entry.Participants] : []);
        }
    }

    public Task DeleteAsync(string room, CancellationToken cancellationToken)
    {
        Check();
        cancellationToken.ThrowIfCancellationRequested();
        if (FailsToDelete?.Invoke(room) == true)
        {
            throw new LiveKitUnavailableException("simulated for one room");
        }

        lock (_lock)
        {
            _rooms.Remove(room);
            Deleted.Add(room);
        }

        return Task.CompletedTask;
    }

    public Task RemoveParticipantAsync(string room, string identity, CancellationToken cancellationToken)
    {
        Check();
        lock (_lock)
        {
            Removed.Add((room, identity));
            if (_rooms.TryGetValue(room, out Entry? entry))
            {
                entry.Participants.RemoveAll(participant => participant.Identity == identity);
            }
        }

        return Task.CompletedTask;
    }

    private void Check()
    {
        Interlocked.Increment(ref _calls);
        if (Unavailable)
        {
            throw new LiveKitUnavailableException("simulated");
        }
    }

    private sealed record Entry(LiveKitRoomSpec Spec, string Sid, DateTimeOffset CreatedAt)
    {
        public List<LiveKitParticipant> Participants { get; } = [];

        public LiveKitRoom ToRoom() => new(Spec.Name, Sid, Spec.Metadata, CreatedAt, Participants.Count, Spec.MaxParticipants);
    }
}
