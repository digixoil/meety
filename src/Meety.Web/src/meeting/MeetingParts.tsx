import type { ReactNode } from 'react';
import { MicrophoneIcon } from './Icons';
import type { TileView } from './layout';
import { VideoView } from './Media';

/** Parts shared by the meeting view and the floating view. */

export function Toggle({
  label,
  icon,
  on,
  disabled,
  onChange,
}: {
  label: string;
  icon: (on: boolean) => ReactNode;
  on: boolean;
  disabled: boolean;
  onChange: (on: boolean) => void;
}) {
  // The accessible name keeps the state in words ("Microphone: off"); the tooltip says what a click does.
  return (
    <button
      type="button"
      aria-pressed={on}
      aria-label={`${label}: ${on ? 'on' : 'off'}`}
      title={`${on ? 'Turn off' : 'Turn on'}: ${label.toLowerCase()}`}
      className={on ? 'icon-button toggle on' : 'icon-button toggle'}
      // aria-disabled, not disabled: a disabled button loses keyboard focus, so a keyboard user
      // would be thrown out of the controls every time a device starts.
      aria-disabled={disabled}
      onClick={() => {
        if (!disabled) onChange(!on);
      }}
    >
      {icon(on)}
    </button>
  );
}

export function Tile({
  tile,
  onFocus,
  as = 'li',
  mirrorOwnCamera = true,
  overlay,
}: {
  tile: TileView;
  onFocus?: () => void;
  as?: 'li' | 'div';
  mirrorOwnCamera?: boolean;
  /** Controls drawn over the picture (the own camera's switch); outside the focus button. */
  overlay?: ReactNode;
}) {
  const { participant } = tile;
  const Element = as;
  const classes = [
    'tile',
    tile.kind === 'screen' ? 'screen' : '',
    tile.kind === 'camera' && participant.isSpeaking ? 'speaking' : '',
  ]
    .filter(Boolean)
    .join(' ');
  const content = tile.media ? (
    <VideoView
      media={tile.media}
      mirrored={participant.isLocal && tile.kind === 'camera' && mirrorOwnCamera}
      label={
        tile.kind === 'screen'
          ? `Screen of ${tile.label.replace(/: screen$/u, '')}`
          : `Video of ${tile.label}`
      }
    />
  ) : (
    <div className="avatar" aria-hidden="true">
      {initials(participant.name)}
    </div>
  );
  return (
    <Element className={classes}>
      {onFocus ? (
        <button
          type="button"
          className="tile-focus"
          onClick={onFocus}
          aria-label={`Focus ${tile.label}`}
        >
          {content}
        </button>
      ) : (
        content
      )}
      {overlay}
      <span className="tile-name">
        <span className="tile-label" title={tile.label}>
          {tile.label}
        </span>
        {tile.kind === 'camera' && (
          <>
            <span className="visually-hidden">
              {participant.microphoneOn ? ', microphone on' : ', microphone off'}
            </span>
            {!participant.microphoneOn && (
              <span className="muted-badge" aria-hidden="true" title="Microphone off">
                <MicrophoneIcon off />
              </span>
            )}
            {participant.isSpeaking && <span className="visually-hidden">, speaking</span>}
          </>
        )}
      </span>
    </Element>
  );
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
