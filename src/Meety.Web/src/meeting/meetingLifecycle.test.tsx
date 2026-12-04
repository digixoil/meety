import { act, render, screen } from '@testing-library/react';
import { StrictMode } from 'react';

const fake = vi.hoisted(() => {
  type Handler = (...args: unknown[]) => void;
  class FakeRoom {
    static count = 0;
    state = 'disconnected';
    canPlaybackAudio = true;
    remoteParticipants = new Map();
    localParticipant = {
      identity: 'me',
      name: 'Me',
      isSpeaking: false,
      trackPublications: new Map(),
    };
    private handlers = new Map<string, Handler[]>();
    constructor() {
      FakeRoom.count++;
    }
    on(event: string, handler: Handler) {
      this.handlers.set(event, [...(this.handlers.get(event) ?? []), handler]);
      return this;
    }
    emit(event: string, ...args: unknown[]) {
      for (const handler of this.handlers.get(event) ?? []) handler(...args);
    }
    connect = vi.fn(async () => {
      await Promise.resolve();
      this.state = 'connected';
      this.emit('connectionStateChanged');
    });
    disconnect = vi.fn(async () => {
      await Promise.resolve();
      this.state = 'disconnected';
      this.emit('disconnected', 'CLIENT_INITIATED');
    });
  }
  return { FakeRoom };
});
vi.mock('livekit-client', async (importOriginal) => ({
  ...(await importOriginal<typeof import('livekit-client')>()),
  Room: fake.FakeRoom,
}));
const { LiveKitMeetingSession } = await import('./livekitSession');
const { MeetingView } = await import('./MeetingView');

// React StrictMode (development builds) runs effect cleanup and setup twice on mount. The meeting
// must still connect once and stay connected (it used to show "You left the meeting").
it('reaches the meeting under StrictMode with the real session', async () => {
  const session = new LiveKitMeetingSession({
    serverUrl: 'wss://x',
    accessToken: 't',
    participantId: 'me',
    displayName: 'Me',
  });
  render(
    <StrictMode>
      <MeetingView session={session} inviteUrl="https://x" onRejoin={vi.fn()} onGone={vi.fn()} />
    </StrictMode>,
  );
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 20));
  });
  expect(session.snapshot.endReason).toBeNull();
  expect(screen.getByRole('button', { name: 'Microphone: off' })).toBeInTheDocument();
});

it('never connects a session again after leaving (single use)', async () => {
  const session = new LiveKitMeetingSession({
    serverUrl: 'wss://x',
    accessToken: 't',
    participantId: 'me',
    displayName: 'Me',
  });
  const room = (session as unknown as { room: InstanceType<typeof fake.FakeRoom> }).room;
  await session.leave();
  await session.connect();

  expect(room.connect).not.toHaveBeenCalled();
  expect(session.snapshot.endReason).toBe('left');
});
