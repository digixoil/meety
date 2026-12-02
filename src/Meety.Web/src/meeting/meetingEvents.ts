import type { MeetingSnapshot } from './session';

/** Sound cues for meeting events. */
export type Cue = 'self-joined' | 'self-left' | 'joined' | 'left' | 'connection-lost';

export interface MeetingEvent {
  cue: Cue;
  /** Text for screen readers (polite live region); null when the screen already says it. */
  announcement: string | null;
}

function names(list: string[]): string {
  if (list.length <= 1) return list[0] ?? '';
  return `${list.slice(0, -1).join(', ')} and ${list[list.length - 1]}`;
}

/** What happened between two snapshots, as cues and announcements. Rules:
 * - entering the meeting (first connection or after reconnecting) is one event, never one per
 *   person already there;
 * - others joining or leaving count only while connected before and after, so a reconnect does not
 *   replay the roster; several at once give one cue per kind;
 * - losing the connection, and the meeting ending for any reason, are events of their own. */
export function meetingEvents(
  previous: MeetingSnapshot | null,
  next: MeetingSnapshot,
): MeetingEvent[] {
  const before = previous?.status ?? 'connecting';
  const events: MeetingEvent[] = [];

  if (next.endReason && !previous?.endReason) {
    return [{ cue: 'self-left', announcement: null }];
  }
  if (next.status === 'reconnecting' && before === 'connected') {
    return [{ cue: 'connection-lost', announcement: null }];
  }
  if (next.status === 'connected' && before !== 'connected') {
    const others = next.participants.filter((person) => !person.isLocal).length;
    const company =
      others === 0
        ? 'Nobody else is here yet.'
        : others === 1
          ? '1 other person is here.'
          : `${others} other people are here.`;
    const text = before === 'reconnecting' ? 'Reconnected.' : `You joined the meeting. ${company}`;
    return [{ cue: 'self-joined', announcement: text }];
  }
  if (next.status !== 'connected' || before !== 'connected' || !previous) return events;

  const remote = (snapshot: MeetingSnapshot) =>
    new Map(
      snapshot.participants
        .filter((person) => !person.isLocal)
        .map((person) => [person.id, person.name]),
    );
  const was = remote(previous);
  const now = remote(next);
  const joined = [...now].filter(([id]) => !was.has(id)).map(([, name]) => name);
  const left = [...was].filter(([id]) => !now.has(id)).map(([, name]) => name);
  if (joined.length > 0)
    events.push({ cue: 'joined', announcement: `${names(joined)} joined the meeting.` });
  if (left.length > 0)
    events.push({ cue: 'left', announcement: `${names(left)} left the meeting.` });
  return events;
}
