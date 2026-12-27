import { microphoneKind } from './microphoneKind';

describe('microphoneKind', () => {
  it.each([
    ['Bluetooth headset', 'bluetooth'],
    ['AirPods Pro', 'bluetooth'],
    ['Galaxy Buds2 Hands-Free', 'bluetooth'],
    ['Headset earpiece', 'phone'],
    ['Built-in microphone', 'phone'],
    ['Speakerphone', 'speaker'],
    ['Wired headset', 'headset'],
    ['USB Audio Device', 'headset'],
    ['Microphone 1', 'microphone'],
    ['', 'microphone'],
  ])('%s is a %s', (label, kind) => {
    expect(microphoneKind(label)).toBe(kind);
  });
});
