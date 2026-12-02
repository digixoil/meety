import {
  ConnectionError,
  ConnectionState,
  createLocalTracks,
  DisconnectReason,
  type LocalTrack,
  type Participant,
  RemoteParticipant,
  Room,
  RoomEvent,
  Track,
  type TrackPublication,
} from 'livekit-client';
import { stableMediaRef } from './mediaRefs';
import {
  describeDeviceError,
  initialSnapshot,
  type EndReason,
  type JoinParameters,
  type MediaRef,
  type MeetingSession,
  type MeetingSnapshot,
  type ParticipantView,
} from './session';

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
  private readonly join: JoinParameters;

  constructor(join: JoinParameters) {
    this.join = join;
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
    try {
      // Connect only: no audio or video is captured here.
      await this.room.connect(this.join.serverUrl, this.join.accessToken, { autoSubscribe: true });
      this.refresh();
    } catch (error) {
      this.patch({ status: 'disconnected', endReason: connectFailure(error) });
    }
  }

  async leave(): Promise<void> {
    this.leaving = true;
    this.closed = true;
    try {
      await this.room.disconnect(true);
    } finally {
      this.patch({ status: 'disconnected', endReason: 'left' });
    }
  }

  setMicrophone(on: boolean): Promise<void> {
    return this.toggle(Track.Source.Microphone, on, 'microphone');
  }

  setCamera(on: boolean): Promise<void> {
    return this.toggle(Track.Source.Camera, on, 'camera');
  }

  async setScreenShare(on: boolean): Promise<void> {
    if (!on) return this.stopSources(Track.Source.ScreenShare, Track.Source.ScreenShareAudio);
    if (!this.canStart()) return;
    this.patch({ busy: true, deviceError: null });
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
      if (this.canPublish()) {
        const published: LocalTrack[] = [];
        try {
          for (const track of pending) {
            await this.room.localParticipant.publishTrack(track);
            published.push(track);
          }
        } catch (error) {
          await this.release(...published);
          throw error;
        }
        if (this.canPublish()) pending = [];
      }
    } catch (error) {
      if (!this.closed) this.patch({ deviceError: describeDeviceError(error, 'screen') });
    } finally {
      await this.release(...pending);
      this.patch({ busy: false });
      this.refresh();
    }
  }

  async startAudio(): Promise<void> {
    await this.room.startAudio();
    this.refresh();
  }

  clearDeviceError(): void {
    this.patch({ deviceError: null });
  }

  /** Turning a device on needs a live connection and no other device operation in flight;
   * turning it off never does (see stopSources). */
  private async toggle(
    source: Track.Source.Microphone | Track.Source.Camera,
    on: boolean,
    device: 'microphone' | 'camera',
  ) {
    if (!on) return this.stopSources(source);
    if (!this.canStart()) return;
    this.patch({ busy: true, deviceError: null });
    // Acquired but not owned by a publication: released in finally unless publishing succeeds
    // while the session is still live (a late permission answer after leaving is discarded).
    let pending: LocalTrack | undefined;
    try {
      [pending] = await createLocalTracks(
        source === Track.Source.Microphone
          ? { audio: true, video: false }
          : { audio: false, video: true },
      );
      if (pending && this.canPublish()) {
        await this.room.localParticipant.publishTrack(pending, { source });
        if (this.canPublish()) pending = undefined;
      }
    } catch (error) {
      if (!this.closed) this.patch({ deviceError: describeDeviceError(error, device) });
    } finally {
      await this.release(...(pending ? [pending] : []));
      this.patch({ busy: false });
      this.refresh();
    }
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
    const tracks = [...this.room.localParticipant.trackPublications.values()]
      .filter((publication) => sources.includes(publication.source) && publication.track)
      .map((publication) => publication.track as LocalTrack);
    await this.release(...tracks);
  }

  /** Unpublishes (when published) and stops each track; failures are swallowed so every track
   * is attempted and the device is released even when the server cannot be told. */
  private async release(...tracks: LocalTrack[]) {
    if (tracks.length === 0) return;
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
    this.patch({
      status: 'disconnected',
      endReason: this.leaving ? 'left' : disconnectReason(reason),
    });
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
    const participants = [local, ...room.remoteParticipants.values()].map((participant) =>
      view(participant),
    );
    this.patch({
      status: this.state.endReason ? 'disconnected' : status,
      participants,
      microphoneOn: hasLiveTrack(local.trackPublications.values(), Track.Source.Microphone),
      cameraOn: hasLiveTrack(local.trackPublications.values(), Track.Source.Camera),
      screenOn: hasLiveTrack(local.trackPublications.values(), Track.Source.ScreenShare),
      canPlayAudio: room.canPlaybackAudio,
    });
  }

  private patch(change: Partial<MeetingSnapshot>) {
    this.state = { ...this.state, ...change };
    for (const listener of this.listeners) listener();
  }
}

function hasLiveTrack(publications: Iterable<TrackPublication>, source: Track.Source): boolean {
  for (const publication of publications) {
    if (publication.source === source && isLive(publication)) return true;
  }
  return false;
}

/** A track counts as on only while it captures: a stopped or ended track is off even while its
 * publication still exists (for example during a reconnect). */
function isLive(publication: TrackPublication): boolean {
  const track = publication.track;
  return !!track && !publication.isMuted && track.mediaStreamTrack?.readyState !== 'ended';
}

function view(participant: Participant): ParticipantView {
  const isLocal = !(participant instanceof RemoteParticipant);
  let camera: MediaRef | null = null;
  let screen: MediaRef | null = null;
  const audio: MediaRef[] = [];
  let microphoneOn = false;
  for (const publication of participant.trackPublications.values()) {
    const track = publication.track;
    if (!track || !isLive(publication)) continue;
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
