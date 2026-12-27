/** Inline SVG icons (drawn for Meety; no external assets). Decorative: buttons carry their own labels. */
import type { ReactNode } from 'react';

function Icon({ children }: { children: ReactNode }) {
  return (
    <svg
      className="icon"
      viewBox="0 0 24 24"
      width="24"
      height="24"
      fill="none"
      stroke="currentColor"
      strokeWidth="2"
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
      focusable="false"
    >
      {children}
    </svg>
  );
}

const slash = <path d="M3 3l18 18" />;

export function MicrophoneIcon({ off = false }: { off?: boolean }) {
  return (
    <Icon>
      <path d="M12 3a3 3 0 0 0-3 3v6a3 3 0 0 0 6 0V6a3 3 0 0 0-3-3z" />
      <path d="M19 11a7 7 0 0 1-14 0" />
      <path d="M12 18v3" />
      {off && slash}
    </Icon>
  );
}

export function CameraIcon({ off = false }: { off?: boolean }) {
  return (
    <Icon>
      <rect x="2" y="6" width="13" height="12" rx="2" />
      <path d="M15 10.5l6-3.5v10l-6-3.5z" />
      {off && slash}
    </Icon>
  );
}

export function ScreenShareIcon({ off = false }: { off?: boolean }) {
  return (
    <Icon>
      <rect x="2" y="4" width="20" height="13" rx="2" />
      <path d="M8 21h8" />
      <path d="M12 17v4" />
      {off ? slash : <path d="M12 14V8M9 11l3-3 3 3" />}
    </Icon>
  );
}

export function ChevronUpIcon() {
  return (
    <Icon>
      <path d="M6 15l6-6 6 6" />
    </Icon>
  );
}

export function LinkIcon() {
  return (
    <Icon>
      <path d="M10 14a4 4 0 0 0 5.66 0l3-3a4 4 0 0 0-5.66-5.66l-1 1" />
      <path d="M14 10a4 4 0 0 0-5.66 0l-3 3a4 4 0 0 0 5.66 5.66l1-1" />
    </Icon>
  );
}

export function CheckIcon() {
  return (
    <Icon>
      <path d="M5 12l5 5L20 7" />
    </Icon>
  );
}

export function LeaveIcon() {
  return (
    <Icon>
      {/* A handset laid down: the usual sign for ending a call. */}
      <path
        transform="translate(12 12) scale(1.1 1.4) translate(-12 -11.95)"
        fill="currentColor"
        strokeWidth="1.4"
        d="M4.5 15.7L2.8 14a1.2 1.2 0 0 1 0-1.7C5.5 9.6 8.6 8.2 12 8.2s6.5 1.4 9.2 4.1a1.2 1.2 0 0 1 0 1.7l-1.7 1.7a1 1 0 0 1-1.3.1l-2.4-1.7a1 1 0 0 1-.4-.8v-2.5a12 12 0 0 0-6.8 0v2.5a1 1 0 0 1-.4.8l-2.4 1.7a1 1 0 0 1-1.3-.1z"
      />
    </Icon>
  );
}

export function ExpandIcon() {
  return (
    <Icon>
      <path d="M4 9V4h5M20 9V4h-5M4 15v5h5M20 15v5h-5" />
    </Icon>
  );
}

export function CollapseIcon() {
  return (
    <Icon>
      <path d="M9 4v5H4M15 4v5h5M9 20v-5H4M15 20v-5h5" />
    </Icon>
  );
}

export function BellIcon({ off = false }: { off?: boolean }) {
  return (
    <Icon>
      <path d="M18 8a6 6 0 0 0-12 0c0 7-3 9-3 9h18s-3-2-3-9" />
      <path d="M13.73 21a2 2 0 0 1-3.46 0" />
      {off && slash}
    </Icon>
  );
}

export function SwitchCameraIcon() {
  return (
    <Icon>
      <path d="M4 7h3l2-2h6l2 2h3a1 1 0 0 1 1 1v10a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V8a1 1 0 0 1 1-1z" />
      <path d="M9 13a3 3 0 0 1 5.3-1.9" />
      <path d="M14.6 9.4v1.8h-1.8" />
      <path d="M15 13a3 3 0 0 1-5.3 1.9" />
      <path d="M9.4 16.6v-1.8h1.8" />
    </Icon>
  );
}

/** A small window over a large one: the floating view. */
export function FloatingIcon() {
  return (
    <Icon>
      <rect x="2" y="4" width="20" height="16" rx="2" />
      <rect x="12" y="12" width="7" height="5" rx="1" />
    </Icon>
  );
}

/** An arrow back into a window: return to the meeting window. */
export function ReturnIcon() {
  return (
    <Icon>
      <path d="M14 4h4a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2h-4" />
      <path d="M3 12h11M10 8l4 4-4 4" />
    </Icon>
  );
}

export function CloseIcon() {
  return (
    <Icon>
      <path d="M6 6l12 12M18 6L6 18" />
    </Icon>
  );
}

/** The Meety symbol (two people forming an M), as in the logo; decorative. */
export function MeetySymbol() {
  return (
    <svg
      className="meety-symbol"
      viewBox="0 0 120 120"
      fill="none"
      strokeWidth="18"
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
      focusable="false"
    >
      <circle cx="35" cy="24" r="13" fill="#2dd4bf" />
      <circle cx="85" cy="24" r="13" fill="#99f6e4" />
      <path d="M16 98 V76 C16 57 27 48 40 48 C49 48 55 54 60 61" stroke="#2dd4bf" />
      <path d="M104 98 V76 C104 57 93 48 80 48 C71 48 65 54 60 61" stroke="#99f6e4" />
    </svg>
  );
}

export function BluetoothIcon() {
  return (
    <Icon>
      <path d="m7 7 10 10-5 5V2l5 5L7 17" />
    </Icon>
  );
}

export function PhoneIcon() {
  return (
    <Icon>
      <rect x="7" y="2" width="10" height="20" rx="2" />
      <path d="M11 18h2" />
    </Icon>
  );
}

export function SpeakerIcon() {
  return (
    <Icon>
      <path d="M11 5 6 9H2v6h4l5 4V5z" />
      <path d="M15.5 8.5a5 5 0 0 1 0 7" />
      <path d="M19 5a10 10 0 0 1 0 14" />
    </Icon>
  );
}

export function HeadsetIcon() {
  return (
    <Icon>
      <path d="M3 14v-2a9 9 0 0 1 18 0v2" />
      <rect x="2" y="14" width="5" height="7" rx="2" />
      <rect x="17" y="14" width="5" height="7" rx="2" />
    </Icon>
  );
}

export function GridIcon() {
  return (
    <Icon>
      <rect x="3" y="3" width="7" height="7" rx="1.5" />
      <rect x="14" y="3" width="7" height="7" rx="1.5" />
      <rect x="3" y="14" width="7" height="7" rx="1.5" />
      <rect x="14" y="14" width="7" height="7" rx="1.5" />
    </Icon>
  );
}
