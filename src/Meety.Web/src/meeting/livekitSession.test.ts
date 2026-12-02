import { beforeEach, describe, expect, it, vi } from 'vitest';

// A small stand-in for livekit-client's Room: enough local-participant behaviour to check that
// every acquired track is either owned by a publication or stopped (the real SDK is exercised by
// the end-to-end tests).
const fake = vi.hoisted(() => {
  type Handler = (...args: unknown[]) => void;

  class FakeTrack {
    readonly mediaStreamTrack = { readyState: 'live' };
    constructor(readonly source: string) {}
    stop = vi.fn(() => {
      this.mediaStreamTrack.readyState = 'ended';
    });
  }

  interface Publication {
    source: string;
    track: FakeTrack | undefined;
    isMuted: boolean;
  }

  class FakeLocalParticipant {
    identity = 'me';
    name = 'Me';
    isSpeaking = false;
    readonly trackPublications = new Map<string, Publication>();
    /** Replaced by tests to make publishing fail or hang. */
    publishImpl: (track: FakeTrack) => Promise<void> = () => Promise.resolve();
    /** Set by tests: unpublish removes the publication, then fails (server cannot be told). */
    unpublishFails = false;
    private next = 0;
    constructor(private readonly room: FakeRoom) {}

    publishTrack = vi.fn(async (track: FakeTrack, options?: { source?: string }) => {
      await this.publishImpl(track);
      const publication = { source: options?.source ?? track.source, track, isMuted: false };
      this.trackPublications.set(`TR_${++this.next}`, publication);
      this.room.emit('localTrackPublished', publication);
    });

    unpublishTrack = vi.fn((track: FakeTrack, stop?: boolean) => {
      for (const [sid, publication] of this.trackPublications) {
        if (publication.track !== track) continue;
        this.trackPublications.delete(sid);
        if (stop) track.stop();
        publication.track = undefined;
        this.room.emit('localTrackUnpublished', { ...publication, source: track.source });
      }
      return this.unpublishFails
        ? Promise.reject(new Error('negotiation failed'))
        : Promise.resolve();
    });

    createScreenTracks = vi.fn<() => Promise<FakeTrack[]>>();
  }

  class FakeRoom {
    static last: FakeRoom;
    state = 'disconnected';
    canPlaybackAudio = true;
    readonly remoteParticipants = new Map();
    readonly localParticipant = new FakeLocalParticipant(this);
    private readonly handlers = new Map<string, Handler[]>();
    constructor() {
      FakeRoom.last = this;
    }
    on(event: string, handler: Handler) {
      this.handlers.set(event, [...(this.handlers.get(event) ?? []), handler]);
      return this;
    }
    emit(event: string, ...args: unknown[]) {
      for (const handler of this.handlers.get(event) ?? []) handler(...args);
    }
    connect = vi.fn(() => {
      this.state = 'connected';
      this.emit('connectionStateChanged');
      return Promise.resolve();
    });
    disconnect = vi.fn(() => {
      for (const publication of [...this.localParticipant.trackPublications.values()]) {
        if (publication.track) void this.localParticipant.unpublishTrack(publication.track, true);
      }
      this.state = 'disconnected';
      this.emit('disconnected', 'CLIENT_INITIATED');
      return Promise.resolve();
    });
    startAudio = vi.fn(() => Promise.resolve());
  }

  return { FakeRoom, FakeTrack, createLocalTracks: vi.fn<() => Promise<FakeTrack[]>>() };
});

vi.mock('livekit-client', async (importOriginal) => {
  const actual = await importOriginal<typeof import('livekit-client')>();
  return { ...actual, Room: fake.FakeRoom, createLocalTracks: fake.createLocalTracks };
});

const { LiveKitMeetingSession } = await import('./livekitSession');

type Track = InstanceType<typeof fake.FakeTrack>;

function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (error: unknown) => void;
  const promise = new Promise<T>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

async function connectedSession() {
  const session = new LiveKitMeetingSession({
    serverUrl: 'wss://rtc.example',
    accessToken: 'token',
    participantId: 'me',
    displayName: 'Me',
  });
  await session.connect();
  return { session, room: fake.FakeRoom.last };
}

function permissionDenied() {
  return Object.assign(new Error('denied'), { name: 'NotAllowedError' });
}

beforeEach(() => {
  fake.createLocalTracks.mockReset();
});

describe('LiveKitMeetingSession media ownership', () => {
  it('stops a captured track when publishing it fails', async () => {
    const { session, room } = await connectedSession();
    const track = new fake.FakeTrack('microphone');
    fake.createLocalTracks.mockResolvedValue([track]);
    room.localParticipant.publishImpl = () => Promise.reject(new Error('publish failed'));

    await session.setMicrophone(true);

    expect(track.stop).toHaveBeenCalled();
    expect(session.snapshot).toMatchObject({ microphoneOn: false, busy: false });
    expect(session.snapshot.deviceError).toBe('Your microphone could not be started.');
  });

  it('releases a capture that completes after leaving and never publishes it', async () => {
    const { session, room } = await connectedSession();
    const capture = deferred<Track[]>();
    fake.createLocalTracks.mockReturnValue(capture.promise);
    const turningOn = session.setCamera(true);

    await session.leave();
    const late = new fake.FakeTrack('camera');
    capture.resolve([late]);
    await turningOn;

    expect(room.localParticipant.publishTrack).not.toHaveBeenCalled();
    expect(late.stop).toHaveBeenCalled();
    expect(session.snapshot).toMatchObject({ cameraOn: false, endReason: 'left' });
  });

  it('releases a capture that completes after the connection ended for good', async () => {
    const { session, room } = await connectedSession();
    const capture = deferred<Track[]>();
    fake.createLocalTracks.mockReturnValue(capture.promise);
    const turningOn = session.setMicrophone(true);

    room.state = 'disconnected';
    room.emit('disconnected', 'SIGNAL_CLOSE');
    const late = new fake.FakeTrack('microphone');
    capture.resolve([late]);
    await turningOn;

    expect(room.localParticipant.publishTrack).not.toHaveBeenCalled();
    expect(late.stop).toHaveBeenCalled();
  });

  it('releases a track whose publishing finishes after leaving', async () => {
    const { session, room } = await connectedSession();
    const track = new fake.FakeTrack('camera');
    fake.createLocalTracks.mockResolvedValue([track]);
    const publishing = deferred<undefined>();
    room.localParticipant.publishImpl = () => publishing.promise;
    const turningOn = session.setCamera(true);
    await vi.waitFor(() => expect(room.localParticipant.publishTrack).toHaveBeenCalled());

    await session.leave();
    publishing.resolve(undefined);
    await turningOn;

    expect(track.stop).toHaveBeenCalled();
    expect(session.snapshot.cameraOn).toBe(false);
  });

  it('does not report a device error for a capture failing after leaving', async () => {
    const { session } = await connectedSession();
    const capture = deferred<Track[]>();
    fake.createLocalTracks.mockReturnValue(capture.promise);
    const turningOn = session.setCamera(true);

    await session.leave();
    capture.reject(permissionDenied());
    await turningOn;

    expect(session.snapshot.deviceError).toBeNull();
  });
});

describe('LiveKitMeetingSession local stop', () => {
  async function withCamera() {
    const context = await connectedSession();
    const track = new fake.FakeTrack('camera');
    fake.createLocalTracks.mockResolvedValue([track]);
    await context.session.setCamera(true);
    expect(context.session.snapshot.cameraOn).toBe(true);
    return { ...context, track };
  }

  it('stops the camera while reconnecting, even when the server cannot be told', async () => {
    const { session, room, track } = await withCamera();
    room.state = 'reconnecting';
    room.emit('connectionStateChanged');
    room.localParticipant.unpublishFails = true;

    await expect(session.setCamera(false)).resolves.toBeUndefined();

    expect(track.stop).toHaveBeenCalled();
    expect(room.localParticipant.trackPublications.size).toBe(0);
    expect(session.snapshot.cameraOn).toBe(false);
  });

  it('stops the camera while another device is starting', async () => {
    const { session, track } = await withCamera();
    const capture = deferred<Track[]>();
    fake.createLocalTracks.mockReturnValue(capture.promise);
    const microphoneOn = session.setMicrophone(true);
    expect(session.snapshot.busy).toBe(true);

    await session.setCamera(false);

    expect(track.stop).toHaveBeenCalled();
    expect(session.snapshot.cameraOn).toBe(false);
    capture.resolve([new fake.FakeTrack('microphone')]);
    await microphoneOn;
    expect(session.snapshot).toMatchObject({ microphoneOn: true, cameraOn: false });
  });

  it('does not start a device while reconnecting', async () => {
    const { session, room } = await connectedSession();
    room.state = 'reconnecting';

    await session.setMicrophone(true);

    expect(fake.createLocalTracks).not.toHaveBeenCalled();
  });

  it('shows a device as off once its track has ended, even before it is unpublished', async () => {
    const { session, room, track } = await withCamera();

    track.mediaStreamTrack.readyState = 'ended';
    room.emit('trackMuted');

    expect(session.snapshot.cameraOn).toBe(false);
    expect(session.snapshot.participants[0]?.camera).toBeNull();
  });
});

describe('LiveKitMeetingSession screen share', () => {
  it('rolls back the whole share when its audio cannot be published', async () => {
    const { session, room } = await connectedSession();
    const video = new fake.FakeTrack('screen_share');
    const audio = new fake.FakeTrack('screen_share_audio');
    room.localParticipant.createScreenTracks.mockResolvedValue([video, audio]);
    room.localParticipant.publishImpl = (track) =>
      track === audio ? Promise.reject(new Error('publish failed')) : Promise.resolve();

    await session.setScreenShare(true);

    expect(video.stop).toHaveBeenCalled();
    expect(audio.stop).toHaveBeenCalled();
    expect(room.localParticipant.trackPublications.size).toBe(0);
    expect(session.snapshot).toMatchObject({ screenOn: false, busy: false });
  });

  it("stops the screen audio when the browser's stop sharing ends the video", async () => {
    const { session, room } = await connectedSession();
    const video = new fake.FakeTrack('screen_share');
    const audio = new fake.FakeTrack('screen_share_audio');
    room.localParticipant.createScreenTracks.mockResolvedValue([video, audio]);
    await session.setScreenShare(true);
    expect(session.snapshot.screenOn).toBe(true);

    // What the SDK does when the browser ends the shared video track.
    await room.localParticipant.unpublishTrack(video, true);

    await vi.waitFor(() => expect(audio.stop).toHaveBeenCalled());
    expect(room.localParticipant.trackPublications.size).toBe(0);
    expect(session.snapshot.screenOn).toBe(false);
  });

  it('releases a share picked after leaving', async () => {
    const { session, room } = await connectedSession();
    const picking = deferred<Track[]>();
    room.localParticipant.createScreenTracks.mockReturnValue(picking.promise);
    const sharing = session.setScreenShare(true);

    await session.leave();
    const video = new fake.FakeTrack('screen_share');
    picking.resolve([video]);
    await sharing;

    expect(room.localParticipant.publishTrack).not.toHaveBeenCalled();
    expect(video.stop).toHaveBeenCalled();
  });

  it('leaves no capture when the picker is cancelled', async () => {
    const { session, room } = await connectedSession();
    room.localParticipant.createScreenTracks.mockRejectedValue(permissionDenied());

    await session.setScreenShare(true);

    expect(session.snapshot).toMatchObject({ screenOn: false, busy: false, deviceError: null });
  });
});
