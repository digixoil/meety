import type { ReactNode } from 'react';
import { DeviceChooser } from './DeviceChooser';
import { BluetoothIcon, HeadsetIcon, MicrophoneIcon, PhoneIcon, SpeakerIcon } from './Icons';
import { microphoneKind, type MicrophoneKind } from './microphoneKind';
import type { MeetingSession, MeetingSnapshot } from './session';

const kindIcons: Record<MicrophoneKind, () => ReactNode> = {
  bluetooth: () => <BluetoothIcon />,
  phone: () => <PhoneIcon />,
  speaker: () => <SpeakerIcon />,
  headset: () => <HeadsetIcon />,
  microphone: () => <MicrophoneIcon />,
};

interface ChooserProps {
  meeting: MeetingSnapshot;
  session: MeetingSession;
  canStart: boolean;
  children: ReactNode;
}

/** The microphone button (`children`) with the choice of microphone: a small button on its
 * corner, a long press or a right click on it. Offered only while the microphone is on and
 * another microphone exists, such as a headset connected during the meeting. */
export function MicrophoneChooser({ meeting, session, canStart, children }: ChooserProps) {
  return (
    <DeviceChooser
      name={{ list: 'Microphones', choose: 'Choose a microphone' }}
      devices={meeting.microphones}
      activeId={meeting.activeMicrophoneId}
      offered={meeting.microphoneOn && meeting.microphones.length > 1}
      canStart={canStart}
      cornerButton
      icon={(device) => kindIcons[microphoneKind(device.label)]()}
      onChoose={(id) => void session.switchMicrophone(id)}
    >
      {children}
    </DeviceChooser>
  );
}

/** The camera button (`children`) with the choice of camera by a long press or a right click,
 * every camera listed (the switch on the own picture flips or steps). Offered only while the
 * camera is on and another camera exists. */
export function CameraChooser({ meeting, session, canStart, children }: ChooserProps) {
  return (
    <DeviceChooser
      name={{ list: 'Cameras', choose: 'Choose a camera' }}
      devices={meeting.cameras}
      activeId={meeting.activeCameraId}
      offered={meeting.cameraOn && meeting.cameras.length > 1}
      canStart={canStart}
      onChoose={(id) => void session.switchCamera(id)}
    >
      {children}
    </DeviceChooser>
  );
}
