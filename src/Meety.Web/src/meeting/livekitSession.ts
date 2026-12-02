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
  private readonly join: JoinParameters;

  constructor(join: JoinParameters) {
    this.join = join;
    const update = () => this.refresh();
    this.room
      .on(RoomEvent.ConnectionStateChanged, update)
      .on(RoomEvent.ParticipantConnected, update)
      .on(RoomEvent.ParticipantDisconnected, update)
      .on(RoomEvent.ParticipantNameChanged, update)
      .on(RoomEvent.TrackSubscribed, update)
      .on(RoomEvent.TrackUnsubscribed, update)
      .on(RoomEvent.TrackMuted, update)
      .on(RoomEvent.TrackUnmuted, update)
      .on(RoomEvent.LocalTrackPublished, update)
      .on(RoomEvent.LocalTrackUnpublished, update)
      .on(RoomEvent.ActiveSpeakersChanged, update)
      .on(RoomEvent.AudioPlaybackStatusChanged, update)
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
    await this.room.disconnect(true);
    this.patch({ status: 'disconnected', endReason: 'left' });
  }

  setMicrophone(on: boolean): Promise<void> {
    return this.toggle(Track.Source.Microphone, on, 'microphone');
  }

  setCamera(on: boolean): Promise<void> {
    return this.toggle(Track.Source.Camera, on, 'camera');
  }

  async setScreenShare(on: boolean): Promise<void> {
    if (this.state.busy) return;
    this.patch({ busy: true, deviceError: null });
    try {
      if (on) {
        const tracks = await this.room.localParticipant.createScreenTracks({
          audio: true,
          selfBrowserSurface: 'exclude',
        });
        for (const track of tracks) {
          // The browser's own "stop sharing" ends the track: unpublish it too.
          track.mediaStreamTrack.addEventListener('ended', () => void this.unpublish(track));
          await this.room.localParticipant.publishTrack(track);
        }
      } else {
        await this.unpublishSources(Track.Source.ScreenShare, Track.Source.ScreenShareAudio);
      }
    } catch (error) {
      this.patch({ deviceError: describeDeviceError(error, 'screen') });
    } finally {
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

  private async toggle(
    source: Track.Source.Microphone | Track.Source.Camera,
    on: boolean,
    device: 'microphone' | 'camera',
  ) {
    if (this.state.busy || this.room.state !== ConnectionState.Connected) return;
    this.patch({ busy: true, deviceError: null });
    try {
      if (on) {
        const [track] = await createLocalTracks(
          source === Track.Source.Microphone
            ? { audio: true, video: false }
            : { audio: false, video: true },
        );
        if (track) {
          await this.room.localParticipant.publishTrack(track, { source });
        }
      } else {
        await this.unpublishSources(source);
      }
    } catch (error) {
      this.patch({ deviceError: describeDeviceError(error, device) });
    } finally {
      this.patch({ busy: false });
      this.refresh();
    }
  }

  private async unpublishSources(...sources: Track.Source[]) {
    for (const publication of [...this.room.localParticipant.trackPublications.values()]) {
      if (sources.includes(publication.source) && publication.track) {
        await this.unpublish(publication.track);
      }
    }
  }

  private async unpublish(track: LocalTrack) {
    await this.room.localParticipant.unpublishTrack(track, true);
    track.stop();
    this.refresh();
  }

  private ended(reason?: DisconnectReason) {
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
    if (publication.source === source && publication.track && !publication.isMuted) return true;
  }
  return false;
}

function mediaRef(track: Track): MediaRef {
  return {
    id: track.sid ?? track.mediaStreamTrack.id,
    attach: (element) => {
      track.attach(element);
      return () => {
        track.detach(element);
      };
    },
  };
}

function view(participant: Participant): ParticipantView {
  const isLocal = !(participant instanceof RemoteParticipant);
  let camera: MediaRef | null = null;
  let screen: MediaRef | null = null;
  const audio: MediaRef[] = [];
  let microphoneOn = false;
  for (const publication of participant.trackPublications.values()) {
    const track = publication.track;
    if (!track || publication.isMuted) continue;
    switch (publication.source) {
      case Track.Source.Camera:
        camera = mediaRef(track);
        break;
      case Track.Source.ScreenShare:
        screen = mediaRef(track);
        break;
      case Track.Source.Microphone:
        microphoneOn = true;
        if (!isLocal) audio.push(mediaRef(track));
        break;
      case Track.Source.ScreenShareAudio:
        if (!isLocal) audio.push(mediaRef(track));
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
