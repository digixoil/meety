import { participant } from './fakeSession';
import { meetingEvents } from './meetingEvents';
import { initialSnapshot, type MeetingSnapshot } from './session';

const me = participant({ id: 'me', name: 'Alice', isLocal: true });
const bob = participant({ id: 'b', name: 'Bob' });
const carol = participant({ id: 'c', name: 'Carol' });
const dave = participant({ id: 'd', name: 'Dave' });

function snap(change: Partial<MeetingSnapshot>): MeetingSnapshot {
  return { ...initialSnapshot, ...change };
}

const connected = (...people: MeetingSnapshot['participants']) =>
  snap({ status: 'connected', participants: [me, ...people] });

describe('meetingEvents', () => {
  it('entering a meeting is one event, not one per person already there', () => {
    expect(meetingEvents(null, connected(bob, carol))).toEqual([
      { cue: 'self-joined', announcement: 'You joined the meeting. 2 other people are here.' },
    ]);
    expect(meetingEvents(snap({}), connected())[0]?.announcement).toBe(
      'You joined the meeting. Nobody else is here yet.',
    );
    expect(meetingEvents(snap({}), connected(bob))[0]?.announcement).toBe(
      'You joined the meeting. 1 other person is here.',
    );
  });

  it('announces others joining and leaving, several at once as one cue each', () => {
    expect(meetingEvents(connected(bob), connected(bob, carol))).toEqual([
      { cue: 'joined', announcement: 'Carol joined the meeting.' },
    ]);
    expect(meetingEvents(connected(bob), connected(carol, dave))).toEqual([
      { cue: 'joined', announcement: 'Carol and Dave joined the meeting.' },
      { cue: 'left', announcement: 'Bob left the meeting.' },
    ]);
    expect(meetingEvents(connected(bob, carol, dave), connected())[0]?.announcement).toBe(
      'Bob, Carol and Dave left the meeting.',
    );
  });

  it('ignores changes that are not joins or leaves', () => {
    const speaking = participant({ id: 'b', name: 'Bob', isSpeaking: true, microphoneOn: true });
    expect(meetingEvents(connected(bob), connected(speaking))).toEqual([]);
    expect(meetingEvents(connected(bob), { ...connected(bob), cameraOn: true })).toEqual([]);
  });

  it('reports a lost connection, and on return says so without replaying the roster', () => {
    const reconnecting = snap({ status: 'reconnecting', participants: [me] });
    expect(meetingEvents(connected(bob), reconnecting)).toEqual([
      { cue: 'connection-lost', announcement: null },
    ]);
    expect(meetingEvents(reconnecting, connected(bob, carol))).toEqual([
      { cue: 'self-joined', announcement: 'Reconnected.' },
    ]);
  });

  it('the end of the meeting, for any reason, is one leave cue', () => {
    for (const endReason of ['left', 'ended', 'removed', 'connection-lost', 'failed'] as const) {
      expect(meetingEvents(connected(bob), snap({ status: 'disconnected', endReason }))).toEqual([
        { cue: 'self-left', announcement: null },
      ]);
    }
    const ended = snap({ status: 'disconnected', endReason: 'left' });
    expect(meetingEvents(ended, ended)).toEqual([]);
  });
});
