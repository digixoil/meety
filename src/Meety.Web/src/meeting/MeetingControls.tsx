import { useEffect, useState, type RefObject } from 'react';
import {
  BellIcon,
  CameraIcon,
  CheckIcon,
  CollapseIcon,
  ExpandIcon,
  FloatingIcon,
  LeaveIcon,
  LinkIcon,
  MicrophoneIcon,
  ScreenShareIcon,
} from './Icons';
import { Toggle } from './MeetingParts';
import { CameraChooser, MicrophoneChooser } from './DeviceChoosers';
import type { MeetingSession, MeetingSnapshot } from './session';
import { setSoundsEnabled, soundsEnabled, unlockSounds } from './sounds';
import type { FloatingView } from './floating/useFloatingView';

const copiedMilliseconds = 2000;

/** The meeting's toolbar: devices, sounds, link, full view, floating view and leaving. It acts
 * through the session and the floating view; the meeting view owns both. */
export function MeetingControls({
  ref,
  visible,
  meeting,
  session,
  canStart,
  mutedHint,
  inviteUrl,
  fullView,
  onFullViewChange,
  floating,
}: {
  ref: RefObject<HTMLDivElement | null>;
  /** False while hidden in full view (idle). */
  visible: boolean;
  meeting: MeetingSnapshot;
  session: MeetingSession;
  /** A device can be started now (connected, no device operation in flight). */
  canStart: boolean;
  mutedHint: boolean;
  /** Null: no link to pass on (a personal admission). */
  inviteUrl: string | null;
  fullView: boolean;
  onFullViewChange: (on: boolean) => void;
  floating: FloatingView;
}) {
  const [sounds, setSounds] = useState(soundsEnabled);
  const [copied, setCopied] = useState(false);
  // The check mark shows briefly, then the button is the link button again.
  useEffect(() => {
    if (!copied) return;
    const timer = window.setTimeout(() => setCopied(false), copiedMilliseconds);
    return () => window.clearTimeout(timer);
  }, [copied]);
  const floatingOpen = floating.phase === 'open';

  async function copyLink() {
    if (inviteUrl === null) return;
    try {
      await navigator.clipboard.writeText(inviteUrl);
      setCopied(true);
    } catch {
      setCopied(false);
    }
  }

  return (
    <div
      ref={ref}
      className={visible ? 'controls' : 'controls hidden'}
      role="toolbar"
      aria-label="Meeting controls"
    >
      <div className="muted-hint-slot" role="status">
        {mutedHint && (
          <p className="muted-hint">
            <MicrophoneIcon off />
            You are muted
          </p>
        )}
      </div>
      <MicrophoneChooser meeting={meeting} session={session} canStart={canStart}>
        <Toggle
          label="Microphone"
          icon={(on) => <MicrophoneIcon off={!on} />}
          on={meeting.microphoneOn}
          disabled={!meeting.microphoneOn && !canStart}
          onChange={(on) => void session.setMicrophone(on)}
        />
      </MicrophoneChooser>
      <CameraChooser meeting={meeting} session={session} canStart={canStart}>
        <Toggle
          label="Camera"
          icon={(on) => <CameraIcon off={!on} />}
          on={meeting.cameraOn}
          disabled={!meeting.cameraOn && !canStart}
          onChange={(on) => void session.setCamera(on)}
        />
      </CameraChooser>
      {(session.canShareScreen || meeting.screenOn) && (
        <Toggle
          label="Share screen"
          icon={(on) => <ScreenShareIcon off={!on} />}
          on={meeting.screenOn}
          disabled={!meeting.screenOn && !canStart}
          onChange={(on) => void session.setScreenShare(on)}
        />
      )}
      <Toggle
        label="Sounds"
        icon={(on) => <BellIcon off={!on} />}
        on={sounds}
        disabled={false}
        onChange={(on) => {
          setSoundsEnabled(on);
          setSounds(on);
          if (on) unlockSounds();
        }}
      />
      {inviteUrl !== null && (
        <button
          type="button"
          className="icon-button"
          aria-label={copied ? 'Link copied' : 'Copy link'}
          title={copied ? 'Link copied' : 'Copy link'}
          onClick={() => void copyLink()}
        >
          {copied ? <CheckIcon /> : <LinkIcon />}
        </button>
      )}
      <button
        type="button"
        className={fullView ? 'icon-button toggle on' : 'icon-button'}
        aria-label="Full view"
        aria-pressed={fullView}
        title={fullView ? 'Exit full view (Esc)' : 'Full view'}
        onClick={() => onFullViewChange(!fullView)}
      >
        {fullView ? <CollapseIcon /> : <ExpandIcon />}
      </button>
      {floating.support !== 'none' && (
        <button
          type="button"
          className={floatingOpen ? 'icon-button toggle on' : 'icon-button'}
          aria-label="Floating view"
          aria-pressed={floatingOpen}
          aria-disabled={floating.phase === 'opening'}
          title={floatingOpen ? 'Close the floating view' : 'Floating view'}
          onClick={floating.toggle}
        >
          <FloatingIcon />
        </button>
      )}
      <button
        type="button"
        className="icon-button danger"
        aria-label="Leave"
        title="Leave"
        onClick={() => void session.leave()}
      >
        <LeaveIcon />
      </button>
    </div>
  );
}
