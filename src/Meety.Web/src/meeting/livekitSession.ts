import {
  ConnectionError,
  ConnectionState,
  DisconnectReason,
  type LocalTrack,
  type Participant,
  RemoteParticipant,
  Room,
  RoomEvent,
  Track,
  TrackEvent,
  type TrackPublication,
} from 'livekit-client';
import { captureCamera, captureTracks, facingOf, listCameras, type CameraTarget } from './capture';
import { stableMediaRef } from './mediaRefs';
import {
  cameraSwitchMode,
  describeDeviceError,
  deviceStoppedMessage,
  initialSnapshot,
  nextCamera,
  noDevices,
  type CameraChoice,
  type DeviceChoice,
  type EndReason,
  type JoinParameters,
  type MediaRef,
  type MeetingSession,
  type MeetingSnapshot,
  type ParticipantView,
} from './session';

type Device = 'microphone' | 'camera';
type SourceGroup = Device | 'screen';

function groupOf(source: Track.Source): SourceGroup {
  if (source === Track.Source.Microphone) return 'microphone';
  if (source === Track.Source.Camera) return 'camera';
  return 'screen';
}

/** MeetingSession on livekit-client. */
export class LiveKitMeetingSession implements MeetingSession {
  private readonly room = new Room({
    adaptiveStream: true,
    dynacast: true,
    // Unpublishing stops the capture track, releasing camera and microphone.
    stopLocalTrackOnUnpublish: true,
    disconnectOnPageLeave: true,
  });
  private readonly listeners = new Set<() => void>();
  private state: MeetingSnapshot = initialSnapshot;
  private leaving = false;
  /** Set by leave and by a final disconnect: late device results are released, never published. */
  private closed = false;
  /** Bumped by every stop of a source: a start still in flight for it is then stale, and what it
   * acquires or publishes afterwards is released instead of kept (a stop always wins). */
  private readonly generations: Record<SourceGroup, number> = {
    microphone: 0,
    camera: 0,
    screen: 0,
  };
  /** While a camera switch runs, the stopped camera still counts as on (no flicker to "off"). */
  private switching = false;
  /** Phones: the page has been hidden long enough that the camera should be paused for the
   * others (set by the timer, cleared when the page is visible). */
  private backgroundPause = false;
  private pauseTimer: ReturnType<typeof setTimeout> | undefined;
  /** The camera track this session muted for the background; only this track is ever unmuted
   * by the background logic. */
  private pausedTrack: LocalTrack | null = null;
  /** One background mute or unmute at a time; a change meanwhile is applied afterwards. */
  private reconciling = false;
  private reconcileAgain = false;
  /** Numbers the camera listings: only the newest one is applied (listings can overlap). */
  private listing = 0;
  private readonly join: JoinParameters;
  private readonly devicesOnJoin: DeviceChoice;

  constructor(join: JoinParameters, devicesOnJoin: DeviceChoice = noDevices) {
    this.join = join;
    this.devicesOnJoin = devicesOnJoin;
    const update = () => this.refresh();
    this.room
      .on(RoomEvent.ConnectionStateChanged, update)
      .on(RoomEvent.ParticipantConnected, update)
      .on(RoomEvent.ParticipantDisconnected, update)
      .on(RoomEvent.ParticipantNameChanged, update)
      .on(RoomEvent.TrackPublished, update)
      .on(RoomEvent.TrackUnpublished, update)
      .on(RoomEvent.TrackSubscribed, update)
      .on(RoomEvent.TrackUnsubscribed, update)
      .on(RoomEvent.TrackSubscriptionStatusChanged, update)
      .on(RoomEvent.TrackMuted, update)
      .on(RoomEvent.TrackUnmuted, update)
      .on(RoomEvent.LocalTrackPublished, update)
      .on(RoomEvent.LocalTrackUnpublished, update)
      .on(RoomEvent.ActiveSpeakersChanged, update)
      .on(RoomEvent.AudioPlaybackStatusChanged, update)
      .on(RoomEvent.LocalTrackUnpublished, (publication: TrackPublication) => {
        // Screen video gone (app button, browser's "stop sharing", failure): its audio goes too.
        if (publication.source === Track.Source.ScreenShare) {
          void this.stopSources(Track.Source.ScreenShareAudio);
        }
      })
      // The SDK lists devices itself on a device change; cameras are re-listed only while on.
      .on(RoomEvent.MediaDevicesChanged, () => void this.updateCameras())
      .on(RoomEvent.Disconnected, (reason?: DisconnectReason) => this.ended(reason));
  }

  get snapshot(): MeetingSnapshot {
    return this.state;
  }

  subscribe(listener: () => void): () => void {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }

  async connect(): Promise<void> {
    // Single-use: a session that has left or ended never connects again (a rejoin gets a new one).
    if (this.closed) return;
    try {
      // Connect only: no audio or video is captured here.
      await this.room.connect(this.join.serverUrl, this.join.accessToken, { autoSubscribe: true });
    } catch (error) {
      // A failed connection ends the session for good. When it failed because the visitor left
      // meanwhile, leaving is the reason, not the failure.
      if (!this.closed) this.finish(connectFailure(error));
      this.closed = true;
      return;
    }
    if (this.closed) {
      // Left while connecting, and the connection completed anyway: close it again.
      await this.room.disconnect(true).catch(() => undefined);
      return;
    }
    document.addEventListener('visibilitychange', this.onVisibility);
    this.refresh();
    // Devices switched on before joining start now, after the connection exists.
    if (this.devicesOnJoin.microphone || this.devicesOnJoin.camera) {
      await this.start(this.devicesOnJoin);
    }
  }

  /** Leaves and releases every local device. Never rejects: when the server cannot be told, the
   * devices are stopped here anyway. */
  async leave(): Promise<void> {
    this.leaving = true;
    this.closed = true;
    try {
      await this.room.disconnect(true);
    } catch {
      for (const publication of this.room.localParticipant.trackPublications.values()) {
        publication.track?.stop();
      }
    } finally {
      this.finish('left');
    }
  }

  setMicrophone(on: boolean): Promise<void> {
    return on
      ? this.start({ microphone: true, camera: false })
      : this.stopSources(Track.Source.Microphone);
  }

  setCamera(on: boolean): Promise<void> {
    return on
      ? this.start({ microphone: false, camera: true })
      : this.stopSources(Track.Source.Camera);
  }

  async switchCamera(cameraId?: string): Promise<void> {
    const track = this.localTrack(Track.Source.Camera);
    if (!track || !this.canStart()) return;
    const previous = track.mediaStreamTrack;
    const previousId = previous.getSettings().deviceId;
    const target = this.switchTarget(cameraId, previousId);
    if (!target) return;
    // The switch is stale once the camera is turned off, the session leaves or the connection
    // drops: from then on nothing it starts may keep running, and it never falls back.
    const generation = this.generations.camera;
    const current = () =>
      this.canPublish() && this.generations.camera === generation && this.owns(track);
    this.switching = true;
    this.patch({ busy: true, deviceError: null });
    try {
      // Phones open one camera at a time: the current one stops first, and its light goes off.
      // A track stopped by the page fires no "ended", so this is not taken for a lost device.
      previous.stop();
      try {
        await this.replaceCamera(track, target, current);
      } catch (error) {
        if (!current()) {
          await this.dropStaleCamera(track);
          return;
        }
        // Back to the camera that was in use; if even that fails, the camera goes off.
        try {
          if (!previousId) throw error;
          await this.replaceCamera(track, { deviceId: previousId }, current);
          this.patch({
            deviceError: 'That camera could not be started. You are still on the previous one.',
          });
        } catch (restoreError) {
          await this.release(track);
          this.patch({ deviceError: describeDeviceError(restoreError, 'camera') });
        }
      }
    } finally {
      this.switching = false;
      this.patch({ busy: false });
      this.refresh();
      // The page may have been hidden or shown during the switch: apply that now.
      void this.reconcileCamera();
      await this.updateCameras();
    }
  }

  async setScreenShare(on: boolean): Promise<void> {
    if (!on) return this.stopSources(Track.Source.ScreenShare, Track.Source.ScreenShareAudio);
    if (!this.canStart()) return;
    this.patch({ busy: true, deviceError: null });
    const generation = this.generations.screen;
    const current = () => this.canPublish() && this.generations.screen === generation;
    // Tracks acquired but not (yet) owned by a publication; released unless all are published.
    let pending: LocalTrack[] = [];
    try {
      pending = await this.room.localParticipant.createScreenTracks({
        audio: true,
        selfBrowserSurface: 'exclude',
      });
      // The share is one operation: video and its audio are published together or not at all.
      // The browser's own "stop sharing" ends the video track; LiveKit then unpublishes it, and
      // the LocalTrackUnpublished handler stops the screen audio with it.
      // A stop (button, browser, leave) during any step makes the whole share stale.
      if (current()) {
        const published: LocalTrack[] = [];
        try {
          for (const track of pending) {
            if (!current()) break;
            await this.room.localParticipant.publishTrack(track);
            published.push(track);
          }
        } catch (error) {
          await this.release(...published);
          throw error;
        }
        if (current() && published.length === pending.length) pending = [];
      }
    } catch (error) {
      if (!this.closed) this.patch({ deviceError: describeDeviceError(error, 'screen') });
    } finally {
      await this.release(...pending);
      this.patch({ busy: false });
      this.refresh();
    }
  }

  /** Called from a click; when the browser still refuses, "Turn on sound" stays. Never rejects. */
  async startAudio(): Promise<void> {
    try {
      await this.room.startAudio();
    } catch {
      // Still blocked: canPlayAudio stays false.
    }
    this.refresh();
  }

  clearDeviceError(): void {
    this.patch({ deviceError: null });
  }

  /** Starts the requested devices with one permission request and publishes them. Needs a live
   * connection and no other device operation in flight; turning a device off never does (see
   * stopSources). When starting both fails, each is tried on its own, so one missing or blocked
   * device does not keep the other off, and each failure gets its own message. */
  private async start(request: DeviceChoice) {
    if (!this.canStart()) return;
    this.patch({ busy: true, deviceError: null });
    const started = { ...this.generations };
    const current = (device: Device) =>
      this.canPublish() && this.generations[device] === started[device];
    const deviceOf = (track: LocalTrack): Device =>
      track.kind === Track.Kind.Audio ? 'microphone' : 'camera';
    const errors: string[] = [];
    // Acquired but not owned by a publication: released in finally unless publishing succeeds
    // while the session is still live (a late permission answer after leaving is discarded).
    let pending: LocalTrack[] = [];
    try {
      try {
        pending = await captureTracks(request);
      } catch (error) {
        if (!(request.microphone && request.camera)) throw error;
        for (const device of ['microphone', 'camera'] as const) {
          // Not asked again once turned off, left, or the connection is gone.
          if (!current(device)) continue;
          try {
            pending.push(
              ...(await captureTracks({
                microphone: device === 'microphone',
                camera: device === 'camera',
              })),
            );
          } catch (single) {
            errors.push(describeDeviceError(single, device) ?? '');
          }
        }
      }
      const published: LocalTrack[] = [];
      for (const track of pending) {
        const device = deviceOf(track);
        if (!current(device)) continue; // turned off meanwhile: released below
        try {
          track.on(TrackEvent.Ended, () => void this.lost(track, device));
          await this.room.localParticipant.publishTrack(track, {
            source: device === 'microphone' ? Track.Source.Microphone : Track.Source.Camera,
          });
          published.push(track);
        } catch (error) {
          errors.push(describeDeviceError(error, device) ?? '');
        }
      }
      // Kept only when still wanted; anything stale (left, or turned off meanwhile) is released.
      pending = pending.filter((track) => !(published.includes(track) && current(deviceOf(track))));
    } catch (error) {
      errors.push(describeDeviceError(error, request.microphone ? 'microphone' : 'camera') ?? '');
    } finally {
      await this.release(...pending);
      const message = errors.filter(Boolean).join(' ');
      this.patch({ busy: false, ...(message && !this.closed ? { deviceError: message } : {}) });
      this.refresh();
      await this.updateCameras();
    }
  }

  /** A microphone or camera track ended without the page stopping it: the device was unplugged or
   * access was withdrawn. It is turned off with a message, never restarted on another device. */
  private async lost(track: LocalTrack, device: Device) {
    if (this.closed || !this.owns(track)) return;
    await this.release(track);
    if (!this.closed) this.patch({ deviceError: deviceStoppedMessage(device) });
  }

  /** Starts the target camera and swaps it into the published track, checking after each step
   * that the switch is still current. The SDK makes the new camera the track's own only after the
   * swap completes, so a stop or leave during the swap stops the old camera: the new one is
   * stopped here instead of being left running. */
  private async replaceCamera(track: LocalTrack, target: CameraTarget, current: () => boolean) {
    const replacement = await captureCamera(target);
    if (!current()) {
      replacement.stop();
      await this.dropStaleCamera(track);
      return;
    }
    try {
      await track.replaceTrack(replacement, { userProvidedTrack: true });
    } catch (error) {
      replacement.stop();
      throw error;
    }
    if (!current()) {
      replacement.stop();
      await this.dropStaleCamera(track);
    }
  }

  /** After a stale switch: when only the connection dropped, the stopped camera must not stay
   * published; it goes off (turning it on starts afresh). Left or turned off: nothing to do. */
  private async dropStaleCamera(track: LocalTrack) {
    if (!this.closed && this.owns(track)) await this.release(track);
  }

  private switchTarget(
    cameraId: string | undefined,
    currentId: string | undefined,
  ): CameraTarget | null {
    if (cameraId) return cameraId === currentId ? null : { deviceId: cameraId };
    const facing = this.state.cameraFacing;
    if (facing && cameraSwitchMode(this.state) === 'flip') {
      return { facingMode: facing === 'user' ? 'environment' : 'user' };
    }
    const next = nextCamera({ ...this.state, activeCameraId: currentId ?? null });
    return next && next.id !== currentId ? { deviceId: next.id } : null;
  }

  /** Lists the cameras while the camera is on (never before: see the consent rules). */
  private async updateCameras() {
    const track = this.localTrack(Track.Source.Camera);
    if (!track || this.closed || this.switching) return;
    const listing = ++this.listing;
    let cameras: CameraChoice[] = [];
    try {
      cameras = await listCameras();
    } catch {
      // Not listed: switching is not offered, the camera keeps running.
    }
    // Applied only when no newer listing started and nothing changed the camera meanwhile.
    if (listing !== this.listing || this.closed || this.switching) return;
    const current = this.localTrack(Track.Source.Camera);
    if (current !== track || !this.state.cameraOn) return;
    this.patch({
      cameras,
      activeCameraId: track.mediaStreamTrack.getSettings().deviceId ?? null,
      cameraFacing: facingOf(track.mediaStreamTrack),
    });
  }

  /** Phones stop sending the own camera while the page is in the background: the SDK disables
   * the picture (`enabled = false`) after 5 s hidden, and the browser may stop the capture too.
   * The others would see a black picture. So after the same 5 s the camera is paused for them
   * (muted publication: they see the initials), and resumed when the page is visible again. It
   * stays held and on for the user throughout: nothing is captured anew. For tracks the
   * application provides, the SDK's mute and unmute neither stop nor restart the camera. The SDK
   * resumes only tracks it captured itself, so the picture is also enabled again here.
   *
   * Pausing and resuming wait for the SDK; the page can be hidden or shown again, the camera
   * turned off, switched or lost, and the meeting left meanwhile. So one step runs at a time,
   * and each step decides from the state at that moment (`reconcileCamera`). */
  private readonly onVisibility = () => {
    if (this.closed) return;
    if (document.visibilityState === 'hidden') {
      if (!isMobileBrowser() || this.pauseTimer !== undefined) return;
      this.pauseTimer = setTimeout(() => {
        this.pauseTimer = undefined;
        this.backgroundPause = true;
        void this.reconcileCamera();
      }, backgroundPauseMs);
      return;
    }
    clearTimeout(this.pauseTimer);
    this.pauseTimer = undefined;
    this.backgroundPause = false;
    void this.reconcileCamera();
  };

  /** Brings the camera to what the page's visibility asks for, one step at a time. */
  private async reconcileCamera() {
    if (this.reconciling) {
      this.reconcileAgain = true;
      return;
    }
    this.reconciling = true;
    try {
      do {
        this.reconcileAgain = false;
        await this.reconcileStep();
      } while (this.reconcileAgain && !this.closed);
    } finally {
      this.reconciling = false;
    }
  }

  /** One step: pause, resume, or (on return) enable the picture again. After each wait it checks
   * that the session, the camera's generation (a stop or a lost device bumps it) and the track
   * are still the same; if not, it changes nothing more and the next step looks again. */
  private async reconcileStep() {
    // A camera switch replaces the picture; it reconciles when it ends.
    if (this.switching && !this.closed) return;
    const track = this.localTrack(Track.Source.Camera);
    const usable = !this.closed && !!track && this.owns(track) && isLiveTrack(track);
    // The paused track is no longer the session's running camera (off, lost, left): forget it.
    // It is never unmuted then, and nothing is captured again.
    if (this.pausedTrack && (!usable || this.pausedTrack !== track)) {
      this.pausedTrack = null;
      this.refresh();
    }
    if (!track || !usable) return;
    const hidden = document.visibilityState === 'hidden';
    const wantPaused = this.backgroundPause && hidden;
    const generation = this.generations.camera;
    const current = () =>
      !this.closed && this.generations.camera === generation && this.owns(track);

    if (wantPaused && !this.pausedTrack) {
      this.pausedTrack = track;
      this.refresh();
      try {
        await track.mute();
      } catch {
        // The picture is disabled anyway; the others may see it black until the return.
      }
      if (!current()) this.pausedTrack = null;
      this.refresh();
      this.reconcileAgain = true; // the page may be visible again by now
      return;
    }
    if (!wantPaused && this.pausedTrack) {
      try {
        if (track.isMuted) await track.unmute();
      } catch {
        // Below: the picture is enabled locally in any case.
      }
      if (current() && !this.closed) {
        this.pausedTrack = null;
        if (document.visibilityState === 'visible') enablePicture(track);
      } else {
        this.pausedTrack = null;
      }
      this.refresh();
      this.reconcileAgain = true; // the page may be hidden again by now
      return;
    }
    // Visible and not paused by this session: the SDK may still have disabled the picture.
    if (!hidden && !this.pausedTrack && !track.isMuted) enablePicture(track);
  }

  private clearPause() {
    clearTimeout(this.pauseTimer);
    this.pauseTimer = undefined;
    this.backgroundPause = false;
    this.pausedTrack = null;
  }

  private localTrack(source: Track.Source): LocalTrack | undefined {
    for (const publication of this.room.localParticipant.trackPublications.values()) {
      if (publication.source === source && publication.track)
        return publication.track as LocalTrack;
    }
    return undefined;
  }

  private owns(track: LocalTrack): boolean {
    for (const publication of this.room.localParticipant.trackPublications.values()) {
      if (publication.track === track) return true;
    }
    return false;
  }

  private canStart(): boolean {
    return !this.closed && !this.state.busy && this.room.state === ConnectionState.Connected;
  }

  private canPublish(): boolean {
    return !this.closed && this.room.state === ConnectionState.Connected;
  }

  /** Stops local capture at once, whatever the connection or another operation is doing: the
   * SDK stops the track and drops the publication before it negotiates with the server, so a
   * reconnect cannot republish (and restart) it. Never throws. */
  private async stopSources(...sources: Track.Source[]) {
    for (const source of sources) this.generations[groupOf(source)]++;
    if (sources.includes(Track.Source.Camera)) this.pausedTrack = null;
    const tracks = [...this.room.localParticipant.trackPublications.values()]
      .filter((publication) => sources.includes(publication.source) && publication.track)
      .map((publication) => publication.track as LocalTrack);
    await this.release(...tracks);
  }

  /** Unpublishes (when published) and stops each track; failures are swallowed so every track
   * is attempted and the device is released even when the server cannot be told. */
  private async release(...tracks: LocalTrack[]) {
    if (tracks.length === 0) return;
    if (this.pausedTrack && tracks.includes(this.pausedTrack)) this.pausedTrack = null;
    const unpublishing = tracks.map((track) =>
      this.room.localParticipant.unpublishTrack(track, true).catch(() => undefined),
    );
    // The SDK stops the track synchronously when the publication exists; an unpublished or
    // still-pending track is stopped here. Both are idempotent.
    for (const track of tracks) track.stop();
    this.refresh();
    await Promise.all(unpublishing);
    this.refresh();
  }

  private ended(reason?: DisconnectReason) {
    this.closed = true;
    this.finish(this.leaving ? 'left' : disconnectReason(reason));
  }

  /** The session is over; the first reason stays (closing the view afterwards does not turn
   * "the meeting ended" into "you left"). */
  private finish(reason: EndReason) {
    document.removeEventListener('visibilitychange', this.onVisibility);
    this.clearPause();
    this.patch({ status: 'disconnected', endReason: this.state.endReason ?? reason });
  }

  private refresh() {
    const room = this.room;
    const status: MeetingSnapshot['status'] =
      room.state === ConnectionState.Connected
        ? 'connected'
        : room.state === ConnectionState.Reconnecting ||
            room.state === ConnectionState.SignalReconnecting
          ? 'reconnecting'
          : room.state === ConnectionState.Connecting
            ? 'connecting'
            : this.state.status === 'connecting'
              ? 'connecting'
              : 'disconnected';
    const local = room.localParticipant;
    const switching = this.switching;
    const participants = [local, ...room.remoteParticipants.values()].map((participant) =>
      view(participant, switching),
    );
    // A camera paused in the background stays on for the user (it resumes on return).
    const cameraOn = hasLiveTrack(
      local.trackPublications.values(),
      Track.Source.Camera,
      switching || this.pausedTrack !== null,
    );
    this.patch({
      status: this.state.endReason ? 'disconnected' : status,
      participants,
      microphoneOn: hasLiveTrack(local.trackPublications.values(), Track.Source.Microphone),
      cameraOn,
      screenOn: hasLiveTrack(local.trackPublications.values(), Track.Source.ScreenShare),
      canPlayAudio: room.canPlaybackAudio,
      // The camera list exists only while the camera is on.
      ...(cameraOn ? {} : { cameras: [], activeCameraId: null, cameraFacing: null }),
    });
  }

  private patch(change: Partial<MeetingSnapshot>) {
    this.state = { ...this.state, ...change };
    for (const listener of this.listeners) listener();
  }
}

function hasLiveTrack(
  publications: Iterable<TrackPublication>,
  source: Track.Source,
  switching = false,
): boolean {
  for (const publication of publications) {
    if (publication.source === source && isLive(publication, switching)) return true;
  }
  return false;
}

/** A track counts as on only while it captures: a stopped or ended track is off even while its
 * publication still exists (for example during a reconnect). The exception is the own camera
 * during a switch: the old camera is stopped on purpose until the next one runs. */
function isLive(publication: TrackPublication, switching = false): boolean {
  const track = publication.track;
  if (!track) return false;
  if (switching && publication.source === Track.Source.Camera) return true;
  if (publication.isMuted) return false;
  return track.mediaStreamTrack?.readyState !== 'ended';
}

function view(participant: Participant, switching: boolean): ParticipantView {
  const isLocal = !(participant instanceof RemoteParticipant);
  let camera: MediaRef | null = null;
  let screen: MediaRef | null = null;
  const audio: MediaRef[] = [];
  let microphoneOn = false;
  for (const publication of participant.trackPublications.values()) {
    const track = publication.track;
    if (!track || !isLive(publication, isLocal && switching)) continue;
    switch (publication.source) {
      case Track.Source.Camera:
        camera = stableMediaRef(track);
        break;
      case Track.Source.ScreenShare:
        screen = stableMediaRef(track);
        break;
      case Track.Source.Microphone:
        microphoneOn = true;
        if (!isLocal) audio.push(stableMediaRef(track));
        break;
      case Track.Source.ScreenShareAudio:
        if (!isLocal) audio.push(stableMediaRef(track));
        break;
      default:
        break;
    }
  }
  return {
    id: participant.identity,
    name: participant.name || 'Guest',
    isLocal,
    isSpeaking: participant.isSpeaking,
    microphoneOn,
    camera,
    screen,
    audio,
  };
}

function disconnectReason(reason?: DisconnectReason): EndReason {
  switch (reason) {
    case DisconnectReason.CLIENT_INITIATED:
      return 'left';
    case DisconnectReason.ROOM_DELETED:
    case DisconnectReason.ROOM_CLOSED:
      return 'ended';
    case DisconnectReason.PARTICIPANT_REMOVED:
      return 'removed';
    case DisconnectReason.DUPLICATE_IDENTITY:
      return 'duplicate';
    case DisconnectReason.JOIN_FAILURE:
      return 'failed';
    default:
      return 'connection-lost';
  }
}

function connectFailure(error: unknown): EndReason {
  const message = error instanceof Error ? error.message.toLowerCase() : '';
  if (message.includes('full') || message.includes('max participants')) return 'full';
  if (
    message.includes('does not exist') ||
    (error instanceof ConnectionError && error.status === 404)
  )
    return 'ended';
  return 'failed';
}

/** Matches the SDK's own test for the browsers whose camera it pauses in the background. */
function isMobileBrowser(): boolean {
  const data = (navigator as Navigator & { userAgentData?: { mobile?: boolean } }).userAgentData;
  return data?.mobile ?? /Tablet|iPad|Mobile|Android|BlackBerry/u.test(navigator.userAgent);
}

/** The SDK disables the own camera's picture after this long in the background (phones). */
const backgroundPauseMs = 5000;

function isLiveTrack(track: LocalTrack): boolean {
  return track.mediaStreamTrack?.readyState === 'live';
}

/** Enables a picture the SDK disabled in the background (never one that is stopped). */
function enablePicture(track: LocalTrack) {
  const media = track.mediaStreamTrack;
  if (media.readyState === 'live' && !media.enabled) media.enabled = true;
}
