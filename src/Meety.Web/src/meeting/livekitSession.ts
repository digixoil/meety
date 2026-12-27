import {
  type ConnectionQuality,
  ConnectionState,
  type DisconnectReason,
  type LocalTrack,
  Room,
  RoomEvent,
  Track,
  TrackEvent,
  type Participant,
  type TrackPublication,
} from 'livekit-client';
import { PendingTracks } from './pendingTracks';
import {
  captureCamera,
  captureMicrophone,
  captureTracks,
  facingOf,
  listCameras,
  listMicrophones,
  type CameraTarget,
} from './capture';
import {
  createDiagnostics,
  deviceFailure,
  type DiagnosticEvent,
  type MeetingDiagnostics,
  noDiagnostics,
} from './diagnostics';
import { connectFailure, disconnectReason } from './endReasons';
import { type MediaPath, type StreamCounters, summarizeStats } from './mediaStats';
import { hasLiveTrack, keepUnchanged, toParticipantView } from './participantProjection';
import {
  cameraSwitchMode,
  browserSharesScreens,
  describeDeviceError,
  cameraNotResumedMessage,
  deviceStoppedMessage,
  initialSnapshot,
  nextCamera,
  noDevices,
  type CameraChoice,
  type DeviceChoice,
  type EndReason,
  type JoinParameters,
  type MeetingSession,
  type MeetingSnapshot,
} from './session';

/** The camera list while the camera is off: one value, so an unchanged snapshot stays the same. */
const noCameras: MeetingSnapshot['cameras'] = [];
const noMicrophones: MeetingSnapshot['microphones'] = [];

type Device = 'microphone' | 'camera';
type SourceGroup = Device | 'screen';

function groupOf(source: Track.Source): SourceGroup {
  if (source === Track.Source.Microphone) return 'microphone';
  if (source === Track.Source.Camera) return 'camera';
  return 'screen';
}

/** MeetingSession on livekit-client. */
export class LiveKitMeetingSession implements MeetingSession {
  readonly canShareScreen = browserSharesScreens();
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
  /** Captured, not yet published: stopped at once by Leave, a final disconnect or a stop. */
  private readonly pending = new PendingTracks();
  /** Numbers the camera listings: only the newest one is applied (listings can overlap). */
  private listing = 0;
  /** While a microphone switch runs, the stopped microphone still counts as on. */
  private microphoneSwitching = false;
  /** Numbers the microphone listings, as for cameras. */
  private microphoneListing = 0;
  private readonly join: JoinParameters;
  private readonly devicesOnJoin: DeviceChoice;
  /** Reports what happens here to the server when it asks for it (see diagnostics.ts). */
  private readonly diagnostics: MeetingDiagnostics;
  /** Since when, and how far, the connection is being restored (null: it is not). */
  private reconnecting: { since: number; scope: 'signal' | 'full' } | null = null;
  private statsTimer: ReturnType<typeof setInterval> | undefined;
  /** Each path's counters at its last sample (see mediaStats.ts). */
  private statsCounters = new Map<MediaPath, StreamCounters>();
  /** A sample still waiting for the browser's statistics: the next one is skipped, not stacked. */
  private sampling = false;
  private endReported = false;

  constructor(
    join: JoinParameters,
    devicesOnJoin: DeviceChoice = noDevices,
    diagnostics?: MeetingDiagnostics,
  ) {
    this.join = join;
    this.devicesOnJoin = devicesOnJoin;
    this.diagnostics =
      diagnostics ?? (join.diagnostics ? createDiagnostics(join.diagnostics) : noDiagnostics);
    const update = () => this.refreshSnapshot();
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
      // The SDK lists devices itself on a device change; cameras and microphones are re-listed
      // only while on. A new device is offered, never switched to by itself.
      .on(RoomEvent.MediaDevicesChanged, () => {
        void this.updateCameras();
        void this.updateMicrophones();
      })
      .on(RoomEvent.SignalReconnecting, () => this.noteReconnecting('signal'))
      .on(RoomEvent.Reconnecting, () => this.noteReconnecting('full'))
      .on(RoomEvent.Reconnected, () => this.noteReconnected())
      .on(RoomEvent.ConnectionQualityChanged, (quality: ConnectionQuality, who: Participant) => {
        if (who === this.room.localParticipant) {
          this.report({ name: 'connection.quality', attributes: { quality } });
        }
      })
      .on(RoomEvent.ParticipantConnected, () => this.reportParticipants())
      .on(RoomEvent.ParticipantDisconnected, () => this.reportParticipants())
      .on(RoomEvent.AudioPlaybackStatusChanged, () =>
        this.report({
          name: 'audio.playback',
          outcome: this.room.canPlaybackAudio ? 'started' : 'blocked',
        }),
      )
      .on(RoomEvent.Disconnected, (reason?: DisconnectReason) => this.handleDisconnected(reason));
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
    const started = performance.now();
    try {
      // Connect only: no audio or video is captured here.
      await this.room.connect(this.join.serverUrl, this.join.accessToken, { autoSubscribe: true });
    } catch (error) {
      // A failed connection ends the session for good. When it failed because the visitor left
      // meanwhile, leaving is the reason, not the failure.
      const reason = connectFailure(error);
      this.report({
        name: 'session.connect',
        outcome: this.closed ? 'cancelled' : 'failed',
        durationMs: performance.now() - started,
        attributes: { failure: reason === 'full' || reason === 'ended' ? reason : 'failed' },
      });
      if (!this.closed) this.endSession(reason);
      this.closed = true;
      return;
    }
    this.report({
      name: 'session.connect',
      outcome: this.closed ? 'cancelled' : 'ok',
      durationMs: performance.now() - started,
    });
    if (this.closed) {
      // Left while connecting, and the connection completed anyway: close it again.
      await this.room.disconnect(true).catch(() => undefined);
      return;
    }
    document.addEventListener('visibilitychange', this.onVisibility);
    this.startStats();
    this.reportParticipants();
    this.refreshSnapshot();
    // Devices switched on before joining start now, after the connection exists.
    if (this.devicesOnJoin.microphone || this.devicesOnJoin.camera) {
      await this.startDevices(this.devicesOnJoin);
    }
  }

  /** Leaves and releases every local device. Never rejects: when the server cannot be told, the
   * devices are stopped here anyway. */
  async leave(): Promise<void> {
    this.leaving = true;
    this.closed = true;
    // Before anything is awaited: a device still waiting for another one's permission stops now.
    this.pending.stop();
    try {
      await this.room.disconnect(true);
    } catch {
      for (const publication of this.room.localParticipant.trackPublications.values()) {
        publication.track?.stop();
      }
    } finally {
      this.endSession('left');
    }
  }

  setMicrophone(on: boolean): Promise<void> {
    return on
      ? this.startDevices({ microphone: true, camera: false })
      : this.stopSources(Track.Source.Microphone);
  }

  setCamera(on: boolean): Promise<void> {
    return on
      ? this.startDevices({ microphone: false, camera: true })
      : this.stopSources(Track.Source.Camera);
  }

  async switchCamera(cameraId?: string): Promise<void> {
    const track = this.localTrackFor(Track.Source.Camera);
    if (!track || !this.canStartDevices()) return;
    const previous = track.mediaStreamTrack;
    const previousId = previous.getSettings().deviceId;
    const target = this.switchTarget(cameraId, previousId);
    if (!target) return;
    // The switch is stale once the camera is turned off, the session leaves or the connection
    // drops: from then on nothing it starts may keep running, and it never falls back.
    const generation = this.generations.camera;
    const current = () =>
      this.canPublish() && this.generations.camera === generation && this.ownsTrack(track);
    this.switching = true;
    this.updateSnapshot({ busy: true, deviceError: null });
    const switchStarted = performance.now();
    let switchOutcome = 'ok';
    try {
      // Phones open one camera at a time: the current one stops first, and its light goes off.
      // A track stopped by the page fires no "ended", so this is not taken for a lost device.
      previous.stop();
      try {
        await this.replaceCapture(track, () => captureCamera(target), current);
      } catch (error) {
        if (!current()) {
          switchOutcome = 'stale';
          await this.dropStale(track);
          return;
        }
        // Back to the camera that was in use; if even that fails, the camera goes off.
        try {
          if (!previousId) throw error;
          await this.replaceCapture(track, () => captureCamera({ deviceId: previousId }), current);
          switchOutcome = 'restored';
          this.updateSnapshot({
            deviceError: 'That camera could not be started.',
          });
        } catch (restoreError) {
          switchOutcome = 'failed';
          await this.releaseTracks(track);
          this.updateSnapshot({ deviceError: describeDeviceError(restoreError, 'camera') });
        }
      }
      if (switchOutcome === 'ok' && !current()) switchOutcome = 'stale';
    } finally {
      this.report({
        name: 'camera.switch',
        outcome: switchOutcome,
        durationMs: performance.now() - switchStarted,
      });
      this.switching = false;
      this.updateSnapshot({ busy: false });
      this.refreshSnapshot();
      // The page may have been hidden or shown during the switch: apply that now.
      void this.reconcileCamera();
      await this.updateCameras();
    }
  }

  async switchMicrophone(microphoneId: string): Promise<void> {
    const track = this.localTrackFor(Track.Source.Microphone);
    if (!track || !this.canStartDevices()) return;
    const previousId = this.state.activeMicrophoneId;
    if (microphoneId === previousId) return;
    // Stale once the microphone is turned off, the session leaves or the connection drops.
    const generation = this.generations.microphone;
    const current = () =>
      this.canPublish() && this.generations.microphone === generation && this.ownsTrack(track);
    this.microphoneSwitching = true;
    this.updateSnapshot({ busy: true, deviceError: null });
    const started = performance.now();
    let outcome = 'ok';
    try {
      // Phones capture one microphone at a time: the current one stops first. A track stopped by
      // the page fires no "ended", so this is not taken for a lost device.
      track.mediaStreamTrack.stop();
      try {
        await this.replaceCapture(track, () => captureMicrophone(microphoneId), current);
      } catch (error) {
        if (!current()) {
          outcome = 'stale';
          await this.dropStale(track);
          return;
        }
        try {
          if (!previousId) throw error;
          await this.replaceCapture(track, () => captureMicrophone(previousId), current);
          outcome = 'restored';
          this.updateSnapshot({ deviceError: 'That microphone could not be started.' });
        } catch (restoreError) {
          outcome = 'failed';
          await this.releaseTracks(track);
          this.updateSnapshot({ deviceError: describeDeviceError(restoreError, 'microphone') });
        }
      }
      if (outcome === 'ok' && !current()) outcome = 'stale';
    } finally {
      this.report({
        name: 'microphone.switch',
        outcome,
        durationMs: performance.now() - started,
      });
      this.microphoneSwitching = false;
      this.updateSnapshot({ busy: false });
      this.refreshSnapshot();
      await this.updateMicrophones();
    }
  }

  async setScreenShare(on: boolean): Promise<void> {
    if (!on) return this.stopSources(Track.Source.ScreenShare, Track.Source.ScreenShareAudio);
    if (!this.canStartDevices()) return;
    this.updateSnapshot({ busy: true, deviceError: null });
    const generation = this.generations.screen;
    const current = () => this.canPublish() && this.generations.screen === generation;
    const shareStarted = performance.now();
    let shareOutcome = 'stale';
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
          await this.releaseTracks(...published);
          throw error;
        }
        if (current() && published.length === pending.length) {
          pending = [];
          shareOutcome = 'ok';
        }
      }
    } catch (error) {
      // Closing the browser's picker is not a failure: the visitor changed their mind.
      const failure = deviceFailure(error);
      shareOutcome = failure === 'denied' ? 'cancelled' : failure;
      if (!this.closed) this.updateSnapshot({ deviceError: describeDeviceError(error, 'screen') });
    } finally {
      this.report({
        name: 'device.start',
        outcome: shareOutcome,
        durationMs: performance.now() - shareStarted,
        attributes: { device: 'screen' },
      });
      await this.releaseTracks(...pending);
      this.updateSnapshot({ busy: false });
      this.refreshSnapshot();
    }
  }

  /** Called from a click; when the browser still refuses, "Turn on sound" stays. Never rejects. */
  async startAudio(): Promise<void> {
    try {
      await this.room.startAudio();
    } catch {
      // Still blocked: canPlayAudio stays false.
    }
    this.refreshSnapshot();
  }

  clearDeviceError(): void {
    this.updateSnapshot({ deviceError: null });
  }

  /** Starts the requested devices with one permission request and publishes them. Needs a live
   * connection and no other device operation in flight; turning a device off never does (see
   * stopSources). When starting both fails, each is tried on its own, so one missing or blocked
   * device does not keep the other off, and each failure gets its own message. */
  private async startDevices(request: DeviceChoice) {
    if (!this.canStartDevices()) return;
    this.updateSnapshot({ busy: true, deviceError: null });
    const started = { ...this.generations };
    const current = (device: Device) =>
      this.canPublish() && this.generations[device] === started[device];
    const deviceOf = (track: LocalTrack): Device =>
      track.kind === Track.Kind.Audio ? 'microphone' : 'camera';
    const errors: string[] = [];
    const devicesStarted = performance.now();
    const failures: Partial<Record<Device, string>> = {};
    // Acquired but not owned by a publication: released in finally unless publishing succeeds
    // while the session is still live (a late permission answer after leaving is discarded).
    let pending: LocalTrack[] = [];
    try {
      try {
        pending = this.pending.hold(await captureTracks(request), deviceOf);
      } catch (error) {
        if (!(request.microphone && request.camera)) throw error;
        for (const device of ['microphone', 'camera'] as const) {
          // Not asked again once turned off, left, or the connection is gone.
          if (!current(device)) continue;
          try {
            pending.push(
              ...this.pending.hold(
                await captureTracks({
                  microphone: device === 'microphone',
                  camera: device === 'camera',
                }),
                deviceOf,
              ),
            );
          } catch (single) {
            failures[device] = deviceFailure(single);
            errors.push(describeDeviceError(single, device) ?? '');
          }
        }
      }
      const published: LocalTrack[] = [];
      for (const track of pending) {
        const device = deviceOf(track);
        if (!current(device)) continue; // turned off meanwhile: released below
        try {
          track.on(TrackEvent.Ended, () => void this.handleDeviceLost(track, device));
          await this.room.localParticipant.publishTrack(track, {
            source: device === 'microphone' ? Track.Source.Microphone : Track.Source.Camera,
          });
          published.push(track);
          this.pending.handOver(track);
        } catch (error) {
          failures[device] = deviceFailure(error);
          errors.push(describeDeviceError(error, device) ?? '');
        }
      }
      // Kept only when still wanted; anything stale (left, or turned off meanwhile) is released.
      pending = pending.filter((track) => !(published.includes(track) && current(deviceOf(track))));
    } catch (error) {
      const device = request.microphone ? 'microphone' : 'camera';
      failures[device] = deviceFailure(error);
      errors.push(describeDeviceError(error, device) ?? '');
    } finally {
      for (const device of ['microphone', 'camera'] as const) {
        if (!request[device]) continue;
        const running = !!this.localTrackFor(
          device === 'microphone' ? Track.Source.Microphone : Track.Source.Camera,
        );
        this.report({
          name: 'device.start',
          outcome: failures[device] ?? (running && current(device) ? 'ok' : 'stale'),
          durationMs: performance.now() - devicesStarted,
          attributes: { device },
        });
      }
      await this.releaseTracks(...pending);
      const message = errors.filter(Boolean).join(' ');
      this.updateSnapshot({
        busy: false,
        ...(message && !this.closed ? { deviceError: message } : {}),
      });
      this.refreshSnapshot();
      await this.updateCameras();
      await this.updateMicrophones();
    }
  }

  /** A microphone or camera track ended without the page stopping it: the device was unplugged or
   * access was withdrawn. It is turned off with a message, never restarted on another device. */
  private async handleDeviceLost(track: LocalTrack, device: Device) {
    if (this.closed || !this.ownsTrack(track)) return;
    this.report({ name: 'device.lost', attributes: { device } });
    await this.releaseTracks(track);
    if (!this.closed) this.updateSnapshot({ deviceError: deviceStoppedMessage(device) });
  }

  /** Starts the target device and swaps it into the published track, checking after each step
   * that the switch is still current. The SDK makes the new capture the track's own only after the
   * swap completes, so a stop or leave during the swap stops the old one: the new one is stopped
   * here instead of being left running. */
  private async replaceCapture(
    track: LocalTrack,
    start: () => Promise<MediaStreamTrack>,
    current: () => boolean,
  ) {
    const replacement = await start();
    if (!current()) {
      replacement.stop();
      await this.dropStale(track);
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
      await this.dropStale(track);
    }
  }

  /** After a stale switch: when only the connection dropped, the stopped device must not stay
   * published; it goes off (turning it on starts afresh). Left or turned off: nothing to do. */
  private async dropStale(track: LocalTrack) {
    if (!this.closed && this.ownsTrack(track)) await this.releaseTracks(track);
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
    const track = this.localTrackFor(Track.Source.Camera);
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
    const current = this.localTrackFor(Track.Source.Camera);
    if (current !== track || !this.state.cameraOn) return;
    this.updateSnapshot({
      cameras,
      activeCameraId: track.mediaStreamTrack.getSettings().deviceId ?? null,
      cameraFacing: facingOf(track.mediaStreamTrack),
    });
  }

  /** Lists the microphones while the microphone is on (never before: see the consent rules). */
  private async updateMicrophones() {
    const track = this.localTrackFor(Track.Source.Microphone);
    if (!track || this.closed || this.microphoneSwitching) return;
    const listing = ++this.microphoneListing;
    let found: Awaited<ReturnType<typeof listMicrophones>> = { microphones: [], activeId: null };
    try {
      found = await listMicrophones(track.mediaStreamTrack);
    } catch {
      // Not listed: choosing is not offered, the microphone keeps running.
    }
    if (listing !== this.microphoneListing || this.closed || this.microphoneSwitching) return;
    if (this.localTrackFor(Track.Source.Microphone) !== track || !this.state.microphoneOn) return;
    this.updateSnapshot({ microphones: found.microphones, activeMicrophoneId: found.activeId });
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
        await this.reconcileCameraStep();
      } while (this.reconcileAgain && !this.closed);
    } finally {
      this.reconciling = false;
    }
  }

  /** One step: pause, resume, or (on return) enable the picture again. After each wait it checks
   * that the session, the camera's generation (a stop or a lost device bumps it) and the track
   * are still the same; if not, it changes nothing more and the next step looks again. */
  private async reconcileCameraStep() {
    // A camera switch replaces the picture; it reconciles when it ends.
    if (this.switching && !this.closed) return;
    const track = this.localTrackFor(Track.Source.Camera);
    const usable = !this.closed && !!track && this.ownsTrack(track) && isLiveTrack(track);
    // The paused track is no longer the session's running camera (off, lost, left): forget it.
    // It is never unmuted then, and nothing is captured again.
    if (this.pausedTrack && (!usable || this.pausedTrack !== track)) {
      this.pausedTrack = null;
      this.refreshSnapshot();
    }
    if (!track || !usable) return;
    const hidden = document.visibilityState === 'hidden';
    const wantPaused = this.backgroundPause && hidden;
    const generation = this.generations.camera;
    const current = () =>
      !this.closed && this.generations.camera === generation && this.ownsTrack(track);

    if (wantPaused && !this.pausedTrack) {
      this.pausedTrack = track;
      this.refreshSnapshot();
      try {
        await track.mute();
        this.report({ name: 'camera.background', outcome: 'paused' });
      } catch {
        // The picture is disabled anyway; the others may see it black until the return.
        this.report({ name: 'camera.background', outcome: 'failed' });
      }
      if (!current()) this.pausedTrack = null;
      this.refreshSnapshot();
      this.reconcileAgain = true; // the page may be visible again by now
      return;
    }
    if (!wantPaused && this.pausedTrack) {
      let resumed = true;
      try {
        if (track.isMuted) await track.unmute();
      } catch {
        resumed = !track.isMuted;
      }
      this.report({ name: 'camera.background', outcome: resumed ? 'resumed' : 'failed' });
      if (current() && !resumed) {
        // Still paused for the others while the button would say "on": turned off with a message
        // instead (not retried, so a failing camera cannot loop). Turning it on starts it afresh.
        await this.stopSources(Track.Source.Camera);
        if (!this.closed) this.updateSnapshot({ deviceError: cameraNotResumedMessage });
      } else {
        this.pausedTrack = null;
        if (current() && document.visibilityState === 'visible') enablePicture(track);
      }
      this.refreshSnapshot();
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

  private report(event: DiagnosticEvent) {
    this.diagnostics.record(event);
  }

  private reportParticipants() {
    this.report({
      name: 'participants.changed',
      attributes: { participants: this.room.remoteParticipants.size + 1 },
    });
  }

  /** The SDK first restores the signal connection; when media fails too, it restores it all. */
  private noteReconnecting(scope: 'signal' | 'full') {
    this.reconnecting = { since: this.reconnecting?.since ?? performance.now(), scope };
    // A full reconnection makes new connections, with new statistics.
    if (scope === 'full') this.statsCounters.clear();
    this.report({ name: 'session.reconnecting', attributes: { scope } });
  }

  private noteReconnected() {
    const reconnecting = this.reconnecting;
    this.reconnecting = null;
    this.report({
      name: 'session.reconnected',
      durationMs: reconnecting ? performance.now() - reconnecting.since : undefined,
      attributes: { scope: reconnecting?.scope ?? 'signal' },
    });
  }

  /** Media statistics every few seconds while connected, when diagnostics are on. */
  private startStats() {
    if (this.diagnostics === noDiagnostics || this.statsTimer !== undefined) return;
    this.statsTimer = setInterval(() => void this.sampleStats(), statsIntervalMs);
  }

  /** One sample per path: local tracks report the publishing connection's statistics, remote
   * tracks the subscribing one's. Never throws: statistics never disturb the meeting. */
  private async sampleStats() {
    if (this.sampling || this.closed || this.room.state !== ConnectionState.Connected) return;
    this.sampling = true;
    try {
      const tracksOf = (
        publications: Iterable<{
          track?: { getRTCStatsReport(): Promise<RTCStatsReport | undefined> };
        }>,
      ) =>
        [...publications].flatMap((publication) => (publication.track ? [publication.track] : []));
      const paths: [MediaPath, ReturnType<typeof tracksOf>][] = [
        ['publish', tracksOf(this.room.localParticipant.trackPublications.values())],
        [
          'subscribe',
          [...this.room.remoteParticipants.values()].flatMap((remote) =>
            tracksOf(remote.trackPublications.values()),
          ),
        ],
      ];
      for (const [path, tracks] of paths) {
        const reports = await Promise.all(
          tracks.map((track) => track.getRTCStatsReport().catch(() => undefined)),
        );
        const present = reports.flatMap((report) => (report ? [report.values()] : []));
        if (this.closed) return;
        if (present.length === 0) {
          this.statsCounters.delete(path);
          continue;
        }
        const { sample, counters } = summarizeStats(
          path,
          present,
          this.statsCounters.get(path) ?? null,
        );
        this.statsCounters.set(path, counters);
        const attributes: Record<string, string | number> = { path };
        for (const [key, value] of Object.entries(sample)) {
          if (value !== undefined) attributes[key] = value;
        }
        this.report({ name: 'media.stats', attributes });
      }
    } catch {
      // A statistics call that fails is skipped; the next sample tries again.
    } finally {
      this.sampling = false;
    }
  }

  private localTrackFor(source: Track.Source): LocalTrack | undefined {
    for (const publication of this.room.localParticipant.trackPublications.values()) {
      if (publication.source === source && publication.track)
        return publication.track as LocalTrack;
    }
    return undefined;
  }

  private ownsTrack(track: LocalTrack): boolean {
    for (const publication of this.room.localParticipant.trackPublications.values()) {
      if (publication.track === track) return true;
    }
    return false;
  }

  private canStartDevices(): boolean {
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
    if (sources.includes(Track.Source.Microphone)) this.pending.stop('microphone');
    if (sources.includes(Track.Source.Camera)) {
      this.pending.stop('camera');
      this.pausedTrack = null;
    }
    const publications = [...this.room.localParticipant.trackPublications.values()].filter(
      (publication) => sources.includes(publication.source) && publication.track,
    );
    for (const device of new Set(publications.map((publication) => groupOf(publication.source)))) {
      this.report({ name: 'device.stop', attributes: { device } });
    }
    await this.releaseTracks(...publications.map((publication) => publication.track as LocalTrack));
  }

  /** Unpublishes (when published) and stops each track; failures are swallowed so every track
   * is attempted and the device is released even when the server cannot be told. */
  private async releaseTracks(...tracks: LocalTrack[]) {
    if (tracks.length === 0) return;
    if (this.pausedTrack && tracks.includes(this.pausedTrack)) this.pausedTrack = null;
    const unpublishing = tracks.map((track) =>
      this.room.localParticipant.unpublishTrack(track, true).catch(() => undefined),
    );
    // The SDK stops the track synchronously when the publication exists; an unpublished or
    // still-pending track is stopped here. Both are idempotent.
    for (const track of tracks) {
      track.stop();
      this.pending.handOver(track);
    }
    this.refreshSnapshot();
    await Promise.all(unpublishing);
    this.refreshSnapshot();
  }

  private handleDisconnected(reason?: DisconnectReason) {
    this.closed = true;
    this.pending.stop();
    this.endSession(this.leaving ? 'left' : disconnectReason(reason));
  }

  /** The session is over; the first reason stays (closing the view afterwards does not turn
   * "the meeting ended" into "you left"). */
  private endSession(reason: EndReason) {
    document.removeEventListener('visibilitychange', this.onVisibility);
    this.clearPause();
    clearInterval(this.statsTimer);
    this.statsTimer = undefined;
    if (!this.endReported) {
      // The first reason only, as the view shows it; then the last report goes out.
      this.endReported = true;
      this.report({
        name: 'session.disconnected',
        attributes: { reason: (this.state.endReason ?? reason).replace('-', '_') },
      });
      this.diagnostics.close();
    }
    this.updateSnapshot({ status: 'disconnected', endReason: this.state.endReason ?? reason });
  }

  /** Rebuilds the snapshot from the room (participants, own devices, status) and notifies. */
  private refreshSnapshot() {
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
    const participants = keepUnchanged(this.state.participants, [
      toParticipantView(local, true, switching || this.microphoneSwitching),
      ...[...room.remoteParticipants.values()].map((remote) =>
        toParticipantView(remote, false, false),
      ),
    ]);
    // A camera paused in the background stays on for the user (it resumes on return).
    const cameraOn = hasLiveTrack(
      local.trackPublications.values(),
      Track.Source.Camera,
      switching || this.pausedTrack !== null,
    );
    const microphoneOn = hasLiveTrack(
      local.trackPublications.values(),
      Track.Source.Microphone,
      this.microphoneSwitching,
    );
    this.updateSnapshot({
      status: this.state.endReason ? 'disconnected' : status,
      participants,
      microphoneOn,
      cameraOn,
      screenOn: hasLiveTrack(local.trackPublications.values(), Track.Source.ScreenShare),
      canPlayAudio: room.canPlaybackAudio,
      // The camera list exists only while the camera is on.
      ...(cameraOn ? {} : { cameras: noCameras, activeCameraId: null, cameraFacing: null }),
      // So does the microphone list.
      ...(microphoneOn ? {} : { microphones: noMicrophones, activeMicrophoneId: null }),
    });
  }

  /** Applies the change and notifies, unless every value is the one already shown: then the
   * snapshot keeps its identity and nobody re-renders. */
  private updateSnapshot(change: Partial<MeetingSnapshot>) {
    const keys = Object.keys(change) as (keyof MeetingSnapshot)[];
    if (keys.every((key) => Object.is(this.state[key], change[key]))) return;
    this.state = { ...this.state, ...change };
    for (const listener of this.listeners) listener();
  }
}

/** Matches the SDK's own test for the browsers whose camera it pauses in the background. */
function isMobileBrowser(): boolean {
  const data = (navigator as Navigator & { userAgentData?: { mobile?: boolean } }).userAgentData;
  return data?.mobile ?? /Tablet|iPad|Mobile|Android|BlackBerry/u.test(navigator.userAgent);
}

/** How often media statistics are sampled while diagnostics are on. */
const statsIntervalMs = 10_000;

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
