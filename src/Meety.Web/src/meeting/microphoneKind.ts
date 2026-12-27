/** What kind of microphone a device name describes, for its picture in the list. Names come from
 * the browser and the system ("Bluetooth headset", "Speakerphone", "Headset earpiece" on Android;
 * "AirPods", "USB Audio" elsewhere); unknown names are plain microphones. */
export type MicrophoneKind = 'bluetooth' | 'phone' | 'speaker' | 'headset' | 'microphone';

const kinds: [RegExp, MicrophoneKind][] = [
  [/bluetooth|airpods|buds|hands-?free|\bbt\b/i, 'bluetooth'],
  // Android's "Headset earpiece" is the phone's own microphone, held to the ear.
  [/earpiece|handset|built-?in|internal|\bphone\b/i, 'phone'],
  [/speaker/i, 'speaker'],
  [/head(set|phone)|earphone|usb|wired|jack/i, 'headset'],
];

export function microphoneKind(label: string): MicrophoneKind {
  return kinds.find(([pattern]) => pattern.test(label))?.[1] ?? 'microphone';
}
