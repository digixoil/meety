import { useState } from 'react';
import { PageHeading } from '../components/PageHeading';
import { AudioSink, VideoView } from './Media';
import type { EndReason, MeetingSession, ParticipantView } from './session';
import { useMeeting } from './useMeeting';

interface MeetingViewProps {
  session: MeetingSession;
  inviteUrl: string;
  /** Back to the pre-join screen (rejoin gets a new token; devices start off again). */
  onRejoin: () => void;
  /** The meeting no longer exists. */
  onGone: () => void;
}

const endMessages: Record<EndReason, string> = {
  left: 'You left the meeting.',
  ended: 'The meeting has ended.',
  full: 'The meeting is full. Try again later.',
  removed: 'You were removed from the meeting.',
  duplicate: 'You joined this meeting from another tab or device.',
  'connection-lost': 'The connection to the meeting was lost.',
  failed: 'Joining the meeting failed.',
};

export function MeetingView({ session, inviteUrl, onRejoin, onGone }: MeetingViewProps) {
  const meeting = useMeeting(session);
  const [copied, setCopied] = useState(false);

  if (meeting.status === 'disconnected' && meeting.endReason) {
    const reason = meeting.endReason;
    return (
      <section className="stack" aria-labelledby="ended-title">
        <div id="ended-title">
          <PageHeading>
            {reason === 'left' ? 'You left the meeting' : 'Not in the meeting'}
          </PageHeading>
        </div>
        <p role={reason === 'left' ? undefined : 'alert'}>{endMessages[reason]}</p>
        <div className="actions">
          {reason === 'ended' ? (
            <button type="button" onClick={onGone}>
              OK
            </button>
          ) : (
            <button type="button" onClick={onRejoin}>
              {reason === 'left' ? 'Rejoin' : 'Try again'}
            </button>
          )}
          <a href="/">Back to start</a>
        </div>
      </section>
    );
  }

  const remoteAudio = meeting.participants.flatMap((participant) => participant.audio);

  async function copyLink() {
    try {
      await navigator.clipboard.writeText(inviteUrl);
      setCopied(true);
    } catch {
      setCopied(false);
    }
  }

  return (
    <section className="meeting" aria-label="Meeting">
      <h1 className="visually-hidden">Meeting</h1>
      <div aria-live="polite" className="status-line">
        {meeting.status === 'connecting' && <p>Connecting…</p>}
        {meeting.status === 'reconnecting' && (
          <p className="notice">Connection lost. Reconnecting…</p>
        )}
      </div>
      {!meeting.canPlayAudio && (
        <div className="notice" role="alert">
          <p>Your browser blocked sound from the meeting.</p>
          <button type="button" onClick={() => void session.startAudio()}>
            Turn on sound
          </button>
        </div>
      )}
      {meeting.deviceError && (
        <div className="notice" role="alert">
          <p>{meeting.deviceError}</p>
          <button type="button" className="secondary" onClick={() => session.clearDeviceError()}>
            Dismiss
          </button>
        </div>
      )}
      <ul className="grid" aria-label="Participants">
        {meeting.participants.flatMap((participant) => tiles(participant))}
      </ul>
      {remoteAudio.map((media) => (
        <AudioSink key={media.id} media={media} />
      ))}
      <div className="controls" role="toolbar" aria-label="Meeting controls">
        <Toggle
          label="Microphone"
          on={meeting.microphoneOn}
          disabled={meeting.busy || meeting.status !== 'connected'}
          onChange={(on) => void session.setMicrophone(on)}
        />
        <Toggle
          label="Camera"
          on={meeting.cameraOn}
          disabled={meeting.busy || meeting.status !== 'connected'}
          onChange={(on) => void session.setCamera(on)}
        />
        <Toggle
          label="Share screen"
          on={meeting.screenOn}
          disabled={meeting.busy || meeting.status !== 'connected'}
          onChange={(on) => void session.setScreenShare(on)}
        />
        <button type="button" className="secondary" onClick={() => void copyLink()}>
          {copied ? 'Link copied' : 'Copy link'}
        </button>
        <button type="button" className="danger" onClick={() => void session.leave()}>
          Leave
        </button>
      </div>
    </section>
  );
}

function Toggle({
  label,
  on,
  disabled,
  onChange,
}: {
  label: string;
  on: boolean;
  disabled: boolean;
  onChange: (on: boolean) => void;
}) {
  return (
    <button
      type="button"
      aria-pressed={on}
      className={on ? 'toggle on' : 'toggle'}
      disabled={disabled}
      onClick={() => onChange(!on)}
    >
      {label}: {on ? 'on' : 'off'}
    </button>
  );
}

function tiles(participant: ParticipantView) {
  const name = participant.isLocal ? `${participant.name} (you)` : participant.name;
  const items = [
    <li
      key={`${participant.id}-camera`}
      className={participant.isSpeaking ? 'tile speaking' : 'tile'}
    >
      {participant.camera ? (
        <VideoView
          media={participant.camera}
          mirrored={participant.isLocal}
          label={`Video of ${name}`}
        />
      ) : (
        <div className="avatar" aria-hidden="true">
          {initials(participant.name)}
        </div>
      )}
      <span className="tile-name">
        {name}
        <span className="visually-hidden">
          {participant.microphoneOn ? ', microphone on' : ', microphone off'}
        </span>
        {!participant.microphoneOn && (
          <span className="muted-badge" aria-hidden="true">
            muted
          </span>
        )}
        {participant.isSpeaking && <span className="visually-hidden">, speaking</span>}
      </span>
    </li>,
  ];
  if (participant.screen) {
    items.push(
      <li key={`${participant.id}-screen`} className="tile screen">
        <VideoView media={participant.screen} label={`Screen of ${name}`} />
        <span className="tile-name">{name}: screen</span>
      </li>,
    );
  }
  return items;
}

function initials(name: string): string {
  const parts = name.trim().split(/\s+/u).filter(Boolean);
  const letters = parts.length > 1 ? [parts[0], parts[parts.length - 1]] : parts;
  return (
    letters
      .map((part) => Array.from(part ?? '')[0] ?? '')
      .join('')
      .toUpperCase() || '?'
  );
}
