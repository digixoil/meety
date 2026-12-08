using System.Collections.Concurrent;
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

    private readonly ConcurrentDictionary<string, Entry> _participants = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Entry> _rooms = new(StringComparer.Ordinal);

    public bool Enabled { get; } = options.Value.Observability.IsDiagnostic;

    /// <summary>Remembers the trace of a join (its request span).</summary>
    public void RememberParticipant(string participantId, Activity? join) => Remember(_participants, participantId, join);

    /// <summary>Remembers the trace that created a room.</summary>
    public void RememberRoom(string room, Activity? creation) => Remember(_rooms, room, creation);

    public ActivityContext? Participant(string? participantId) => Find(_participants, participantId);

    public ActivityContext? Room(string? room) => Find(_rooms, room);

    private void Remember(ConcurrentDictionary<string, Entry> entries, string key, Activity? activity)
    {
        // An activity nobody records (export off, or sampled out) has no trace to join.
        if (!Enabled || activity is null || !activity.Recorded || string.IsNullOrEmpty(key))
        {
            return;
        }

        if (entries.Count >= Capacity)
        {
            Prune(entries);
        }

        entries[key] = new Entry(activity.Context, time.GetUtcNow());
    }

    private ActivityContext? Find(ConcurrentDictionary<string, Entry> entries, string? key)
    {
        if (!Enabled || string.IsNullOrEmpty(key) || !entries.TryGetValue(key, out Entry entry))
        {
            return null;
        }

        return time.GetUtcNow() - entry.At < Lifetime ? entry.Context : null;
    }

    /// <summary>Drops expired entries, then the oldest quarter if still full. Rare: only when full.</summary>
    private void Prune(ConcurrentDictionary<string, Entry> entries)
    {
        DateTimeOffset now = time.GetUtcNow();
        foreach ((string key, Entry entry) in entries)
        {
            if (now - entry.At >= Lifetime)
            {
                entries.TryRemove(key, out _);
            }
        }

        if (entries.Count >= Capacity)
        {
            foreach (string key in entries.OrderBy(pair => pair.Value.At).Take(Capacity / 4).Select(pair => pair.Key).ToList())
            {
                entries.TryRemove(key, out _);
            }
        }
    }

    private readonly record struct Entry(ActivityContext Context, DateTimeOffset At);
}
