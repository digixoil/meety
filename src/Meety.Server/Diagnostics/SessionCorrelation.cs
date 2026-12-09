using System.Diagnostics;
using Meety.Server.Hosting;
using Microsoft.Extensions.Options;

namespace Meety.Server.Diagnostics;

/// <summary>Diagnostic profile only: remembers the trace of each join and of each room creation, so
/// that what happens later (the participant's browser reports, LiveKit's room and participant
/// events) is recorded in that same trace. A developer opens one join and sees the whole
/// participation: the request, connecting, reconnections, devices, leaving and why.
/// <para>In memory, bounded (<see cref="Capacity"/> per kind, entries dropped after
/// <see cref="Lifetime"/>), never exported. Keys are the participant id the server generated for
/// the join and the LiveKit room name; neither leaves the process through this class.</para></summary>
public sealed class SessionCorrelation(IOptions<MeetyOptions> options, TimeProvider time)
{
    public const int Capacity = 4096;

    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    private readonly Store _participants = new();
    private readonly Store _rooms = new();

    public bool Enabled { get; } = options.Value.Observability.IsDiagnostic;

    /// <summary>Remembers the trace of a join (its request span).</summary>
    public void RememberParticipant(string participantId, Activity? join) => Remember(_participants, participantId, join);

    /// <summary>Remembers the trace that created a room.</summary>
    public void RememberRoom(string room, Activity? creation) => Remember(_rooms, room, creation);

    public ActivityContext? Participant(string? participantId) => Find(_participants, participantId);

    public ActivityContext? Room(string? room) => Find(_rooms, room);

    private void Remember(Store store, string key, Activity? activity)
    {
        // An activity nobody records (export off, or sampled out) has no trace to join.
        if (!Enabled || activity is null || !activity.Recorded || string.IsNullOrEmpty(key))
        {
            return;
        }

        store.Set(key, new Entry(activity.Context, time.GetUtcNow()));
    }

    private ActivityContext? Find(Store store, string? key)
    {
        if (!Enabled || string.IsNullOrEmpty(key) || store.Get(key) is not { } entry)
        {
            return null;
        }

        return time.GetUtcNow() - entry.At < Lifetime ? entry.Context : null;
    }

    private readonly record struct Entry(ActivityContext Context, DateTimeOffset At);

    /// <summary>One lock per store: the capacity holds exactly, also with concurrent joins. Pruning
    /// (expired entries, then the oldest quarter) happens only when full.</summary>
    private sealed class Store
    {
        private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
        private readonly Lock _lock = new();

        public int Count
        {
            get
            {
                lock (_lock)
                {
                    return _entries.Count;
                }
            }
        }

        public Entry? Get(string key)
        {
            lock (_lock)
            {
                return _entries.TryGetValue(key, out Entry entry) ? entry : null;
            }
        }

        public void Set(string key, Entry entry)
        {
            lock (_lock)
            {
                if (_entries.Count >= Capacity && !_entries.ContainsKey(key))
                {
                    foreach (string old in _entries.Where(pair => entry.At - pair.Value.At >= Lifetime).Select(pair => pair.Key).ToList())
                    {
                        _entries.Remove(old);
                    }

                    if (_entries.Count >= Capacity)
                    {
                        foreach (string old in _entries.OrderBy(pair => pair.Value.At).Take(Capacity / 4).Select(pair => pair.Key).ToList())
                        {
                            _entries.Remove(old);
                        }
                    }
                }

                _entries[key] = entry;
            }
        }
    }

    /// <summary>For tests: entries held (participants, rooms).</summary>
    internal (int Participants, int Rooms) Counts => (_participants.Count, _rooms.Count);
}
