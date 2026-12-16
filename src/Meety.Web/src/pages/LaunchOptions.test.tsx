import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { json, mockApi, problem } from '../test-utils';
import { FakeSession } from '../meeting/fakeSession';
import type { LaunchOptions } from '../api';
import { ConferencePage } from './ConferencePage';

const key = 'AbCdEfGhIjKlMnOpQrSt_g';
const url = `https://meet.example.test/conference/${key}`;
const token = 'signed-launch-value';
const lookupPath = `/api/conferences/${key}?launch=${token}`;
const joinInfo = () =>
  json({
    serverUrl: 'wss://rtc.example.test',
    accessToken: 't',
    participantId: 'p',
    displayName: 'Alice',
  });

/** A link from the integration API; the server confirms its options (or not: null). */
function openLink(launch: LaunchOptions | null, displayName: string | null = 'Alice') {
  window.history.replaceState(null, '', `/conference/${key}?launch=${token}`);
  const sessions: FakeSession[] = [];
  const createSession = vi.fn(() => {
    const session = new FakeSession();
    sessions.push(session);
    return session;
  });
  const api = mockApi({
    'GET /api/identity': () => json({ displayName }),
    'PUT /api/identity': () => json({ displayName: 'Bob' }),
    [`GET ${lookupPath}`]: () => json({ key, url, launch }),
    [`GET /api/conferences/${key}`]: () => json({ key, url }),
    [`POST /api/conferences/${key}/join`]: joinInfo,
  });
  render(<ConferencePage conferenceKey={key} createSession={createSession} />);
  const joins = () => api.calls.filter((call) => call.path.endsWith('/join')).length;
  return { ...api, createSession, joins, sessions };
}

describe('ConferencePage with launch options', () => {
  afterEach(() => window.history.replaceState(null, '', '/'));

  it('joins at once with the confirmed devices, from a clean address, and only once', async () => {
    const { createSession, joins, calls } = openLink({
      camera: true,
      microphone: true,
      joinDirectly: true,
    });

    expect(await screen.findByRole('toolbar', { name: 'Meeting controls' })).toBeInTheDocument();
    expect(createSession).toHaveBeenCalledWith(expect.anything(), {
      camera: true,
      microphone: true,
    });
    expect(calls.some((call) => call.path === lookupPath)).toBe(true);
    expect(window.location.search).toBe('');
    expect(window.location.pathname).toBe(`/conference/${key}`);

    // Back on the pre-join screen: the plain page, devices off, no second automatic join.
    await userEvent.click(screen.getByRole('button', { name: 'Leave' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Rejoin' }));
    expect(await screen.findByRole('heading', { name: 'Ready to join?' })).toBeInTheDocument();
    expect(screen.getByRole('switch', { name: 'Camera' })).not.toBeChecked();
    expect(screen.getByRole('switch', { name: 'Microphone' })).not.toBeChecked();
    expect(joins()).toBe(1);
    expect(screen.getByLabelText('Invitation link')).toHaveValue(url);
  });

  it.each(['the lookup', 'the name'])(
    'keeps the options when %s fails first: trying again joins at once',
    async (failing) => {
      window.history.replaceState(null, '', `/conference/${key}?launch=${token}`);
      let failed = false;
      const failsOnce = (what: string, answer: () => Response) => () => {
        if (what !== failing || failed) return answer();
        failed = true;
        return problem(503, 'urn:meety:server-busy', 'Busy.');
      };
      const { calls } = mockApi({
        'GET /api/identity': failsOnce('the name', () => json({ displayName: 'Alice' })),
        [`GET ${lookupPath}`]: failsOnce('the lookup', () =>
          json({ key, url, launch: { camera: false, microphone: true, joinDirectly: true } }),
        ),
        [`POST /api/conferences/${key}/join`]: joinInfo,
      });
      const createSession = vi.fn(() => new FakeSession());
      render(<ConferencePage conferenceKey={key} createSession={createSession} />);

      await userEvent.click(await screen.findByRole('button', { name: 'Try again' }));

      expect(await screen.findByRole('toolbar', { name: 'Meeting controls' })).toBeInTheDocument();
      expect(createSession).toHaveBeenCalledWith(expect.anything(), {
        camera: false,
        microphone: true,
      });
      expect(calls.filter((call) => call.path.endsWith('/join'))).toHaveLength(1);
    },
  );

  it('ignores a launch value the server does not confirm: plain page, devices off', async () => {
    const { joins } = openLink(null);

    expect(await screen.findByRole('heading', { name: 'Ready to join?' })).toBeInTheDocument();
    expect(screen.getByRole('switch', { name: 'Camera' })).not.toBeChecked();
    expect(screen.getByRole('switch', { name: 'Microphone' })).not.toBeChecked();
    expect(joins()).toBe(0);
    expect(window.location.search).toBe('');
  });

  it('presets the switches without joining when only devices are asked for', async () => {
    const { joins } = openLink({ camera: true, microphone: false, joinDirectly: false });

    expect(await screen.findByRole('heading', { name: 'Ready to join?' })).toBeInTheDocument();
    expect(screen.getByRole('switch', { name: 'Camera' })).toBeChecked();
    expect(screen.getByRole('switch', { name: 'Microphone' })).not.toBeChecked();
    expect(screen.getByText('Your browser asks for permission when you join.')).toBeInTheDocument();
    expect(joins()).toBe(0);
  });

  it('asks a visitor without a name first, then joins at once', async () => {
    const { createSession } = openLink(
      { camera: false, microphone: true, joinDirectly: true },
      null,
    );

    await userEvent.type(await screen.findByLabelText('Your name'), 'Bob');
    expect(createSession).not.toHaveBeenCalled();
    await userEvent.click(screen.getByRole('button', { name: 'Continue' }));

    expect(await screen.findByRole('toolbar', { name: 'Meeting controls' })).toBeInTheDocument();
    expect(createSession).toHaveBeenCalledWith(expect.anything(), {
      camera: false,
      microphone: true,
    });
  });

  it('shows the pre-join screen with the reason when joining at once fails, without retrying', async () => {
    window.history.replaceState(null, '', `/conference/${key}?launch=${token}`);
    const { calls } = mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET ${lookupPath}`]: () =>
        json({ key, url, launch: { camera: true, microphone: false, joinDirectly: true } }),
      [`POST /api/conferences/${key}/join`]: () =>
        problem(409, 'urn:meety:conference-full', 'The meeting is full.'),
    });
    render(<ConferencePage conferenceKey={key} createSession={() => new FakeSession()} />);

    expect(await screen.findByRole('alert')).toHaveTextContent(/full/u);
    expect(screen.getByRole('heading', { name: 'Ready to join?' })).toBeInTheDocument();
    expect(screen.getByRole('switch', { name: 'Camera' })).toBeChecked();
    await waitFor(() =>
      expect(calls.filter((call) => call.path.endsWith('/join'))).toHaveLength(1),
    );
  });

  it('says which devices are on after joining at once, until OK', async () => {
    const { sessions } = openLink({ camera: true, microphone: true, joinDirectly: true });
    await screen.findByRole('toolbar', { name: 'Meeting controls' });

    // The meeting view follows the session from an effect, which a busy machine may run after the
    // toolbar showed: the snapshot is kept, so the view shows it once it follows.
    act(() => sessions[0]?.emit({ status: 'connected', cameraOn: true, microphoneOn: false }));
    expect(await screen.findByText('You joined with your camera on.')).toBeInTheDocument();
    act(() => sessions[0]?.emit({ microphoneOn: true }));
    expect(screen.getByText('You joined with your camera and microphone on.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'OK' }));
    expect(screen.queryByText(/^You joined with/u)).not.toBeInTheDocument();
  });

  it('closes the page on leaving when asked, and says so where the browser keeps it open', async () => {
    const close = vi.spyOn(window, 'close').mockImplementation(() => undefined);
    try {
      const { sessions } = openLink({
        camera: false,
        microphone: false,
        joinDirectly: true,
        closeOnLeave: true,
      });
      await screen.findByRole('toolbar', { name: 'Meeting controls' });
      expect(close).not.toHaveBeenCalled();

      await userEvent.click(screen.getByRole('button', { name: 'Leave' }));

      expect(await screen.findByText('You can close this tab.')).toBeInTheDocument();
      expect(sessions[0]?.calls).toContain('leave');
      expect(close).toHaveBeenCalled();
      expect(screen.queryByRole('link', { name: 'Back to start' })).not.toBeInTheDocument();

      // Rejoining keeps the visit's choice: leaving again closes again.
      close.mockClear();
      await userEvent.click(screen.getByRole('button', { name: 'Rejoin' }));
      await userEvent.click(await screen.findByRole('button', { name: 'Join meeting' }));
      await userEvent.click(await screen.findByRole('button', { name: 'Leave' }));
      expect(await screen.findByText('You can close this tab.')).toBeInTheDocument();
      expect(close).toHaveBeenCalled();
    } finally {
      close.mockRestore();
    }
  });

  it('keeps the page and its ways on after leaving without the option', async () => {
    const close = vi.spyOn(window, 'close').mockImplementation(() => undefined);
    try {
      openLink({ camera: false, microphone: false, joinDirectly: true });
      await userEvent.click(await screen.findByRole('button', { name: 'Leave' }));

      expect(await screen.findByRole('link', { name: 'Back to start' })).toBeInTheDocument();
      expect(screen.queryByText('You can close this tab.')).not.toBeInTheDocument();
      expect(close).not.toHaveBeenCalled();
    } finally {
      close.mockRestore();
    }
  });

  it('does not close when the meeting ends for another reason', async () => {
    const close = vi.spyOn(window, 'close').mockImplementation(() => undefined);
    try {
      const { sessions } = openLink({
        camera: false,
        microphone: false,
        joinDirectly: true,
        closeOnLeave: true,
      });
      await screen.findByRole('toolbar', { name: 'Meeting controls' });
      act(() => sessions[0]?.emit({ status: 'disconnected', endReason: 'connection-lost' }));

      expect(await screen.findByRole('button', { name: 'Try again' })).toBeInTheDocument();
      expect(close).not.toHaveBeenCalled();
    } finally {
      close.mockRestore();
    }
  });

  it('shows no such notice after an ordinary join', async () => {
    const { sessions } = openLink({ camera: true, microphone: false, joinDirectly: false });
    await userEvent.click(await screen.findByRole('button', { name: 'Join meeting' }));
    await screen.findByRole('toolbar', { name: 'Meeting controls' });

    act(() => sessions[0]?.emit({ status: 'connected', cameraOn: true }));
    expect(screen.queryByText(/^You joined with/u)).not.toBeInTheDocument();
  });
});
