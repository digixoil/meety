import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { json, mockApi, problem } from '../test-utils';
import { FakeSession } from '../meeting/fakeSession';
import type { AdmissionJoinInfo } from '../api';
import { AdmissionPage } from './AdmissionPage';

const admission = 'sealed-admission-value';

function entry(change: Partial<AdmissionJoinInfo> = {}): AdmissionJoinInfo {
  return {
    serverUrl: 'wss://rtc.example.test',
    accessToken: 't',
    participantId: 'p_x.c_y',
    displayName: 'Alice',
    camera: false,
    microphone: false,
    sound: true,
    joinDirectly: false,
    onLeave: 'stay',
    returnUrl: null,
    ...change,
  };
}

function open(answer: () => Response) {
  window.history.replaceState(null, '', `/join#${admission}`);
  const sessions: FakeSession[] = [];
  const createSession = vi.fn(() => {
    const session = new FakeSession();
    sessions.push(session);
    return session;
  });
  const api = mockApi({
    'POST /api/admissions/join': answer,
    'PUT /api/identity': () => json({ displayName: 'Bob' }),
  });
  render(<AdmissionPage createSession={createSession} />);
  const redemptions = () => api.calls.filter((call) => call.path === '/api/admissions/join');
  return { ...api, createSession, sessions, redemptions };
}

describe('AdmissionPage', () => {
  afterEach(() => window.history.replaceState(null, '', '/'));

  it('joins at once with the devices of the link, which stays in the address', async () => {
    const { createSession, redemptions } = open(() =>
      json(entry({ camera: true, microphone: true, joinDirectly: true })),
    );

    expect(await screen.findByRole('toolbar', { name: 'Meeting controls' })).toBeInTheDocument();
    expect(createSession).toHaveBeenCalledWith(expect.anything(), {
      camera: true,
      microphone: true,
    });
    expect(redemptions()[0]?.body).toEqual({ admission });
    expect(window.location.hash).toBe(`#${admission}`);
    // A personal link is not passed on.
    expect(screen.queryByRole('button', { name: 'Copy link' })).not.toBeInTheDocument();
  });

  it('presets the switches and redeems again on Join', async () => {
    const { createSession, redemptions } = open(() => json(entry({ camera: true })));

    expect(await screen.findByRole('heading', { name: 'Ready to join?' })).toBeInTheDocument();
    expect(screen.getByRole('switch', { name: 'Camera' })).toBeChecked();
    expect(screen.getByRole('switch', { name: 'Microphone' })).not.toBeChecked();
    expect(createSession).not.toHaveBeenCalled();

    await userEvent.click(screen.getByRole('button', { name: 'Join meeting' }));

    expect(await screen.findByRole('toolbar', { name: 'Meeting controls' })).toBeInTheDocument();
    expect(redemptions()).toHaveLength(2);
  });

  it.each([
    ['urn:meety:admission-invalid', 400, 'This link is not valid.'],
    ['urn:meety:admission-expired', 410, 'This link has expired.'],
    ['urn:meety:meeting-ended', 410, 'This meeting has ended.'],
    ['urn:meety:conference-full', 409, 'The meeting is full.'],
  ])('refuses with %s briefly', async (type, status, text) => {
    const { createSession } = open(() => problem(status, type));

    expect(await screen.findByRole('heading', { name: text })).toBeInTheDocument();
    expect(createSession).not.toHaveBeenCalled();
  });

  it('asks for a name on the common link, then enters', async () => {
    let named = false;
    const { createSession } = open(() =>
      named
        ? json(entry({ displayName: 'Bob', joinDirectly: true }))
        : problem(400, 'urn:meety:display-name-required'),
    );

    await userEvent.type(await screen.findByLabelText('Your name'), 'Bob');
    named = true;
    await userEvent.click(screen.getByRole('button', { name: 'Continue' }));

    expect(await screen.findByRole('toolbar', { name: 'Meeting controls' })).toBeInTheDocument();
    expect(createSession).toHaveBeenCalledTimes(1);
  });

  it('keeps the others silent until sound is turned on', async () => {
    open(() => json(entry({ sound: false, joinDirectly: true })));

    expect(await screen.findByText('Sound is off.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Turn on sound' }));
    expect(screen.queryByText('Sound is off.')).not.toBeInTheDocument();
  });

  it('closes the page on leaving when asked, and says so where the browser keeps it open', async () => {
    const close = vi.spyOn(window, 'close').mockImplementation(() => undefined);
    try {
      open(() => json(entry({ joinDirectly: true, onLeave: 'close' })));
      await userEvent.click(await screen.findByRole('button', { name: 'Leave' }));

      expect(await screen.findByText('You can close this tab.')).toBeInTheDocument();
      expect(close).toHaveBeenCalled();
    } finally {
      close.mockRestore();
    }
  });

  it('offers the way back to the application on leaving', async () => {
    const assign = vi.fn();
    const location = window.location;
    Object.defineProperty(window, 'location', {
      configurable: true,
      value: { ...location, hash: location.hash, assign },
    });
    try {
      open(() =>
        json(
          entry({
            joinDirectly: true,
            onLeave: 'return',
            returnUrl: 'https://app.example.test/done',
          }),
        ),
      );
      await userEvent.click(await screen.findByRole('button', { name: 'Leave' }));

      expect(await screen.findByRole('link', { name: 'Back to the application' })).toHaveAttribute(
        'href',
        'https://app.example.test/done',
      );
      expect(assign).toHaveBeenCalledWith('https://app.example.test/done');
    } finally {
      Object.defineProperty(window, 'location', { configurable: true, value: location });
    }
  });

  it('says that the meeting ended, then closes the page after 5 seconds as on leaving', async () => {
    const close = vi.spyOn(window, 'close').mockImplementation(() => undefined);
    try {
      const { sessions } = open(() => json(entry({ joinDirectly: true, onLeave: 'close' })));
      await screen.findByRole('toolbar', { name: 'Meeting controls' });
      vi.useFakeTimers();

      act(() => sessions[0]?.emit({ status: 'disconnected', endReason: 'ended' }));

      expect(screen.getByRole('heading', { name: 'The meeting has ended' })).toBeInTheDocument();
      expect(screen.getByRole('button', { name: 'Close' })).toBeInTheDocument();
      expect(close).not.toHaveBeenCalled();
      act(() => vi.advanceTimersByTime(5_000));
      expect(close).toHaveBeenCalled();
      // The browser kept the page: nothing to rejoin.
      expect(screen.getByText('You can close this tab.')).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Rejoin' })).not.toBeInTheDocument();
    } finally {
      vi.useRealTimers();
      close.mockRestore();
    }
  });

  it('closes at once with Close after the meeting ended', async () => {
    const close = vi.spyOn(window, 'close').mockImplementation(() => undefined);
    try {
      const { sessions } = open(() => json(entry({ joinDirectly: true, onLeave: 'close' })));
      await screen.findByRole('toolbar', { name: 'Meeting controls' });

      act(() => sessions[0]?.emit({ status: 'disconnected', endReason: 'ended' }));
      await userEvent.click(screen.getByRole('button', { name: 'Close' }));

      expect(close).toHaveBeenCalled();
    } finally {
      close.mockRestore();
    }
  });

  it('returns to the application 5 seconds after the meeting ended', async () => {
    const assign = vi.fn();
    const location = window.location;
    Object.defineProperty(window, 'location', {
      configurable: true,
      value: { ...location, hash: location.hash, assign },
    });
    try {
      const { sessions } = open(() =>
        json(
          entry({
            joinDirectly: true,
            onLeave: 'return',
            returnUrl: 'https://app.example.test/done',
          }),
        ),
      );
      await screen.findByRole('toolbar', { name: 'Meeting controls' });
      vi.useFakeTimers();

      act(() => sessions[0]?.emit({ status: 'disconnected', endReason: 'ended' }));

      expect(screen.getByRole('link', { name: 'Back to the application' })).toBeInTheDocument();
      expect(assign).not.toHaveBeenCalled();
      act(() => vi.advanceTimersByTime(5_000));
      expect(assign).toHaveBeenCalledWith('https://app.example.test/done');
    } finally {
      vi.useRealTimers();
      Object.defineProperty(window, 'location', { configurable: true, value: location });
    }
  });

  it('keeps the page of a meeting that ended when the link asks to stay', async () => {
    const close = vi.spyOn(window, 'close').mockImplementation(() => undefined);
    try {
      const { sessions } = open(() => json(entry({ joinDirectly: true })));
      await screen.findByRole('toolbar', { name: 'Meeting controls' });

      act(() => sessions[0]?.emit({ status: 'disconnected', endReason: 'ended' }));

      expect(screen.getByRole('button', { name: 'OK' })).toBeInTheDocument();
      expect(close).not.toHaveBeenCalled();
    } finally {
      close.mockRestore();
    }
  });

  it('offers no way back in after being removed', async () => {
    const { sessions } = open(() => json(entry({ joinDirectly: true })));
    await screen.findByRole('toolbar', { name: 'Meeting controls' });

    act(() => sessions[0]?.emit({ status: 'disconnected', endReason: 'removed' }));

    expect(await screen.findByRole('button', { name: 'OK' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Rejoin' })).not.toBeInTheDocument();
  });
});

describe('AdmissionPage with another link in the same tab', () => {
  afterEach(() => window.history.replaceState(null, '', '/'));

  it('starts over with the new fragment', async () => {
    let answer = () => problem(410, 'urn:meety:admission-expired');
    const { calls } = (() => {
      window.history.replaceState(null, '', '/join#first');
      const api = mockApi({ 'POST /api/admissions/join': () => answer() });
      render(<AdmissionPage createSession={() => new FakeSession()} />);
      return api;
    })();
    expect(
      await screen.findByRole('heading', { name: 'This link has expired.' }),
    ).toBeInTheDocument();

    answer = () => json(entry());
    act(() => {
      window.location.hash = 'second';
    });

    expect(await screen.findByRole('heading', { name: 'Ready to join?' })).toBeInTheDocument();
    expect(calls.map((call) => call.body)).toEqual([
      { admission: 'first' },
      { admission: 'second' },
    ]);
  });
});
