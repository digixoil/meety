import { browserSharesScreens } from './session';

describe('browserSharesScreens', () => {
  const withDevices = (value: object | undefined) =>
    Object.defineProperty(navigator, 'mediaDevices', { configurable: true, value });

  it('is true where the browser offers getDisplayMedia, false elsewhere (phones)', () => {
    withDevices({ getDisplayMedia: () => Promise.resolve() });
    expect(browserSharesScreens()).toBe(true);
    withDevices({ getUserMedia: () => Promise.resolve() });
    expect(browserSharesScreens()).toBe(false);
    withDevices(undefined);
    expect(browserSharesScreens()).toBe(false);
  });
});
