import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expectNoMediaAccess, json, mockApi, problem, watchMediaDevices } from '../test-utils';
import { FakeSession } from '../meeting/fakeSession';
import { ConferencePage } from './ConferencePage';

const key = 'AbCdEfGhIjKlMnOpQrSt_g';
const url = `https://meet.example.test/conference/${key}`;
const conference = () => json({ key, url });

describe('ConferencePage', () => {
  it('shows the unavailable page for an ended meeting', async () => {
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: () => problem(404, 'urn:meety:conference-not-found'),
    });

    render(<ConferencePage conferenceKey={key} />);

    expect(
      await screen.findByRole('heading', { name: 'This meeting is not available' }),
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Back to start' })).toHaveAttribute('href', '/');
  });

  it('distinguishes a temporary outage from a missing meeting', async () => {
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: () => problem(503, 'urn:meety:media-unavailable'),
    });

    render(<ConferencePage conferenceKey={key} />);

    expect(
      await screen.findByRole('heading', { name: 'Meeting not reachable right now' }),
    ).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent('media server is not available');
  });

  it('asks a visitor without a name, then shows the pre-join screen with devices off', async () => {
    const media = watchMediaDevices();
    mockApi({
      'GET /api/identity': () => json({ displayName: null }),
      'PUT /api/identity': () => json({ displayName: 'Bob' }),
      [`GET /api/conferences/${key}`]: conference,
    });

    render(<ConferencePage conferenceKey={key} />);
    await userEvent.type(await screen.findByLabelText('Your name'), 'Bob');
    await userEvent.click(screen.getByRole('button', { name: 'Continue' }));

    expect(await screen.findByRole('heading', { name: 'Ready to join?' })).toBeInTheDocument();
    expect(screen.getByRole('switch', { name: 'Microphone' })).not.toBeChecked();
    expect(screen.getByRole('switch', { name: 'Camera' })).not.toBeChecked();
    expect(screen.getByLabelText('Invitation link')).toHaveValue(url);
    expectNoMediaAccess(media);
  });

  it('marks the test meeting before and during the meeting, and nothing else', async () => {
    const joinInfo = () =>
      json({
        serverUrl: 'wss://rtc.example.test',
        accessToken: 'token',
        participantId: 'p-1',
        displayName: 'Alice',
      });
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: () => json({ key, url, testMeeting: true }),
      [`POST /api/conferences/${key}/join`]: joinInfo,
    });

    const view = render(
      <ConferencePage conferenceKey={key} createSession={() => new FakeSession()} />,
    );
    await screen.findByRole('heading', { name: 'Ready to join?' });
    expect(screen.getByRole('note')).toHaveTextContent('Test meeting: this link stays valid.');
    await userEvent.click(screen.getByRole('button', { name: 'Join meeting' }));
    expect(await screen.findByRole('note')).toHaveTextContent(/^Test meeting$/u);
    view.unmount();

    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: () => json({ key, url, testMeeting: false }),
      [`POST /api/conferences/${key}/join`]: joinInfo,
    });
    render(<ConferencePage conferenceKey={key} createSession={() => new FakeSession()} />);
    await screen.findByRole('heading', { name: 'Ready to join?' });
    expect(screen.queryByRole('note')).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Join meeting' }));
    await screen.findByRole('region', { name: 'Meeting' });
    expect(screen.queryByRole('note')).not.toBeInTheDocument();
  });

  it('joins with an explicit click into the meeting with devices untouched', async () => {
    const media = watchMediaDevices();
    const sessions: FakeSession[] = [];
    const { calls } = mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: conference,
      [`POST /api/conferences/${key}/join`]: () =>
        json({
          serverUrl: 'wss://rtc.example.test',
          accessToken: 'token',
          participantId: 'p-1',
          displayName: 'Alice',
        }),
    });
    const createSession = vi.fn(() => {
      const session = new FakeSession();
      sessions.push(session);
      return session;
    });

    render(<ConferencePage conferenceKey={key} createSession={createSession} />);
    await screen.findByRole('heading', { name: 'Ready to join?' });
    expect(calls.some((call) => call.path.endsWith('/join'))).toBe(false);

    await userEvent.click(screen.getByRole('button', { name: 'Join meeting' }));

    expect(await screen.findByRole('toolbar', { name: 'Meeting controls' })).toBeInTheDocument();
    expect(createSession).toHaveBeenCalledWith(
      {
        serverUrl: 'wss://rtc.example.test',
        accessToken: 'token',
        participantId: 'p-1',
        displayName: 'Alice',
      },
      { microphone: false, camera: false },
    );
    expect(sessions[0]?.calls).toEqual(['connect']);
    expect(window.localStorage.length).toBe(0);
    expect(window.sessionStorage.length).toBe(0);
    expect(window.location.href).not.toContain('token');
    expectNoMediaAccess(media);
  });

  it('passes the pre-join switches to the meeting without touching a device', async () => {
    const media = watchMediaDevices();
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: conference,
      [`POST /api/conferences/${key}/join`]: () =>
        json({
          serverUrl: 'wss://rtc.example.test',
          accessToken: 'token',
          participantId: 'p-1',
          displayName: 'Alice',
        }),
    });
    const createSession = vi.fn(() => new FakeSession());

    render(<ConferencePage conferenceKey={key} createSession={createSession} />);
    await userEvent.click(await screen.findByRole('switch', { name: 'Camera' }));
    expect(screen.getByRole('switch', { name: 'Camera' })).toBeChecked();
    expect(screen.getByText(/asks for permission when you join/u)).toBeInTheDocument();
    expectNoMediaAccess(media);
    await userEvent.click(screen.getByRole('button', { name: 'Join meeting' }));

    await screen.findByRole('toolbar', { name: 'Meeting controls' });
    expect(createSession).toHaveBeenCalledWith(expect.anything(), {
      microphone: false,
      camera: true,
    });
    expect(window.localStorage.length).toBe(0);
    expect(window.sessionStorage.length).toBe(0);
    expectNoMediaAccess(media);
  });

  it('keeps the choice made at the click while joining: switches and name are locked', async () => {
    let answer!: (response: Response) => void;
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: conference,
      [`POST /api/conferences/${key}/join`]: () =>
        new Promise<Response>((resolve) => {
          answer = resolve;
        }),
    });
    const createSession = vi.fn(() => new FakeSession());
    render(<ConferencePage conferenceKey={key} createSession={createSession} />);
    await userEvent.click(await screen.findByRole('switch', { name: 'Camera' }));
    await userEvent.click(screen.getByRole('button', { name: 'Join meeting' }));

    const camera = screen.getByRole('switch', { name: 'Camera' });
    expect(camera).toBeDisabled();
    expect(screen.getByRole('switch', { name: 'Microphone' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Change name' })).toBeDisabled();
    await userEvent.click(camera);
    expect(camera).toBeChecked();

    answer(
      json({
        serverUrl: 'wss://rtc.example.test',
        accessToken: 'token',
        participantId: 'p-1',
        displayName: 'Alice',
      }),
    );
    await screen.findByRole('toolbar', { name: 'Meeting controls' });
    expect(createSession).toHaveBeenCalledWith(expect.anything(), {
      microphone: false,
      camera: true,
    });
  });

  it('creates no meeting when the page is gone before the join answer arrives', async () => {
    let answer!: (response: Response) => void;
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: conference,
      [`POST /api/conferences/${key}/join`]: () =>
        new Promise<Response>((resolve) => {
          answer = resolve;
        }),
    });
    const createSession = vi.fn(() => new FakeSession());
    const { unmount } = render(
      <ConferencePage conferenceKey={key} createSession={createSession} />,
    );
    await userEvent.click(await screen.findByRole('button', { name: 'Join meeting' }));

    unmount();
    answer(
      json({
        serverUrl: 'wss://rtc.example.test',
        accessToken: 'token',
        participantId: 'p-1',
        displayName: 'Alice',
      }),
    );
    await new Promise((resolve) => setTimeout(resolve, 0));

    expect(createSession).not.toHaveBeenCalled();
  });

  it('returns to the pre-join screen after leaving, ready for a fresh join', async () => {
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: conference,
      [`POST /api/conferences/${key}/join`]: () =>
        json({
          serverUrl: 'wss://rtc.example.test',
          accessToken: 'token',
          participantId: 'p-1',
          displayName: 'Alice',
        }),
    });

    render(<ConferencePage conferenceKey={key} createSession={() => new FakeSession()} />);
    await userEvent.click(await screen.findByRole('switch', { name: 'Microphone' }));
    await userEvent.click(screen.getByRole('button', { name: 'Join meeting' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Leave' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Rejoin' }));

    expect(await screen.findByRole('heading', { name: 'Ready to join?' })).toBeInTheDocument();
    // The switches are off again: a new join starts with nothing unless chosen again.
    expect(screen.getByRole('switch', { name: 'Microphone' })).not.toBeChecked();
  });

  it('shows the unavailable page when the meeting ends before joining', async () => {
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: conference,
      [`POST /api/conferences/${key}/join`]: () => problem(404, 'urn:meety:conference-not-found'),
    });

    render(<ConferencePage conferenceKey={key} />);
    await userEvent.click(await screen.findByRole('button', { name: 'Join meeting' }));

    expect(
      await screen.findByRole('heading', { name: 'This meeting is not available' }),
    ).toBeInTheDocument();
  });

  it('tells the visitor when the meeting is full and keeps the pre-join screen', async () => {
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Carol' }),
      [`GET /api/conferences/${key}`]: conference,
      [`POST /api/conferences/${key}/join`]: () =>
        new Response(
          JSON.stringify({
            type: 'urn:meety:conference-full',
            title: 'Meeting full',
            detail: 'The meeting is full. Try again later.',
          }),
          { status: 409, headers: { 'Content-Type': 'application/problem+json' } },
        ),
    });

    render(<ConferencePage conferenceKey={key} createSession={() => new FakeSession()} />);
    await userEvent.click(await screen.findByRole('button', { name: 'Join meeting' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'The meeting is full. Try again later.',
    );
    expect(screen.getByRole('button', { name: 'Join meeting' })).toBeEnabled();
  });

  it('asks for the name again when the server no longer has it', async () => {
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: conference,
      [`POST /api/conferences/${key}/join`]: () => problem(400, 'urn:meety:display-name-required'),
    });

    render(<ConferencePage conferenceKey={key} />);
    await userEvent.click(await screen.findByRole('button', { name: 'Join meeting' }));

    expect(await screen.findByLabelText('Your name')).toBeInTheDocument();
  });

  it('copies the invitation link', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText } });
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: conference,
    });

    render(<ConferencePage conferenceKey={key} />);
    await userEvent.click(await screen.findByRole('button', { name: 'Copy link' }));

    expect(writeText).toHaveBeenCalledWith(url);
    expect(await screen.findByText(/Link copied/)).toBeInTheDocument();
    // After a moment the note about who can join is back.
    expect(
      await screen.findByText(
        'Anyone with this link can join while the meeting exists.',
        {},
        { timeout: 3000 },
      ),
    ).toBeInTheDocument();
  });
});
