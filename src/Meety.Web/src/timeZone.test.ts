import {
  chosenTimeZone,
  currentTimeZone,
  describeTimeZone,
  deviceTimeZone,
  readTimeZone,
  setTimeZone,
  timeZoneList,
} from './timeZone';

describe('time zone setting', () => {
  beforeAll(() => vi.stubEnv('TZ', 'Europe/Stockholm'));
  afterAll(() => vi.unstubAllEnvs());
  afterEach(() => localStorage.clear());

  it("uses the device's zone until the visitor chooses another", () => {
    expect(deviceTimeZone()).toBe('Europe/Stockholm');
    expect(currentTimeZone()).toBe('Europe/Stockholm');
    expect(chosenTimeZone()).toBeNull();

    setTimeZone('America/New_York');
    expect(currentTimeZone()).toBe('America/New_York');
    expect(localStorage.getItem('meety.timeZone')).toBe('America/New_York');
  });

  it("keeps nothing when the choice is the device's zone again, or removed", () => {
    setTimeZone('Asia/Tokyo');
    setTimeZone('Europe/Stockholm');
    expect(localStorage.getItem('meety.timeZone')).toBeNull();

    setTimeZone('Asia/Tokyo');
    setTimeZone(null);
    expect(localStorage.getItem('meety.timeZone')).toBeNull();
  });

  it('ignores a stored value that is not a zone', () => {
    localStorage.setItem('meety.timeZone', 'Mars/Olympus');
    expect(currentTimeZone()).toBe('Europe/Stockholm');
  });

  it('reads typed names forgivingly, and refuses unknown ones', () => {
    const zones = timeZoneList();
    expect(zones).toContain('America/New_York');
    expect(zones).toContain('UTC');
    expect(readTimeZone('america/new york', zones)).toBe('America/New_York');
    expect(readTimeZone('  Tokyo ', zones)).toBe('Asia/Tokyo');
    expect(readTimeZone('Nowhere', zones)).toBeNull();
    expect(readTimeZone('', zones)).toBeNull();
  });

  it('describes a zone with its offset at that moment', () => {
    expect(describeTimeZone('America/New_York', new Date('2026-12-14T12:00:00Z'))).toBe(
      'America/New York (GMT-5)',
    );
    expect(describeTimeZone('America/New_York', new Date('2026-07-14T12:00:00Z'))).toBe(
      'America/New York (GMT-4)',
    );
  });
});
