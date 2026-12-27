import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

// A small stand-in for livekit-client's Room: enough local-participant behaviour to check that
// every acquired track is either owned by a publication or stopped (the real SDK is exercised by
// the end-to-end tests).
const fake = vi.hoisted(() => {
  type Handler = (...args: unknown[]) => void;

  class FakeMediaTrack {
    readyState = 'live';
    enabled = true;
    constructor(readonly settings: { deviceId?: string; facingMode?: string } = {}) {}
    getSettings() {
      return this.settings;
    }
    stop = vi.fn(() => {
      this.readyState = 'ended';
    });
  }

  class FakeTrack {
    mediaStreamTrack: FakeMediaTrack;
    readonly kind: string;
    private readonly handlers = new Map<string, Handler[]>();
    constructor(
      readonly source: string,
      settings: { deviceId?: string; facingMode?: string } = {},
    ) {
      this.kind = source === 'microphone' ? 'audio' : 'video';
      this.mediaStreamTrack = new FakeMediaTrack(settings);
    }
    on(event: string, handler: Handler) {
      this.handlers.set(event, [...(this.handlers.get(event) ?? []), handler]);
      return this;
    }
    emit(event: string) {
      for (const handler of this.handlers.get(event) ?? []) handler(this);
    }
    stop = vi.fn(() => {
      this.mediaStreamTrack.stop();
    });
    /** Set by tests to hold a replacement. Like the SDK, the new MediaStreamTrack becomes the
     * track's own only after the sender has switched: a stop meanwhile stops the old one. */
    replaceGate: Promise<void> | undefined;
    replaceTrack = vi.fn(async (track: FakeMediaTrack) => {
      await this.replaceGate;
      this.mediaStreamTrack = track;
      return this;
    });
    /** Set when published. Like the SDK for application-provided tracks: mute only pauses the
     * picture and marks the publication muted (the others see no video); the camera stays held. */
    publication: Publication | undefined;
    isMuted = false;
    mute = vi.fn(async () => {
      this.isMuted = true;
      this.mediaStreamTrack.enabled = false;
      if (this.publication) this.publication.isMuted = true;
      return this;
    });
    unmute = vi.fn(async () => {
      this.isMuted = false;
      this.mediaStreamTrack.enabled = true;
      if (this.publication) this.publication.isMuted = false;
      return this;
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
      track.publication = publication;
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

  return {
    FakeRoom,
    FakeTrack,
    FakeMediaTrack,
    captureTracks:
      vi.fn<(request: { microphone: boolean; camera: boolean }) => Promise<FakeTrack[]>>(),
    captureCamera: vi.fn<(target: object) => Promise<FakeMediaTrack>>(),
    listCameras: vi.fn<() => Promise<{ id: string; label: string }[]>>(),
    captureMicrophone: vi.fn<(deviceId: string) => Promise<FakeMediaTrack>>(),
    listMicrophones:
      vi.fn<
        () => Promise<{ microphones: { id: string; label: string }[]; activeId: string | null }>
      >(),
  };
});

vi.mock('livekit-client', async (importOriginal) => {
  const actual = await importOriginal<typeof import('livekit-client')>();
  return { ...actual, Room: fake.FakeRoom };
});

vi.mock('./capture', async (importOriginal) => {
  const actual = await importOriginal<typeof import('./capture')>();
  return {
    ...actual,
    captureTracks: fake.captureTracks,
    captureCamera: fake.captureCamera,
    listCameras: fake.listCameras,
    captureMicrophone: fake.captureMicrophone,
    listMicrophones: fake.listMicrophones,
  };
});

const { LiveKitMeetingSession } = await import('./livekitSession');
const { DisconnectReason } = await import('livekit-client');
const { cameraNotResumedMessage } = await import('./session');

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
  fake.captureTracks.mockReset();
  fake.captureCamera.mockReset();
  fake.listCameras.mockReset();
  fake.listCameras.mockResolvedValue([]);
  fake.captureMicrophone.mockReset();
  fake.listMicrophones.mockReset();
  fake.listMicrophones.mockResolvedValue({ microphones: [], activeId: null });
});

describe('LiveKitMeetingSession media ownership', () => {
  describe('a microphone captured while the camera still waits for permission', () => {
    async function microphoneWaitingForCamera() {
      const context = await connectedSession();
      const microphone = new fake.FakeTrack('microphone');
      const camera = deferred<InstanceType<typeof fake.FakeTrack>[]>();
      fake.captureTracks
        .mockRejectedValueOnce(Object.assign(new Error('busy'), { name: 'NotReadableError' }))
        .mockResolvedValueOnce([microphone])
        .mockReturnValueOnce(camera.promise);
      const joining = (
        context.session as unknown as { startDevices: (choice: object) => Promise<void> }
      ).startDevices({ microphone: true, camera: true });
      await vi.waitFor(() => expect(fake.captureTracks).toHaveBeenCalledTimes(3));
      return { ...context, microphone, camera, joining };
    }

    it('ends on Leave before the camera prompt is answered, and nothing is published', async () => {
      const { session, room, microphone, camera, joining } = await microphoneWaitingForCamera();

      await session.leave();
      expect(microphone.mediaStreamTrack.readyState).toBe('ended');

      camera.reject(permissionDenied());
      await joining;
      expect(room.localParticipant.publishTrack).not.toHaveBeenCalled();
    });

    it('ends when the microphone is turned off meanwhile; a camera allowed later still starts', async () => {
      const { session, room, microphone, camera, joining } = await microphoneWaitingForCamera();

      await session.setMicrophone(false);
      expect(microphone.mediaStreamTrack.readyState).toBe('ended');

      const cameraTrack = new fake.FakeTrack('camera');
      camera.resolve([cameraTrack]);
      await joining;
      expect(room.localParticipant.publishTrack).toHaveBeenCalledTimes(1);
      expect(room.localParticipant.publishTrack).toHaveBeenCalledWith(cameraTrack, {
        source: 'camera',
      });
      expect(cameraTrack.mediaStreamTrack.readyState).toBe('live');
    });

    it('ends when the connection is lost for good', async () => {
      const { room, microphone, camera, joining } = await microphoneWaitingForCamera();

      room.state = 'disconnected';
      room.emit('disconnected', 'SIGNAL_CLOSE');
      expect(microphone.mediaStreamTrack.readyState).toBe('ended');

      const cameraTrack = new fake.FakeTrack('camera');
      camera.resolve([cameraTrack]);
      await joining;
      expect(cameraTrack.mediaStreamTrack.readyState).toBe('ended');
      expect(room.localParticipant.publishTrack).not.toHaveBeenCalled();
    });
  });

  it('stops a captured track when publishing it fails', async () => {
    const { session, room } = await connectedSession();
    const track = new fake.FakeTrack('microphone');
    fake.captureTracks.mockResolvedValue([track]);
    room.localParticipant.publishImpl = () => Promise.reject(new Error('publish failed'));

    await session.setMicrophone(true);

    expect(track.stop).toHaveBeenCalled();
    expect(session.snapshot).toMatchObject({ microphoneOn: false, busy: false });
    expect(session.snapshot.deviceError).toBe('Your microphone could not be started.');
  });

  it('releases a capture that completes after leaving and never publishes it', async () => {
    const { session, room } = await connectedSession();
    const capture = deferred<Track[]>();
    fake.captureTracks.mockReturnValue(capture.promise);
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
    fake.captureTracks.mockReturnValue(capture.promise);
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
    fake.captureTracks.mockResolvedValue([track]);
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
    fake.captureTracks.mockReturnValue(capture.promise);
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
    fake.captureTracks.mockResolvedValue([track]);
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
    fake.captureTracks.mockReturnValue(capture.promise);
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

    expect(fake.captureTracks).not.toHaveBeenCalled();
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

  it('stops the whole share when it is stopped while its audio is still being published', async () => {
    const { session, room } = await connectedSession();
    const video = new fake.FakeTrack('screen_share');
    const audio = new fake.FakeTrack('screen_share_audio');
    room.localParticipant.createScreenTracks.mockResolvedValue([video, audio]);
    const audioPublishing = deferred<undefined>();
    room.localParticipant.publishImpl = (track) =>
      track === audio ? audioPublishing.promise : Promise.resolve();
    const sharing = session.setScreenShare(true);
    await vi.waitFor(() => expect(session.snapshot.screenOn).toBe(true));

    await session.setScreenShare(false); // the visitor stops while the audio is pending
    audioPublishing.resolve(undefined);
    await sharing;

    expect(video.stop).toHaveBeenCalled();
    expect(audio.stop).toHaveBeenCalled();
    expect(room.localParticipant.trackPublications.size).toBe(0);
    expect(session.snapshot.screenOn).toBe(false);
  });

  it('keeps a camera off that was turned off while it was being published', async () => {
    const { session, room } = await connectedSession();
    const track = new fake.FakeTrack('camera');
    fake.captureTracks.mockResolvedValue([track]);
    const publishing = deferred<undefined>();
    room.localParticipant.publishImpl = () => publishing.promise;
    const turningOn = session.setCamera(true);
    await vi.waitFor(() => expect(room.localParticipant.publishTrack).toHaveBeenCalled());

    await session.setCamera(false);
    publishing.resolve(undefined);
    await turningOn;

    expect(track.stop).toHaveBeenCalled();
    expect(room.localParticipant.trackPublications.size).toBe(0);
    expect(session.snapshot.cameraOn).toBe(false);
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

describe('LiveKitMeetingSession devices chosen before joining', () => {
  function sessionWith(devices: { microphone: boolean; camera: boolean }) {
    const session = new LiveKitMeetingSession(
      {
        serverUrl: 'wss://rtc.example',
        accessToken: 'token',
        participantId: 'me',
        displayName: 'Me',
      },
      devices,
    );
    return { session, room: fake.FakeRoom.last };
  }

  it('captures nothing on connect when no device was chosen', async () => {
    const { session } = sessionWith({ microphone: false, camera: false });
    await session.connect();
    expect(fake.captureTracks).not.toHaveBeenCalled();
    expect(fake.listCameras).not.toHaveBeenCalled();
  });

  it('starts the chosen devices after connecting, with one request', async () => {
    const { session, room } = sessionWith({ microphone: true, camera: true });
    fake.captureTracks.mockImplementation(() => {
      expect(room.state).toBe('connected'); // never before the connection exists
      return Promise.resolve([new fake.FakeTrack('microphone'), new fake.FakeTrack('camera')]);
    });

    await session.connect();

    expect(fake.captureTracks).toHaveBeenCalledTimes(1);
    expect(fake.captureTracks).toHaveBeenCalledWith({ microphone: true, camera: true });
    expect(session.snapshot).toMatchObject({ microphoneOn: true, cameraOn: true, busy: false });
  });

  it('asks for no device on its own when the connection dropped while asking for both', async () => {
    const { session, room } = sessionWith({ microphone: true, camera: true });
    const both = deferred<Track[]>();
    fake.captureTracks.mockReturnValueOnce(both.promise);
    const connecting = session.connect();
    await vi.waitFor(() => expect(fake.captureTracks).toHaveBeenCalledTimes(1));

    room.state = 'reconnecting';
    both.reject(Object.assign(new Error('busy'), { name: 'NotReadableError' }));
    await connecting;

    expect(fake.captureTracks).toHaveBeenCalledTimes(1);
    expect(session.snapshot).toMatchObject({ microphoneOn: false, cameraOn: false, busy: false });
  });

  it('starts the other device when one of two fails, with a message for the failed one', async () => {
    const { session } = sessionWith({ microphone: true, camera: true });
    const camera = new fake.FakeTrack('camera');
    fake.captureTracks.mockImplementation((request) =>
      request.microphone ? Promise.reject(permissionDenied()) : Promise.resolve([camera]),
    );

    await session.connect();

    expect(session.snapshot).toMatchObject({ microphoneOn: false, cameraOn: true });
    expect(session.snapshot.deviceError).toMatch(/^Access to your microphone was blocked/u);
  });

  it('starts nothing when the meeting cannot be joined', async () => {
    const { session, room } = sessionWith({ microphone: true, camera: false });
    room.connect.mockRejectedValueOnce(new Error('could not establish signal connection'));

    await session.connect();

    expect(fake.captureTracks).not.toHaveBeenCalled();
    expect(session.snapshot.endReason).toBe('failed');
  });
});

describe('LiveKitMeetingSession lost devices', () => {
  it('turns a camera that stops by itself off with a message and starts no other', async () => {
    const { session, room } = await connectedSession();
    const track = new fake.FakeTrack('camera');
    fake.captureTracks.mockResolvedValue([track]);
    await session.setCamera(true);

    track.mediaStreamTrack.readyState = 'ended';
    track.emit('ended');

    await vi.waitFor(() => expect(session.snapshot.deviceError).toMatch(/^Your camera stopped/u));
    expect(session.snapshot.cameraOn).toBe(false);
    expect(room.localParticipant.trackPublications.size).toBe(0);
    expect(track.stop).toHaveBeenCalled();
    expect(fake.captureTracks).toHaveBeenCalledTimes(1);
    expect(fake.captureCamera).not.toHaveBeenCalled();
    expect(session.snapshot.deviceError).toMatch(/^Your camera stopped/u);
  });

  it('says nothing for a track that already belongs to no publication', async () => {
    const { session } = await connectedSession();
    const track = new fake.FakeTrack('microphone');
    fake.captureTracks.mockResolvedValue([track]);
    await session.setMicrophone(true);
    await session.setMicrophone(false);

    track.emit('ended');
    await Promise.resolve();

    expect(session.snapshot.deviceError).toBeNull();
  });
});

describe('LiveKitMeetingSession page visibility', () => {
  let visibility: DocumentVisibilityState = 'visible';
  beforeEach(() => {
    visibility = 'visible';
    Object.defineProperty(document, 'visibilityState', {
      configurable: true,
      get: () => visibility,
    });
  });
  afterEach(() => {
    Reflect.deleteProperty(document, 'visibilityState');
  });
  function show(state: DocumentVisibilityState) {
    visibility = state;
    document.dispatchEvent(new Event('visibilitychange'));
  }
  // On phones the SDK pauses the own camera's picture (enabled = false) a few seconds after the
  // page is hidden, and resumes it only for tracks it captured itself, not for ours.
  async function cameraPausedInBackground() {
    const { session, room } = await connectedSession();
    const track = new fake.FakeTrack('camera');
    fake.captureTracks.mockResolvedValue([track]);
    await session.setCamera(true);
    show('hidden');
    track.mediaStreamTrack.enabled = false;
    return { session, room, track };
  }

  it('resumes the own camera picture when the page is visible again, without a new capture', async () => {
    const { track } = await cameraPausedInBackground();

    show('visible');

    expect(track.mediaStreamTrack.enabled).toBe(true);
    expect(fake.captureTracks).toHaveBeenCalledTimes(1);
    expect(fake.captureCamera).not.toHaveBeenCalled();
  });

  it('keeps the picture paused while the page stays hidden', async () => {
    const { track } = await cameraPausedInBackground();

    show('hidden');

    expect(track.mediaStreamTrack.enabled).toBe(false);
  });

  describe('on phones (camera paused in the background)', () => {
    beforeEach(() => {
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
      Object.defineProperty(navigator, 'userAgent', {
        configurable: true,
        get: () => 'Mozilla/5.0 (Linux; Android 15) Chrome/140.0 Mobile Safari/537.36',
      });
    });
    afterEach(() => {
      vi.useRealTimers();
      Reflect.deleteProperty(navigator, 'userAgent');
    });
    async function cameraOn() {
      const { session, room } = await connectedSession();
      const track = new fake.FakeTrack('camera');
      fake.captureTracks.mockResolvedValue([track]);
      await session.setCamera(true);
      return { session, room, track };
    }

    it('pauses the camera for the others after 5 s in the background, and keeps it on for the user', async () => {
      const { session, track } = await cameraOn();

      show('hidden');
      await vi.advanceTimersByTimeAsync(4900);
      expect(track.mute).not.toHaveBeenCalled();
      await vi.advanceTimersByTimeAsync(100);

      expect(track.mute).toHaveBeenCalledTimes(1);
      expect(track.publication?.isMuted).toBe(true);
      expect(track.stop).not.toHaveBeenCalled();
      expect(session.snapshot.cameraOn).toBe(true);
    });

    it('resumes the camera on return, without a new capture', async () => {
      const { session, track } = await cameraOn();
      show('hidden');
      await vi.advanceTimersByTimeAsync(5000);

      show('visible');
      await vi.advanceTimersByTimeAsync(0);
      expect(track.unmute).toHaveBeenCalledTimes(1);

      expect(track.mediaStreamTrack.enabled).toBe(true);
      expect(track.publication?.isMuted).toBe(false);
      expect(session.snapshot.cameraOn).toBe(true);
      expect(fake.captureTracks).toHaveBeenCalledTimes(1);
      expect(fake.captureCamera).not.toHaveBeenCalled();
    });

    it('turns the camera off with a message when it cannot resume, instead of showing it on', async () => {
      const { session, track } = await cameraOn();
      show('hidden');
      await vi.advanceTimersByTimeAsync(5000);
      track.unmute.mockRejectedValueOnce(new Error('sender gone'));

      show('visible');
      await vi.advanceTimersByTimeAsync(0);

      expect(track.unmute).toHaveBeenCalledTimes(1); // not retried
      expect(track.stop).toHaveBeenCalled();
      expect(session.snapshot.cameraOn).toBe(false);
      expect(session.snapshot.deviceError).toBe(cameraNotResumedMessage);
    });

    it('does not pause for a short look at another app', async () => {
      const { track } = await cameraOn();
      show('hidden');
      await vi.advanceTimersByTimeAsync(3000);
      show('visible');
      await vi.advanceTimersByTimeAsync(5000);
      expect(track.mute).not.toHaveBeenCalled();
    });

    it('does not resume a camera that was turned off or lost meanwhile, and pauses nothing after leaving', async () => {
      const first = await cameraOn();
      show('hidden');
      await vi.advanceTimersByTimeAsync(5000);
      await first.session.setCamera(false);
      show('visible');
      await vi.advanceTimersByTimeAsync(0);
      expect(first.track.unmute).not.toHaveBeenCalled();
      expect(first.session.snapshot.cameraOn).toBe(false);

      const second = await cameraOn();
      const pending = () => (second.session as unknown as { pauseTimer?: unknown }).pauseTimer;
      show('hidden');
      expect(pending()).toBeDefined();
      await second.session.leave();
      // The pause timer goes with the session.
      expect(pending()).toBeUndefined();
      await vi.advanceTimersByTimeAsync(5000);
      expect(second.track.mute).not.toHaveBeenCalled();
    });

    describe('races between the background pause and other changes', () => {
      /** Camera on, page hidden, 5 s passed: the pause (mute) has started. */
      async function pausing(mute = deferred<undefined>()) {
        const context = await cameraOn();
        context.track.mute.mockImplementationOnce(async () => {
          context.track.isMuted = true;
          context.track.mediaStreamTrack.enabled = false;
          if (context.track.publication) context.track.publication.isMuted = true;
          await mute.promise;
          return context.track;
        });
        show('hidden');
        await vi.advanceTimersByTimeAsync(5000);
        expect(context.track.mute).toHaveBeenCalledTimes(1);
        return { ...context, mute };
      }
      /** Paused in the background, then the page is visible again and the resume (unmute) waits. */
      async function resuming() {
        const context = await cameraOn();
        show('hidden');
        await vi.advanceTimersByTimeAsync(5000);
        const unmute = deferred<undefined>();
        context.track.unmute.mockImplementationOnce(async () => {
          await unmute.promise;
          context.track.isMuted = false;
          context.track.mediaStreamTrack.enabled = true;
          if (context.track.publication) context.track.publication.isMuted = false;
          return context.track;
        });
        show('visible');
        await vi.advanceTimersByTimeAsync(0);
        expect(context.track.unmute).toHaveBeenCalledTimes(1);
        return { ...context, unmute };
      }

      it('back on the page while the pause is still running: resumed once it ends', async () => {
        const { session, track, mute } = await pausing();

        show('visible');
        await vi.advanceTimersByTimeAsync(0);
        expect(track.unmute).not.toHaveBeenCalled(); // one step at a time
        mute.resolve(undefined);
        await vi.advanceTimersByTimeAsync(0);

        expect(track.unmute).toHaveBeenCalledTimes(1);
        expect(track.publication?.isMuted).toBe(false);
        expect(track.mediaStreamTrack.enabled).toBe(true);
        expect(session.snapshot.cameraOn).toBe(true);
        expect(fake.captureTracks).toHaveBeenCalledTimes(1);
      });

      it('hidden again while the resume is still running: resumed, then paused after another 5 s', async () => {
        const { session, track, unmute } = await resuming();

        show('hidden');
        unmute.resolve(undefined);
        await vi.advanceTimersByTimeAsync(0);
        expect(track.publication?.isMuted).toBe(false);
        expect(track.mute).toHaveBeenCalledTimes(1);

        await vi.advanceTimersByTimeAsync(5000);
        expect(track.mute).toHaveBeenCalledTimes(2);
        expect(track.publication?.isMuted).toBe(true);
        expect(session.snapshot.cameraOn).toBe(true);
      });

      it('camera turned off while the resume is running: it stays off and nothing is captured again', async () => {
        const { session, track, unmute } = await resuming();

        await session.setCamera(false);
        unmute.resolve(undefined);
        await vi.advanceTimersByTimeAsync(0);

        expect(track.stop).toHaveBeenCalled();
        expect(track.mediaStreamTrack.readyState).toBe('ended');
        expect(session.snapshot.cameraOn).toBe(false);
        expect(fake.captureTracks).toHaveBeenCalledTimes(1);
        expect(fake.captureCamera).not.toHaveBeenCalled();
      });

      it('camera turned off while the pause is running: never resumed, stays off', async () => {
        const { session, track, mute } = await pausing();

        await session.setCamera(false);
        mute.resolve(undefined);
        show('visible');
        await vi.advanceTimersByTimeAsync(0);

        expect(track.unmute).not.toHaveBeenCalled();
        expect(session.snapshot.cameraOn).toBe(false);
        expect(fake.captureTracks).toHaveBeenCalledTimes(1);
      });

      it('camera switched while paused and the page shown meanwhile: resumed when the switch ends', async () => {
        fake.listCameras.mockResolvedValue([
          { id: 'cam-a', label: 'Front' },
          { id: 'cam-b', label: 'Back' },
        ]);
        const { session, track } = await cameraOn();
        show('hidden');
        await vi.advanceTimersByTimeAsync(5000);
        expect(track.publication?.isMuted).toBe(true);
        const starting = deferred<InstanceType<typeof fake.FakeMediaTrack>>();
        fake.captureCamera.mockReturnValue(starting.promise);

        const switching = session.switchCamera('cam-b');
        show('visible');
        await vi.advanceTimersByTimeAsync(0);
        expect(track.unmute).not.toHaveBeenCalled(); // not during the switch
        starting.resolve(new fake.FakeMediaTrack({ deviceId: 'cam-b' }));
        await switching;
        await vi.advanceTimersByTimeAsync(0);

        expect(track.unmute).toHaveBeenCalledTimes(1);
        expect(track.publication?.isMuted).toBe(false);
        expect(session.snapshot.cameraOn).toBe(true);
      });

      it('leaving while the pause is running: nothing resumed afterwards', async () => {
        const { session, track, mute } = await pausing();

        await session.leave();
        mute.resolve(undefined);
        show('visible');
        await vi.advanceTimersByTimeAsync(0);

        expect(track.unmute).not.toHaveBeenCalled();
        expect(track.stop).toHaveBeenCalled();
        expect((session as unknown as { pausedTrack: unknown }).pausedTrack).toBeNull();
      });

      it('camera lost while hidden: off with a message, not resumed, not captured again', async () => {
        const { session, track } = await cameraOn();
        show('hidden');
        await vi.advanceTimersByTimeAsync(5000);

        track.mediaStreamTrack.readyState = 'ended';
        track.emit('ended');
        await vi.advanceTimersByTimeAsync(0);
        show('visible');
        await vi.advanceTimersByTimeAsync(0);

        expect(track.unmute).not.toHaveBeenCalled();
        expect(session.snapshot.cameraOn).toBe(false);
        expect(session.snapshot.deviceError).not.toBeNull();
        expect(fake.captureTracks).toHaveBeenCalledTimes(1);
        expect(fake.captureCamera).not.toHaveBeenCalled();
      });

      it('the microphone is never paused', async () => {
        const { session, room } = await connectedSession();
        const microphone = new fake.FakeTrack('microphone');
        fake.captureTracks.mockResolvedValue([microphone]);
        await session.setMicrophone(true);
        show('hidden');
        await vi.advanceTimersByTimeAsync(6000);
        expect(microphone.mute).not.toHaveBeenCalled();
        expect(session.snapshot.microphoneOn).toBe(true);
        expect(room.localParticipant.trackPublications.size).toBe(1);
      });
    });
  });

  it('does not pause the camera on computers', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    try {
      const { track } = await cameraPausedInBackground();
      await vi.advanceTimersByTimeAsync(6000);
      expect(track.mute).not.toHaveBeenCalled();
    } finally {
      vi.useRealTimers();
    }
  });

  it('does not touch a camera that was turned off or after leaving', async () => {
    const { session, track } = await cameraPausedInBackground();
    await session.setCamera(false);
    show('visible');
    expect(track.mediaStreamTrack.enabled).toBe(false);

    const second = await cameraPausedInBackground();
    await second.session.leave();
    show('visible');
    expect(second.track.mediaStreamTrack.enabled).toBe(false);
  });
});

describe('LiveKitMeetingSession microphone list and switching', () => {
  const builtIn = { id: 'mic-a', label: 'Built-in microphone' };
  const headset = { id: 'mic-b', label: 'Bluetooth headset' };
  const listed = (activeId: string) => ({ microphones: [builtIn, headset], activeId });

  async function withMicrophone() {
    const context = await connectedSession();
    const track = new fake.FakeTrack('microphone', { deviceId: 'mic-a' });
    fake.captureTracks.mockResolvedValue([track]);
    await context.session.setMicrophone(true);
    return { ...context, track };
  }

  it('lists microphones only while the microphone is on, and again when a headset connects', async () => {
    const { session, room } = await connectedSession();
    room.emit('mediaDevicesChanged');
    await Promise.resolve();
    expect(fake.listMicrophones).not.toHaveBeenCalled();

    fake.listMicrophones.mockResolvedValue({ microphones: [builtIn], activeId: 'mic-a' });
    const track = new fake.FakeTrack('microphone', { deviceId: 'mic-a' });
    fake.captureTracks.mockResolvedValue([track]);
    await session.setMicrophone(true);
    expect(session.snapshot).toMatchObject({ microphones: [builtIn], activeMicrophoneId: 'mic-a' });

    fake.listMicrophones.mockResolvedValue(listed('mic-a'));
    room.emit('mediaDevicesChanged');
    await vi.waitFor(() => expect(session.snapshot.microphones).toEqual([builtIn, headset]));
    // Offered, never switched to by itself.
    expect(fake.captureMicrophone).not.toHaveBeenCalled();

    await session.setMicrophone(false);
    expect(session.snapshot).toMatchObject({ microphones: [], activeMicrophoneId: null });
  });

  it('stops the current microphone before starting the chosen one, and stays on meanwhile', async () => {
    fake.listMicrophones.mockResolvedValue(listed('mic-a'));
    const { session, track } = await withMicrophone();
    const first = track.mediaStreamTrack;
    const next = new fake.FakeMediaTrack({ deviceId: 'mic-b' });
    const starting = deferred<InstanceType<typeof fake.FakeMediaTrack>>();
    fake.captureMicrophone.mockReturnValue(starting.promise);

    await session.switchMicrophone('mic-a');
    expect(fake.captureMicrophone).not.toHaveBeenCalled();

    const switching = session.switchMicrophone('mic-b');
    await vi.waitFor(() => expect(fake.captureMicrophone).toHaveBeenCalledWith('mic-b'));
    expect(first.stop).toHaveBeenCalled();
    expect(session.snapshot).toMatchObject({ microphoneOn: true, busy: true });
    expect(session.snapshot.participants[0]?.microphoneOn).toBe(true);
    fake.listMicrophones.mockResolvedValue(listed('mic-b'));
    starting.resolve(next);
    await switching;

    expect(track.replaceTrack).toHaveBeenCalledWith(next, { userProvidedTrack: true });
    expect(session.snapshot).toMatchObject({
      microphoneOn: true,
      busy: false,
      activeMicrophoneId: 'mic-b',
      deviceError: null,
    });
  });

  it('goes back to the previous microphone when the chosen one cannot start', async () => {
    fake.listMicrophones.mockResolvedValue(listed('mic-a'));
    const { session, track } = await withMicrophone();
    const previousAgain = new fake.FakeMediaTrack({ deviceId: 'mic-a' });
    fake.captureMicrophone
      .mockRejectedValueOnce(Object.assign(new Error('busy'), { name: 'NotReadableError' }))
      .mockResolvedValueOnce(previousAgain);

    await session.switchMicrophone('mic-b');

    expect(fake.captureMicrophone).toHaveBeenLastCalledWith('mic-a');
    expect(track.replaceTrack).toHaveBeenCalledWith(previousAgain, { userProvidedTrack: true });
    expect(session.snapshot.microphoneOn).toBe(true);
    expect(session.snapshot.deviceError).toBe('That microphone could not be started.');
  });

  it('turns the microphone off when neither the chosen nor the previous one starts', async () => {
    fake.listMicrophones.mockResolvedValue(listed('mic-a'));
    const { session, room, track } = await withMicrophone();
    fake.captureMicrophone.mockRejectedValue(
      Object.assign(new Error('gone'), { name: 'NotFoundError' }),
    );

    await session.switchMicrophone('mic-b');

    expect(track.stop).toHaveBeenCalled();
    expect(room.localParticipant.trackPublications.size).toBe(0);
    expect(session.snapshot).toMatchObject({ microphoneOn: false, busy: false, microphones: [] });
    expect(session.snapshot.deviceError).toBeTruthy();
  });

  it('releases the chosen microphone when the session leaves while it starts', async () => {
    fake.listMicrophones.mockResolvedValue(listed('mic-a'));
    const { session, room } = await withMicrophone();
    const next = new fake.FakeMediaTrack({ deviceId: 'mic-b' });
    const starting = deferred<InstanceType<typeof fake.FakeMediaTrack>>();
    fake.captureMicrophone.mockReturnValue(starting.promise);

    const switching = session.switchMicrophone('mic-b');
    await vi.waitFor(() => expect(fake.captureMicrophone).toHaveBeenCalled());
    await session.leave();
    starting.resolve(next);
    await switching;

    expect(next.stop).toHaveBeenCalled();
    expect(room.localParticipant.trackPublications.size).toBe(0);
  });
});

describe('LiveKitMeetingSession camera list and switching', () => {
  const builtIn = { id: 'cam-a', label: 'Built-in camera' };
  const twoCameras = [builtIn, { id: 'cam-b', label: 'USB camera' }];

  async function withCamera(
    settings: { deviceId?: string; facingMode?: string } = { deviceId: 'cam-a' },
  ) {
    const context = await connectedSession();
    const track = new fake.FakeTrack('camera', settings);
    fake.captureTracks.mockResolvedValue([track]);
    await context.session.setCamera(true);
    return { ...context, track };
  }

  it('lists cameras only while the camera is on', async () => {
    const { session, room } = await connectedSession();
    fake.listCameras.mockResolvedValue(twoCameras);
    room.emit('mediaDevicesChanged');
    await Promise.resolve();
    expect(fake.listCameras).not.toHaveBeenCalled();

    const track = new fake.FakeTrack('camera', { deviceId: 'cam-a' });
    fake.captureTracks.mockResolvedValue([track]);
    await session.setCamera(true);
    expect(session.snapshot).toMatchObject({ cameras: twoCameras, activeCameraId: 'cam-a' });

    await session.setCamera(false);
    expect(session.snapshot).toMatchObject({
      cameras: [],
      activeCameraId: null,
      cameraFacing: null,
    });
    fake.listCameras.mockClear();
    room.emit('mediaDevicesChanged');
    await Promise.resolve();
    expect(fake.listCameras).not.toHaveBeenCalled();
  });

  it('re-lists cameras when devices change while the camera is on', async () => {
    fake.listCameras.mockResolvedValue([builtIn]);
    const { session, room } = await withCamera();
    expect(session.snapshot.cameras).toHaveLength(1);

    fake.listCameras.mockResolvedValue(twoCameras);
    room.emit('mediaDevicesChanged');

    await vi.waitFor(() => expect(session.snapshot.cameras).toEqual(twoCameras));
  });

  it('keeps the newest camera list when two listings finish in the other order', async () => {
    fake.listCameras.mockResolvedValue([builtIn]);
    const { session, room } = await withCamera();
    const older = deferred<{ id: string; label: string }[]>();
    const newer = deferred<{ id: string; label: string }[]>();
    fake.listCameras.mockReturnValueOnce(older.promise).mockReturnValueOnce(newer.promise);
    room.emit('mediaDevicesChanged');
    room.emit('mediaDevicesChanged');

    newer.resolve(twoCameras);
    await vi.waitFor(() => expect(session.snapshot.cameras).toEqual(twoCameras));
    older.resolve([builtIn]);
    await new Promise((resolve) => setTimeout(resolve, 0));

    expect(session.snapshot.cameras).toEqual(twoCameras);
  });

  it('stops the current camera before starting the next one, and stays on meanwhile', async () => {
    fake.listCameras.mockResolvedValue(twoCameras);
    const { session, track } = await withCamera();
    const first = track.mediaStreamTrack;
    const next = new fake.FakeMediaTrack({ deviceId: 'cam-b' });
    const starting = deferred<InstanceType<typeof fake.FakeMediaTrack>>();
    fake.captureCamera.mockReturnValue(starting.promise);

    const switching = session.switchCamera();

    await vi.waitFor(() => expect(fake.captureCamera).toHaveBeenCalledWith({ deviceId: 'cam-b' }));
    expect(first.stop).toHaveBeenCalled();
    expect(session.snapshot).toMatchObject({ cameraOn: true, busy: true });
    expect(session.snapshot.participants[0]?.camera).not.toBeNull();
    starting.resolve(next);
    await switching;

    expect(track.replaceTrack).toHaveBeenCalledWith(next, { userProvidedTrack: true });
    expect(session.snapshot).toMatchObject({
      cameraOn: true,
      busy: false,
      activeCameraId: 'cam-b',
    });
  });

  it('flips between the front and the back camera on phones', async () => {
    fake.listCameras.mockResolvedValue([
      { id: 'front', label: 'Front Camera' },
      { id: 'back', label: 'Back Camera' },
      { id: 'back-wide', label: 'Back Ultra Wide Camera' },
    ]);
    const { session } = await withCamera({ deviceId: 'front', facingMode: 'user' });
    expect(session.snapshot.cameraFacing).toBe('user');
    fake.captureCamera.mockResolvedValue(
      new fake.FakeMediaTrack({ deviceId: 'back', facingMode: 'environment' }),
    );

    await session.switchCamera();

    expect(fake.captureCamera).toHaveBeenCalledWith({ facingMode: 'environment' });
    expect(session.snapshot.cameraFacing).toBe('environment');
  });

  it('keeps moving between two computer cameras when one of them reports itself as front-facing', async () => {
    // A USB camera (no side) and a built-in one that the browser reports as "user": there is no
    // back camera, so the switch must move between the two devices, never ask for a back camera.
    const usbAndBuiltIn = [
      { id: 'usb', label: 'USB Camera' },
      { id: 'built-in', label: 'Integrated Camera' },
    ];
    fake.listCameras.mockResolvedValue(usbAndBuiltIn);
    const { session } = await withCamera({ deviceId: 'usb' });
    fake.captureCamera.mockImplementation((target) =>
      Promise.resolve(
        'deviceId' in target && target.deviceId === 'built-in'
          ? new fake.FakeMediaTrack({ deviceId: 'built-in', facingMode: 'user' })
          : new fake.FakeMediaTrack({ deviceId: 'usb' }),
      ),
    );

    await session.switchCamera();
    expect(session.snapshot).toMatchObject({ activeCameraId: 'built-in', cameraFacing: 'user' });
    await session.switchCamera();

    expect(fake.captureCamera).toHaveBeenLastCalledWith({ deviceId: 'usb' });
    expect(session.snapshot).toMatchObject({ activeCameraId: 'usb', deviceError: null });
  });

  it('switches to a chosen camera, and ignores choosing the current one', async () => {
    fake.listCameras.mockResolvedValue([...twoCameras, { id: 'cam-c', label: 'Desk camera' }]);
    const { session } = await withCamera();
    fake.captureCamera.mockResolvedValue(new fake.FakeMediaTrack({ deviceId: 'cam-c' }));

    await session.switchCamera('cam-a');
    expect(fake.captureCamera).not.toHaveBeenCalled();

    await session.switchCamera('cam-c');
    expect(fake.captureCamera).toHaveBeenCalledWith({ deviceId: 'cam-c' });
    expect(session.snapshot.activeCameraId).toBe('cam-c');
  });

  it('goes back to the previous camera when the next one cannot start', async () => {
    fake.listCameras.mockResolvedValue(twoCameras);
    const { session, track } = await withCamera();
    const previousAgain = new fake.FakeMediaTrack({ deviceId: 'cam-a' });
    fake.captureCamera
      .mockRejectedValueOnce(Object.assign(new Error('busy'), { name: 'NotReadableError' }))
      .mockResolvedValueOnce(previousAgain);

    await session.switchCamera();

    expect(fake.captureCamera).toHaveBeenLastCalledWith({ deviceId: 'cam-a' });
    expect(track.replaceTrack).toHaveBeenCalledWith(previousAgain, { userProvidedTrack: true });
    expect(session.snapshot.cameraOn).toBe(true);
    expect(session.snapshot.deviceError).toBe('That camera could not be started.');
  });

  it('turns the camera off when neither the next nor the previous camera starts', async () => {
    fake.listCameras.mockResolvedValue(twoCameras);
    const { session, room, track } = await withCamera();
    fake.captureCamera.mockRejectedValue(
      Object.assign(new Error('gone'), { name: 'NotFoundError' }),
    );

    await session.switchCamera();

    expect(track.stop).toHaveBeenCalled();
    expect(room.localParticipant.trackPublications.size).toBe(0);
    expect(session.snapshot).toMatchObject({ cameraOn: false, busy: false, cameras: [] });
    expect(session.snapshot.deviceError).toBe('No camera was found.');
  });

  it('ends the next camera when the camera is turned off while it is being swapped in', async () => {
    fake.listCameras.mockResolvedValue(twoCameras);
    const { session, room, track } = await withCamera();
    const next = new fake.FakeMediaTrack({ deviceId: 'cam-b' });
    fake.captureCamera.mockResolvedValue(next);
    const swapping = deferred<undefined>();
    track.replaceGate = swapping.promise;
    const switching = session.switchCamera();
    await vi.waitFor(() => expect(track.replaceTrack).toHaveBeenCalled());

    await session.setCamera(false);
    swapping.resolve(undefined);
    await switching;

    expect(next.stop).toHaveBeenCalled();
    expect(room.localParticipant.trackPublications.size).toBe(0);
    expect(session.snapshot).toMatchObject({ cameraOn: false, busy: false });
  });

  it('ends the next camera when leaving while it is being swapped in', async () => {
    fake.listCameras.mockResolvedValue(twoCameras);
    const { session, track } = await withCamera();
    const next = new fake.FakeMediaTrack({ deviceId: 'cam-b' });
    fake.captureCamera.mockResolvedValue(next);
    const swapping = deferred<undefined>();
    track.replaceGate = swapping.promise;
    const switching = session.switchCamera();
    await vi.waitFor(() => expect(track.replaceTrack).toHaveBeenCalled());

    await session.leave();
    swapping.resolve(undefined);
    await switching;

    expect(next.stop).toHaveBeenCalled();
  });

  it('does not start the previous camera again when the camera was turned off during a failed switch', async () => {
    fake.listCameras.mockResolvedValue(twoCameras);
    const { session } = await withCamera();
    const starting = deferred<InstanceType<typeof fake.FakeMediaTrack>>();
    fake.captureCamera.mockReturnValue(starting.promise);
    const switching = session.switchCamera();
    await vi.waitFor(() => expect(fake.captureCamera).toHaveBeenCalled());

    await session.setCamera(false);
    starting.reject(Object.assign(new Error('busy'), { name: 'NotReadableError' }));
    await switching;

    expect(fake.captureCamera).toHaveBeenCalledTimes(1);
    expect(session.snapshot).toMatchObject({ cameraOn: false, busy: false, deviceError: null });
  });

  it('releases a camera that finishes starting after leaving', async () => {
    fake.listCameras.mockResolvedValue(twoCameras);
    const { session, track } = await withCamera();
    const starting = deferred<InstanceType<typeof fake.FakeMediaTrack>>();
    fake.captureCamera.mockReturnValue(starting.promise);
    const switching = session.switchCamera();
    await vi.waitFor(() => expect(fake.captureCamera).toHaveBeenCalled());

    await session.leave();
    const late = new fake.FakeMediaTrack({ deviceId: 'cam-b' });
    starting.resolve(late);
    await switching;

    expect(late.stop).toHaveBeenCalled();
    expect(track.replaceTrack).not.toHaveBeenCalled();
  });

  it('turns the camera off when the connection drops during a switch', async () => {
    fake.listCameras.mockResolvedValue(twoCameras);
    const { session, room, track } = await withCamera();
    const starting = deferred<InstanceType<typeof fake.FakeMediaTrack>>();
    fake.captureCamera.mockReturnValue(starting.promise);
    const switching = session.switchCamera();
    await vi.waitFor(() => expect(fake.captureCamera).toHaveBeenCalled());

    room.state = 'reconnecting';
    const late = new fake.FakeMediaTrack({ deviceId: 'cam-b' });
    starting.resolve(late);
    await switching;

    expect(late.stop).toHaveBeenCalled();
    expect(track.replaceTrack).not.toHaveBeenCalled();
    expect(room.localParticipant.trackPublications.size).toBe(0);
    expect(session.snapshot.cameraOn).toBe(false);
  });

  it('does not switch with a single camera or while reconnecting', async () => {
    fake.listCameras.mockResolvedValue([builtIn]);
    const { session, room } = await withCamera();
    await session.switchCamera();
    expect(fake.captureCamera).not.toHaveBeenCalled();

    fake.listCameras.mockResolvedValue(twoCameras);
    room.emit('mediaDevicesChanged');
    await vi.waitFor(() => expect(session.snapshot.cameras).toHaveLength(2));
    room.state = 'reconnecting';
    await session.switchCamera();
    expect(fake.captureCamera).not.toHaveBeenCalled();
  });
});

describe('LiveKitMeetingSession end of the session', () => {
  function newSession() {
    const session = new LiveKitMeetingSession({
      serverUrl: 'wss://rtc.example',
      accessToken: 'token',
      participantId: 'me',
      displayName: 'Me',
    });
    return { session, room: fake.FakeRoom.last };
  }

  it('stays "left" when a connection still in progress fails after leaving', async () => {
    const { session, room } = newSession();
    const connecting = deferred<undefined>();
    room.connect.mockReturnValueOnce(connecting.promise);
    const connected = session.connect();

    await session.leave();
    connecting.reject(new Error('client initiated disconnect'));
    await connected;

    expect(session.snapshot).toMatchObject({ status: 'disconnected', endReason: 'left' });
  });

  it('disconnects a connection that completes after leaving, and starts no device', async () => {
    const session = new LiveKitMeetingSession(
      {
        serverUrl: 'wss://rtc.example',
        accessToken: 'token',
        participantId: 'me',
        displayName: 'Me',
      },
      { microphone: true, camera: false },
    );
    const room = fake.FakeRoom.last;
    const connecting = deferred<undefined>();
    room.connect.mockImplementationOnce(() =>
      connecting.promise.then(() => {
        room.state = 'connected';
      }),
    );
    const connected = session.connect();

    await session.leave();
    connecting.resolve(undefined);
    await connected;

    expect(room.disconnect).toHaveBeenCalledTimes(2);
    expect(fake.captureTracks).not.toHaveBeenCalled();
    expect(session.snapshot.endReason).toBe('left');
  });

  it('never connects again after a failed connection', async () => {
    const { session, room } = newSession();
    room.connect.mockRejectedValueOnce(new Error('could not establish signal connection'));

    await session.connect();
    await session.connect();

    expect(room.connect).toHaveBeenCalledTimes(1);
    expect(session.snapshot.endReason).toBe('failed');
  });

  it('leaves without an error when the server cannot be told', async () => {
    const { session, room } = newSession();
    await session.connect();
    room.disconnect.mockRejectedValueOnce(new Error('signal closed'));

    await expect(session.leave()).resolves.toBeUndefined();

    expect(session.snapshot).toMatchObject({ status: 'disconnected', endReason: 'left' });
  });

  it('keeps the "turn on sound" state when the browser still refuses playback', async () => {
    const { session, room } = newSession();
    await session.connect();
    room.canPlaybackAudio = false;
    room.startAudio.mockRejectedValueOnce(new DOMException('not allowed', 'NotAllowedError'));

    await expect(session.startAudio()).resolves.toBeUndefined();

    expect(session.snapshot.canPlayAudio).toBe(false);
  });

  it('keeps the first end reason', async () => {
    const { session, room } = newSession();
    await session.connect();
    room.state = 'disconnected';
    room.emit('disconnected', DisconnectReason.ROOM_DELETED);
    expect(session.snapshot.endReason).toBe('ended');

    await session.leave(); // the view closing afterwards

    expect(session.snapshot.endReason).toBe('ended');
  });
});

describe('snapshot notifications', () => {
  function remote(name: string) {
    return { identity: `id-${name}`, name, isSpeaking: false, trackPublications: new Map() };
  }

  it('room events that change nothing visible keep the snapshot and notify nobody', async () => {
    const { session, room } = await connectedSession();
    const bob = remote('Bob');
    room.remoteParticipants.set(bob.identity, bob);
    room.emit('participantConnected');
    let notified = 0;
    session.subscribe(() => notified++);
    const before = session.snapshot;

    for (let i = 0; i < 50; i++) room.emit('activeSpeakersChanged');
    room.emit('trackSubscriptionStatusChanged');
    room.emit('audioPlaybackStatusChanged');

    expect(notified).toBe(0);
    expect(session.snapshot).toBe(before);
  });

  it('a change replaces only what changed: one notification, other participants kept', async () => {
    const { session, room } = await connectedSession();
    const bob = remote('Bob');
    room.remoteParticipants.set(bob.identity, bob);
    room.emit('participantConnected');
    let notified = 0;
    session.subscribe(() => notified++);
    const [me, bobBefore] = session.snapshot.participants;

    bob.isSpeaking = true;
    room.emit('activeSpeakersChanged');

    expect(notified).toBe(1);
    const [meAfter, bobAfter] = session.snapshot.participants;
    expect(meAfter).toBe(me);
    expect(bobAfter).not.toBe(bobBefore);
    expect(bobAfter?.isSpeaking).toBe(true);
  });
});

describe('LiveKitMeetingSession diagnostics', () => {
  function recording() {
    const events: { name: string; outcome?: string; durationMs?: number; attributes?: object }[] =
      [];
    const close = vi.fn();
    return {
      events,
      diagnostics: { record: (event: (typeof events)[0]) => events.push(event), close },
    };
  }

  async function diagnosedSession() {
    const { events, diagnostics } = recording();
    const session = new LiveKitMeetingSession(
      {
        serverUrl: 'wss://rtc.example',
        accessToken: 'token',
        participantId: 'me',
        displayName: 'Me',
      },
      undefined,
      diagnostics,
    );
    await session.connect();
    return { session, room: fake.FakeRoom.last, events, diagnostics };
  }

  it('reports connecting, the room size and how a reconnection went', async () => {
    const { room, events } = await diagnosedSession();

    room.emit('signalReconnecting');
    room.emit('reconnecting');
    room.emit('reconnected');

    expect(events.map((event) => event.name)).toEqual([
      'session.connect',
      'participants.changed',
      'session.reconnecting',
      'session.reconnecting',
      'session.reconnected',
    ]);
    expect(events[0]).toMatchObject({ outcome: 'ok', durationMs: expect.any(Number) });
    expect(events[1]?.attributes).toEqual({ participants: 1 });
    expect(events[4]).toMatchObject({
      attributes: { scope: 'full' },
      durationMs: expect.any(Number),
    });
  });

  it('reports a failed connection with its kind only', async () => {
    const { events, diagnostics } = recording();
    const session = new LiveKitMeetingSession(
      {
        serverUrl: 'wss://rtc.example',
        accessToken: 'token',
        participantId: 'me',
        displayName: 'Me',
      },
      undefined,
      diagnostics,
    );
    fake.FakeRoom.last.connect.mockRejectedValueOnce(
      new Error('room is full at wss://rtc.example'),
    );

    await session.connect();

    expect(events[0]).toMatchObject({
      name: 'session.connect',
      outcome: 'failed',
      attributes: { failure: 'full' },
    });
    expect(JSON.stringify(events)).not.toContain('rtc.example');
    expect(diagnostics.close).toHaveBeenCalledOnce();
  });

  it('reports why a device did not start, and when it is turned off', async () => {
    const { session, events } = await diagnosedSession();
    fake.captureTracks.mockRejectedValueOnce(permissionDenied());
    await session.setMicrophone(true);
    fake.captureTracks.mockResolvedValueOnce([new fake.FakeTrack('camera')]);
    await session.setCamera(true);
    await session.setCamera(false);

    expect(events.filter((event) => event.name.startsWith('device.'))).toEqual([
      expect.objectContaining({
        name: 'device.start',
        outcome: 'denied',
        attributes: { device: 'microphone' },
      }),
      expect.objectContaining({
        name: 'device.start',
        outcome: 'ok',
        attributes: { device: 'camera' },
      }),
      { name: 'device.stop', attributes: { device: 'camera' } },
    ]);
  });

  it('reports only the own connection quality', async () => {
    const { room, events } = await diagnosedSession();

    room.emit('connectionQualityChanged', 'poor', { identity: 'someone else' });
    room.emit('connectionQualityChanged', 'poor', room.localParticipant);

    expect(events.filter((event) => event.name === 'connection.quality')).toEqual([
      { name: 'connection.quality', attributes: { quality: 'poor' } },
    ]);
  });

  it('samples each media path from its own connection, one sample at a time', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
    try {
      const { room, events } = await diagnosedSession();
      // Chrome names the entries of both connections alike: T1, CP1, L1.
      const connection = (rtt: number, candidateType: string) => [
        { id: 'T1', type: 'transport', selectedCandidatePairId: 'CP1' },
        { id: 'CP1', type: 'candidate-pair', localCandidateId: 'L1', currentRoundTripTime: rtt },
        { id: 'L1', type: 'local-candidate', candidateType, protocol: 'udp' },
      ];
      const report = (entries: object[]) => new Map(entries.map((entry, i) => [String(i), entry]));
      let answer: (value: Map<string, object>) => void = () => undefined;
      const sending = vi.fn(
        () => new Promise<Map<string, object>>((resolve) => (answer = resolve)),
      );
      room.localParticipant.trackPublications.set('TR_L', {
        source: 'microphone',
        isMuted: false,
        track: { getRTCStatsReport: sending } as never,
      });
      room.remoteParticipants.set('them', {
        trackPublications: new Map([
          [
            'TR_R',
            {
              track: {
                getRTCStatsReport: () =>
                  Promise.resolve(
                    report([
                      ...connection(0.015, 'host'),
                      { id: 'I1', type: 'inbound-rtp', packetsReceived: 90, packetsLost: 10 },
                    ]),
                  ),
              },
            },
          ],
        ]),
      });

      vi.advanceTimersByTime(10_000);
      vi.advanceTimersByTime(10_000); // the first sample still waits: no second one
      answer(report(connection(0.08, 'relay')));
      for (let i = 0; i < 10; i++) await Promise.resolve();

      expect(sending).toHaveBeenCalledOnce();
      expect(events.filter((event) => event.name === 'media.stats')).toEqual([
        {
          name: 'media.stats',
          attributes: {
            path: 'publish',
            rttMs: 80,
            candidate: 'relay',
            transport: 'udp',
            relay: 'none',
          },
        },
        {
          name: 'media.stats',
          attributes: {
            path: 'subscribe',
            rttMs: 15,
            candidate: 'host',
            transport: 'udp',
            relay: 'none',
            receiveLossPercent: 10,
          },
        },
      ]);
    } finally {
      vi.useRealTimers();
    }
  });

  it('reports the end once, with the reason the view shows, and sends what is left', async () => {
    const { session, room, events, diagnostics } = await diagnosedSession();

    room.state = 'disconnected';
    room.emit('disconnected', DisconnectReason.SIGNAL_CLOSE);
    await session.leave();

    expect(events.filter((event) => event.name === 'session.disconnected')).toEqual([
      { name: 'session.disconnected', attributes: { reason: 'connection_lost' } },
    ]);
    expect(diagnostics.close).toHaveBeenCalledOnce();
  });
});
