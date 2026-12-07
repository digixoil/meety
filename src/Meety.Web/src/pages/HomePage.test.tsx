import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expectNoMediaAccess, json, mockApi, problem, watchMediaDevices } from '../test-utils';
import { HomePage } from './HomePage';

const key = 'AbCdEfGhIjKlMnOpQrSt_g';

describe('HomePage', () => {
  beforeEach(() => window.history.replaceState(null, '', '/'));
  afterEach(() => localStorage.clear());

  it('asks a first-time visitor for a name, then offers to start', async () => {
    const media = watchMediaDevices();
    const { calls } = mockApi({
      'GET /api/identity': () => json({ displayName: null }),
      'PUT /api/identity': () => json({ displayName: 'Alice' }),
    });
    render(<HomePage />);

    await userEvent.type(await screen.findByLabelText('Your name'), '  Alice ');
    await userEvent.click(screen.getByRole('button', { name: 'Continue' }));

    expect(await screen.findByRole('button', { name: 'Start a meeting' })).toBeInTheDocument();
    expect(screen.getByText('Alice')).toBeInTheDocument();
    expect(calls.find((call) => call.method === 'PUT')?.body).toEqual({ displayName: '  Alice ' });
    expectNoMediaAccess(media);
  });

  it('rejects an empty name without calling the server', async () => {
    const { calls } = mockApi({ 'GET /api/identity': () => json({ displayName: null }) });
    render(<HomePage />);

    await userEvent.click(await screen.findByRole('button', { name: 'Continue' }));

    expect(screen.getByRole('alert')).toHaveTextContent('Enter a name');
    expect(calls.some((call) => call.method === 'PUT')).toBe(false);
  });

  it('shows the server validation message', async () => {
    mockApi({
      'GET /api/identity': () => json({ displayName: null }),
      'PUT /api/identity': () =>
        new Response(
          JSON.stringify({
            title: 'Invalid display name',
            detail: 'The display name can have at most 64 characters.',
          }),
          {
            status: 400,
            headers: { 'Content-Type': 'application/problem+json' },
          },
        ),
    });
    render(<HomePage />);

    await userEvent.type(await screen.findByLabelText('Your name'), 'x');
    await userEvent.click(screen.getByRole('button', { name: 'Continue' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('at most 64 characters');
  });

  it('tells the user which address to open when the origin is wrong', async () => {
    mockApi({
      'GET /api/identity': () => json({ displayName: null }),
      'PUT /api/identity': () =>
        new Response(
          JSON.stringify({
            type: 'urn:meety:wrong-origin',
            title: 'Cross-origin request rejected',
            detail:
              'Changes are accepted only from https://meet.localhost. Open Meety at that address.',
          }),
          { status: 403, headers: { 'Content-Type': 'application/problem+json' } },
        ),
    });
    render(<HomePage />);

    await userEvent.type(await screen.findByLabelText('Your name'), 'Russlan');
    await userEvent.click(screen.getByRole('button', { name: 'Continue' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Open Meety at that address');
    expect(screen.getByRole('alert')).toHaveTextContent('https://meet.localhost');
  });

  it('starts a meeting and navigates to it', async () => {
    const media = watchMediaDevices();
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      'POST /api/conferences': () =>
        json({ key, url: `https://meet.example.test/conference/${key}` }, 201),
    });
    render(<HomePage />);

    await userEvent.click(await screen.findByRole('button', { name: 'Start a meeting' }));

    expect(window.location.pathname).toBe(`/conference/${key}`);
    expectNoMediaAccess(media);
  });

  it('does not move to the new meeting when the visitor went elsewhere while it was starting', async () => {
    let answer!: (response: Response) => void;
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      'POST /api/conferences': () =>
        new Promise<Response>((resolve) => {
          answer = resolve;
        }),
    });
    const { unmount } = render(<HomePage />);
    await userEvent.click(await screen.findByRole('button', { name: 'Start a meeting' }));

    unmount(); // for example an invitation was opened meanwhile
    window.history.replaceState(null, '', '/elsewhere');
    answer(json({ key, url: `https://meet.example.test/conference/${key}` }, 201));
    await new Promise((resolve) => setTimeout(resolve, 0));

    expect(window.location.pathname).toBe('/elsewhere');
  });

  it('explains a media server outage when starting', async () => {
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      'POST /api/conferences': () => problem(503, 'urn:meety:media-unavailable'),
    });
    render(<HomePage />);

    await userEvent.click(await screen.findByRole('button', { name: 'Start a meeting' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('media server is not available');
    expect(window.location.pathname).toBe('/');
  });

  it('forgets the name', async () => {
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      'DELETE /api/identity': () => new Response(null, { status: 204 }),
    });
    render(<HomePage />);

    await userEvent.click(await screen.findByRole('button', { name: 'Forget me' }));

    expect(await screen.findByLabelText('Your name')).toHaveValue('');
  });

  it('forgets a chosen time zone with the name', async () => {
    localStorage.setItem('meety.timeZone', 'Asia/Tokyo');
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      'DELETE /api/identity': () => new Response(null, { status: 204 }),
    });
    render(<HomePage />);

    await userEvent.click(await screen.findByRole('button', { name: 'Forget me' }));

    expect(await screen.findByLabelText('Your name')).toHaveValue('');
    expect(localStorage.getItem('meety.timeZone')).toBeNull();
  });

  it('opens a pasted invitation link from this site only', async () => {
    mockApi({ 'GET /api/identity': () => json({ displayName: 'Alice' }) });
    render(<HomePage />);
    const input = await screen.findByLabelText('Have an invitation link?');

    await userEvent.type(input, `https://evil.example/conference/${key}`);
    await userEvent.click(screen.getByRole('button', { name: 'Open' }));
    expect(screen.getByRole('alert')).toHaveTextContent('Paste a Meety invitation link');

    await userEvent.clear(input);
    await userEvent.type(input, `${window.location.origin}/conference/${key}`);
    await userEvent.click(screen.getByRole('button', { name: 'Open' }));
    expect(window.location.pathname).toBe(`/conference/${key}`);
  });

  describe('starting on a server that asks for a code', () => {
    const named = () => json({ displayName: 'Alice' });

    it('shows the code field and sends the code', async () => {
      const { calls } = mockApi({
        'GET /api/identity': named,
        'GET /api/features': () => json({ creationCodeRequired: true }),
        'POST /api/conferences': () =>
          json({ key, url: `https://meet.example.test/conference/${key}` }, 201),
      });
      render(<HomePage />);

      await userEvent.type(await screen.findByLabelText('Code to start a meeting'), 'secret-code');
      await userEvent.click(screen.getByRole('button', { name: 'Start a meeting' }));

      expect(calls.find((call) => call.method === 'POST')?.body).toEqual({
        creationCode: 'secret-code',
      });
      expect(window.location.pathname).toBe(`/conference/${key}`);
    });

    it('asks for the code without calling the server when it is empty', async () => {
      const { calls } = mockApi({
        'GET /api/identity': named,
        'GET /api/features': () => json({ creationCodeRequired: true }),
      });
      render(<HomePage />);
      await screen.findByLabelText('Code to start a meeting');

      await userEvent.click(screen.getByRole('button', { name: 'Start a meeting' }));

      expect(screen.getByRole('alert')).toHaveTextContent('Enter the code');
      expect(calls.some((call) => call.method === 'POST')).toBe(false);
    });

    it('explains a wrong code', async () => {
      mockApi({
        'GET /api/identity': named,
        'GET /api/features': () => json({ creationCodeRequired: true }),
        'POST /api/conferences': () =>
          new Response(
            JSON.stringify({
              type: 'urn:meety:creation-code-invalid',
              title: 'Wrong code',
              detail: 'The code is not correct.',
            }),
            {
              status: 403,
              headers: { 'Content-Type': 'application/problem+json' },
            },
          ),
      });
      render(<HomePage />);

      await userEvent.type(await screen.findByLabelText('Code to start a meeting'), 'nope');
      await userEvent.click(screen.getByRole('button', { name: 'Start a meeting' }));

      expect(await screen.findByRole('alert')).toHaveTextContent('The code is not correct.');
      expect(window.location.pathname).toBe('/');
    });

    it('shows the code field when the server starts asking for one', async () => {
      mockApi({
        'GET /api/identity': named,
        'POST /api/conferences': () => problem(403, 'urn:meety:creation-code-required'),
      });
      render(<HomePage />);

      await userEvent.click(await screen.findByRole('button', { name: 'Start a meeting' }));

      expect(await screen.findByLabelText('Code to start a meeting')).toBeInTheDocument();
    });
  });

  it.each([
    [429, 'urn:meety:rate-limited', 'Try again in 42 seconds.'],
    [
      503,
      'urn:meety:capacity-reached',
      'Too many meetings are running right now. Try again later.',
    ],
  ])('explains a %i refusal (%s)', async (status, type, detail) => {
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      'POST /api/conferences': () =>
        new Response(JSON.stringify({ type, title: 'Refused', detail }), {
          status,
          headers: { 'Content-Type': 'application/problem+json' },
        }),
    });
    render(<HomePage />);

    await userEvent.click(await screen.findByRole('button', { name: 'Start a meeting' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(detail);
  });

  it('offers planning only where the server supports it', async () => {
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      'GET /api/features': () => json({ creationCodeRequired: false }),
    });
    render(<HomePage />);

    await screen.findByRole('button', { name: 'Start a meeting' });
    expect(screen.queryByRole('button', { name: 'Plan for later' })).not.toBeInTheDocument();
  });

  it('plans a meeting: one link to copy, nothing started, no device touched', async () => {
    const media = watchMediaDevices();
    const token =
      'ARAREhMUFRYXGBkaGxwdHh9rH7AQax-3GGsfxShC0yX24BZTw0ok61rUG25K-7JLqrqHBe3Zx4UcrTS8mA';
    const { calls } = mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      'GET /api/features': () => json({ creationCodeRequired: false, schedulingAvailable: true }),
      'POST /api/scheduled-meetings': (init) => {
        const body = JSON.parse(String(init?.body)) as {
          startsAt: string;
          endsAt: string;
          opensAt: string;
        };
        return json(
          {
            key: token,
            url: `https://meet.example.test/conference/${token}`,
            schedule: { ...body, now: body.opensAt, state: 'notYetOpen', running: false },
          },
          201,
        );
      },
    });
    render(<HomePage />);

    await userEvent.click(await screen.findByRole('button', { name: 'Plan for later' }));
    await userEvent.click(screen.getByRole('button', { name: 'Create link' }));

    expect(await screen.findByRole('heading', { name: /^Planned: / })).toBeInTheDocument();
    expect(screen.getByLabelText('Invitation link')).toHaveValue(
      `https://meet.example.test/conference/${token}`,
    );
    expect(screen.getByText(/Meety does not keep it/u)).toBeInTheDocument();
    const sent = calls.find((call) => call.path === '/api/scheduled-meetings')?.body as {
      startsAt: string;
      endsAt: string;
      opensAt: string;
      creationCode?: string;
    };
    expect(Date.parse(sent.endsAt) - Date.parse(sent.startsAt)).toBe(60 * 60_000);
    expect(Date.parse(sent.startsAt) - Date.parse(sent.opensAt)).toBe(15 * 60_000);
    expect(sent.creationCode).toBeUndefined();
    expect(calls.some((call) => call.path === '/api/conferences')).toBe(false);
    expect(window.location.pathname).toBe('/');
    expectNoMediaAccess(media);
  });

  it('asks for the code before planning on a server that needs one', async () => {
    const { calls } = mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      'GET /api/features': () => json({ creationCodeRequired: true, schedulingAvailable: true }),
    });
    render(<HomePage />);

    await userEvent.click(await screen.findByRole('button', { name: 'Plan for later' }));
    await userEvent.click(screen.getByRole('button', { name: 'Create link' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Enter the code above to plan a meeting.',
    );
    expect(calls.some((call) => call.path === '/api/scheduled-meetings')).toBe(false);
  });

  it('refuses a time the clocks repeat instead of guessing it', async () => {
    vi.stubEnv('TZ', 'Europe/Stockholm');
    try {
      const { calls } = mockApi({
        'GET /api/identity': () => json({ displayName: 'Alice' }),
        'GET /api/features': () => json({ creationCodeRequired: false, schedulingAvailable: true }),
      });
      render(<HomePage />);

      await userEvent.click(await screen.findByRole('button', { name: 'Plan for later' }));
      fireEvent.change(screen.getByLabelText('Date'), { target: { value: '2026-10-25' } });
      fireEvent.change(screen.getByLabelText('From'), { target: { value: '02:30' } });
      fireEvent.change(screen.getByLabelText('To'), { target: { value: '04:00' } });
      await userEvent.click(screen.getByRole('button', { name: 'Create link' }));

      expect(await screen.findByRole('alert')).toHaveTextContent(
        '02:30 happens twice that day (clocks go back). Choose another time.',
      );
      expect(calls.some((call) => call.path === '/api/scheduled-meetings')).toBe(false);
    } finally {
      vi.unstubAllEnvs();
    }
  });

  it('plans in a chosen time zone; the times stay as typed and mean that zone', async () => {
    vi.stubEnv('TZ', 'Europe/Stockholm');
    try {
      const { calls } = mockApi({
        'GET /api/identity': () => json({ displayName: 'Alice' }),
        'GET /api/features': () => json({ creationCodeRequired: false, schedulingAvailable: true }),
        'POST /api/scheduled-meetings': () =>
          json(
            {
              key,
              url: `https://meet.example.test/conference/${key}`,
              schedule: {
                opensAt: '2026-12-14T14:45:00Z',
                startsAt: '2026-12-14T15:00:00Z',
                endsAt: '2026-12-14T16:00:00Z',
                now: '2026-12-07T12:00:00Z',
                state: 'notYetOpen',
                running: false,
              },
            },
            201,
          ),
      });
      render(<HomePage />);

      await userEvent.click(await screen.findByRole('button', { name: 'Plan for later' }));
      expect(screen.getByText(/^Times in Europe\/Stockholm/u)).toBeInTheDocument();
      fireEvent.change(screen.getByLabelText('Date'), { target: { value: '2026-12-14' } });
      fireEvent.change(screen.getByLabelText('From'), { target: { value: '10:00' } });
      fireEvent.change(screen.getByLabelText('To'), { target: { value: '11:00' } });

      await userEvent.click(screen.getByRole('button', { name: 'Change time zone' }));
      const zone = screen.getByLabelText('Time zone');
      await userEvent.clear(zone);
      await userEvent.type(zone, 'New York{Enter}');

      expect(screen.getByText(/^Times in America\/New York \(GMT-5\)/u)).toBeInTheDocument();
      expect(localStorage.getItem('meety.timeZone')).toBe('America/New_York');
      expect(calls.some((call) => call.path === '/api/scheduled-meetings')).toBe(false);

      await userEvent.click(screen.getByRole('button', { name: 'Create link' }));
      expect(await screen.findByRole('heading', { name: /^Planned/u })).toHaveTextContent(
        /10:00.*11:00/u,
      );
      const sent = calls.find((call) => call.path === '/api/scheduled-meetings')?.body as {
        startsAt: string;
        endsAt: string;
      };
      expect(sent.startsAt).toBe('2026-12-14T15:00:00.000Z');
      expect(sent.endsAt).toBe('2026-12-14T16:00:00.000Z');
    } finally {
      vi.unstubAllEnvs();
    }
  });

  it('refuses an unknown zone and goes back to the device zone on request', async () => {
    vi.stubEnv('TZ', 'Europe/Stockholm');
    localStorage.setItem('meety.timeZone', 'Asia/Tokyo');
    try {
      mockApi({
        'GET /api/identity': () => json({ displayName: 'Alice' }),
        'GET /api/features': () => json({ creationCodeRequired: false, schedulingAvailable: true }),
      });
      render(<HomePage />);

      await userEvent.click(await screen.findByRole('button', { name: 'Plan for later' }));
      expect(screen.getByText(/^Times in Asia\/Tokyo/u)).toBeInTheDocument();
      await userEvent.click(screen.getByRole('button', { name: 'Change time zone' }));
      const zone = screen.getByLabelText('Time zone');
      await userEvent.clear(zone);
      await userEvent.type(zone, 'Atlantis');
      await userEvent.click(screen.getByRole('button', { name: 'Save' }));
      expect(screen.getByRole('alert')).toHaveTextContent('Unknown time zone.');
      expect(localStorage.getItem('meety.timeZone')).toBe('Asia/Tokyo');

      await userEvent.click(
        screen.getByRole('button', { name: "Use this device's (Europe/Stockholm)" }),
      );
      expect(screen.getByText(/^Times in Europe\/Stockholm/u)).toBeInTheDocument();
      expect(localStorage.getItem('meety.timeZone')).toBeNull();
    } finally {
      vi.unstubAllEnvs();
    }
  });
});
