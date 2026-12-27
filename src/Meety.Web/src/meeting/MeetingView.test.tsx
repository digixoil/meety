import { act, fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { StrictMode } from 'react';
import { expectNoMediaAccess, watchMediaDevices } from '../test-utils';
import { FakeSession, participant } from './fakeSession';
import { MeetingView } from './MeetingView';
import { cameraSide, describeDeviceError } from './session';
import { playCue, setSoundsEnabled, unlockSounds } from './sounds';

vi.mock('./sounds', () => ({
  playCue: vi.fn(),
  unlockSounds: vi.fn(),
  setSoundsEnabled: vi.fn(),
  soundsEnabled: vi.fn(() => true),
}));

function renderMeeting(session = new FakeSession()) {
  const onRejoin = vi.fn();
  const onGone = vi.fn();
  const view = render(
    <MeetingView
      session={session}
      inviteUrl="https://meet.example.test/conference/x"
      onRejoin={onRejoin}
      onGone={onGone}
    />,
  );
  return { session, onRejoin, onGone, ...view };
}

const connected = {
  status: 'connected' as const,
  participants: [
    participant({ id: 'me', name: 'Alice', isLocal: true }),
    participant({ id: 'p2', name: 'Bob Stone', microphoneOn: true }),
  ],
};

describe('MeetingView', () => {
  it('connects on mount with every device off and no capture', async () => {
    const media = watchMediaDevices();
    const { session } = renderMeeting();
    act(() => session.emit(connected));

    expect(session.calls).toEqual(['connect']);
    expect(screen.getByRole('button', { name: 'Microphone: off' })).toHaveAttribute(
      'aria-pressed',
      'false',
    );
    expect(screen.getByRole('button', { name: 'Camera: off' })).toHaveAttribute(
      'aria-pressed',
      'false',
    );
    expect(screen.getByRole('button', { name: 'Share screen: off' })).toBeInTheDocument();
    expect(await screen.findByText('Alice (you)')).toBeInTheDocument();
    expect(screen.getByText('BS')).toBeInTheDocument();
    expectNoMediaAccess(media);
  });

  it('turns devices on and off only through explicit clicks', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected));

    await userEvent.click(screen.getByRole('button', { name: 'Microphone: off' }));
    act(() => session.emit({ microphoneOn: true }));
    await userEvent.click(screen.getByRole('button', { name: 'Microphone: on' }));
    await userEvent.click(screen.getByRole('button', { name: 'Camera: off' }));
    await userEvent.click(screen.getByRole('button', { name: 'Share screen: off' }));

    expect(session.calls).toEqual([
      'connect',
      'microphone:true',
      'microphone:false',
      'camera:true',
      'screen:true',
    ]);
  });

  it('disables controls while connecting, reconnecting or busy', () => {
    const { session } = renderMeeting();
    expect(screen.getByRole('button', { name: 'Microphone: off' })).toHaveAttribute(
      'aria-disabled',
      'true',
    );

    act(() => session.emit({ ...connected, status: 'reconnecting' }));
    expect(screen.getByText('Connection lost. Reconnecting…')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Camera: off' })).toHaveAttribute(
      'aria-disabled',
      'true',
    );

    act(() => session.emit({ status: 'connected', busy: true }));
    expect(screen.getByRole('button', { name: 'Camera: off' })).toHaveAttribute(
      'aria-disabled',
      'true',
    );
  });

  it('lets a device that is on be turned off while reconnecting or busy', async () => {
    const { session } = renderMeeting();
    act(() =>
      session.emit({ ...connected, status: 'reconnecting', microphoneOn: true, screenOn: true }),
    );
    const microphone = screen.getByRole('button', { name: 'Microphone: on' });
    expect(microphone).toHaveAttribute('aria-disabled', 'false');
    expect(screen.getByRole('button', { name: 'Camera: off' })).toHaveAttribute(
      'aria-disabled',
      'true',
    );
    await userEvent.click(microphone);

    act(() => session.emit({ status: 'connected', busy: true, cameraOn: true }));
    await userEvent.click(screen.getByRole('button', { name: 'Camera: on' }));
    await userEvent.click(screen.getByRole('button', { name: 'Share screen: on' }));

    expect(session.calls).toEqual(['connect', 'microphone:false', 'camera:false', 'screen:false']);
  });

  it('offers no screen share where the browser cannot share, but stops one under way', () => {
    const session = new FakeSession();
    session.canShareScreen = false;
    renderMeeting(session);
    act(() => session.emit(connected));
    expect(screen.queryByRole('button', { name: /^Share screen/ })).toBeNull();

    act(() => session.emit({ screenOn: true }));
    expect(screen.getByRole('button', { name: 'Share screen: on' })).toBeInTheDocument();
  });

  it('ignores clicks on a busy toggle and keeps it focusable', async () => {
    const { session } = renderMeeting();
    act(() => session.emit({ ...connected, busy: true }));
    const camera = screen.getByRole('button', { name: 'Camera: off' });

    await userEvent.click(camera);
    camera.focus();

    expect(session.calls).toEqual(['connect']);
    expect(camera).not.toHaveAttribute('disabled');
    expect(camera).toHaveFocus();
  });

  it('offers to turn on sound when the browser blocks autoplay', async () => {
    const { session } = renderMeeting();
    act(() => session.emit({ ...connected, canPlayAudio: false }));

    await userEvent.click(screen.getByRole('button', { name: 'Turn on sound' }));

    expect(session.calls).toContain('startAudio');
  });

  it('shows device errors without leaving the meeting', async () => {
    const { session } = renderMeeting();
    act(() => session.emit({ ...connected, deviceError: 'No camera was found.' }));

    expect(screen.getByRole('alert')).toHaveTextContent('No camera was found.');
    await userEvent.click(screen.getByRole('button', { name: 'Dismiss' }));
    expect(session.calls).toContain('clearDeviceError');
    expect(screen.getByRole('button', { name: 'Leave' })).toBeInTheDocument();
  });

  it('leaves on click and offers to rejoin', async () => {
    const { session, onRejoin } = renderMeeting();
    act(() => session.emit(connected));

    await userEvent.click(screen.getByRole('button', { name: 'Leave' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Rejoin' }));

    expect(session.calls).toContain('leave');
    expect(onRejoin).toHaveBeenCalled();
  });

  it('leaves when the page component unmounts', async () => {
    const { session, unmount } = renderMeeting();
    act(() => session.emit(connected));

    unmount();

    await vi.waitFor(() => expect(session.calls).toEqual(['connect', 'leave']));
  });

  it('connects once and stays in the meeting under StrictMode (development effect replay)', async () => {
    const session = new FakeSession();
    render(
      <StrictMode>
        <MeetingView
          session={session}
          inviteUrl="https://meet.example.test/conference/x"
          onRejoin={vi.fn()}
          onGone={vi.fn()}
        />
      </StrictMode>,
    );
    await act(() => new Promise((resolve) => setTimeout(resolve, 10)));

    expect(session.calls).toEqual(['connect']);
  });

  it.each([
    ['full', 'The meeting is full. Try again later.', 'Try again'],
    ['connection-lost', 'The connection to the meeting was lost.', 'Try again'],
    ['duplicate', 'You joined this meeting from another tab or device.', 'Try again'],
  ] as const)('explains %s and offers to try again', async (endReason, message, action) => {
    const { session, onRejoin } = renderMeeting();
    act(() => session.emit({ status: 'disconnected', endReason }));

    expect(screen.getByRole('alert')).toHaveTextContent(message);
    await userEvent.click(screen.getByRole('button', { name: action }));
    expect(onRejoin).toHaveBeenCalled();
  });

  it('reports an ended meeting as gone', async () => {
    const { session, onGone } = renderMeeting();
    act(() => session.emit({ status: 'disconnected', endReason: 'ended' }));

    await userEvent.click(screen.getByRole('button', { name: 'OK' }));

    expect(onGone).toHaveBeenCalled();
  });

  it('warns before closing the page while connected only', () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected));
    const whileConnected = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(whileConnected);

    act(() => session.emit({ status: 'disconnected', endReason: 'left' }));
    const afterLeaving = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(afterLeaving);

    expect(whileConnected.defaultPrevented).toBe(true);
    expect(afterLeaving.defaultPrevented).toBe(false);
  });

  it('marks the active speaker and muted participants for assistive technology', () => {
    const { session } = renderMeeting();
    act(() =>
      session.emit({
        status: 'connected',
        participants: [
          participant({ id: 'p2', name: 'Bob', isSpeaking: true, microphoneOn: true }),
          participant({ id: 'p3', name: 'Cy' }),
        ],
      }),
    );

    expect(screen.getByText('Bob').closest('li')).toHaveClass('speaking');
    expect(screen.getByText(', speaking')).toBeInTheDocument();
    expect(screen.getByText(', microphone off')).toBeInTheDocument();
  });
});

describe('MeetingView focus', () => {
  const media = (id: string) => ({ id, attach: () => () => undefined });
  const three = {
    status: 'connected' as const,
    participants: [
      participant({ id: 'me', name: 'Alice', isLocal: true }),
      participant({ id: 'p2', name: 'Bob', camera: media('bob-cam') }),
      participant({ id: 'p3', name: 'Cy' }),
    ],
  };

  it('enlarges a clicked tile and docks the others as thumbnails', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(three));

    await userEvent.click(screen.getByRole('button', { name: 'Focus Bob' }));

    expect(screen.getByRole('group', { name: 'Focused video' })).toContainElement(
      screen.getByLabelText('Video of Bob'),
    );
    const thumbs = screen.getByRole('list', { name: 'Other participants' });
    expect(within(thumbs).getAllByRole('listitem')).toHaveLength(2);
    expect(within(thumbs).getByRole('button', { name: 'Focus Alice (you)' })).toBeInTheDocument();
    expect(screen.queryByRole('list', { name: 'Participants' })).not.toBeInTheDocument();
  });

  it('switches focus from a thumbnail and returns to the grid with Show all', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(three));
    await userEvent.click(screen.getByRole('button', { name: 'Focus Bob' }));

    await userEvent.click(screen.getByRole('button', { name: 'Focus Cy' }));
    expect(
      within(screen.getByRole('group', { name: 'Focused video' })).getByText('Cy'),
    ).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Show all' }));
    expect(
      within(screen.getByRole('list', { name: 'Participants' })).getAllByRole('listitem'),
    ).toHaveLength(3);
  });

  it('returns to the grid with Escape', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(three));
    await userEvent.click(screen.getByRole('button', { name: 'Focus Bob' }));

    await userEvent.keyboard('{Escape}');

    expect(screen.getByRole('list', { name: 'Participants' })).toBeInTheDocument();
  });

  it('returns to the grid when the focused participant leaves', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(three));
    await userEvent.click(screen.getByRole('button', { name: 'Focus Bob' }));

    act(() => session.emit({ participants: three.participants.filter((p) => p.id !== 'p2') }));

    expect(screen.getByRole('list', { name: 'Participants' })).toBeInTheDocument();
    expect(screen.queryByRole('group', { name: 'Focused video' })).not.toBeInTheDocument();
  });

  it('focuses a new screen share automatically until the user sends it back to the grid', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(three));

    act(() =>
      session.emit({
        participants: three.participants.map((p) =>
          p.id === 'p2' ? { ...p, screen: media('bob-screen') } : p,
        ),
      }),
    );
    expect(
      within(screen.getByRole('group', { name: 'Focused video' })).getByLabelText('Screen of Bob'),
    ).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Show all' }));
    expect(screen.getByRole('list', { name: 'Participants' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Focus Bob: screen' })).toBeInTheDocument();
  });

  it('focuses a share again when the same person stops and shares again', async () => {
    const { session } = renderMeeting();
    const sharing = {
      participants: three.participants.map((p) =>
        p.id === 'p2' ? { ...p, screen: media('bob-screen') } : p,
      ),
    };
    act(() => session.emit(sharing));
    await userEvent.click(screen.getByRole('button', { name: 'Show all' }));

    act(() => session.emit(three)); // Bob stops sharing
    act(() => session.emit(sharing)); // and shares again

    expect(
      within(screen.getByRole('group', { name: 'Focused video' })).getByLabelText('Screen of Bob'),
    ).toBeInTheDocument();
  });
});

describe('describeDeviceError', () => {
  const error = (name: string) => Object.assign(new Error('x'), { name });

  it.each([
    ['NotAllowedError', 'microphone', 'was blocked'],
    ['NotFoundError', 'camera', 'No camera was found.'],
    ['NotReadableError', 'camera', 'in use by another application'],
    ['TypeError', 'microphone', 'could not be started'],
  ] as const)('%s on %s', (name, device, text) => {
    expect(describeDeviceError(error(name), device)).toContain(text);
  });

  it('treats a closed screen-share picker as no error', () => {
    expect(describeDeviceError(error('NotAllowedError'), 'screen')).toBeNull();
  });
});

describe('VideoView attachment', () => {
  it('does not re-attach a video when the snapshot changes but the track does not', () => {
    const attach = vi.fn(() => () => undefined);
    const camera = { id: 'bob-cam', attach };
    const session = new FakeSession();
    render(
      <MeetingView
        session={session}
        inviteUrl="https://meet.example.test/conference/x"
        onRejoin={vi.fn()}
        onGone={vi.fn()}
      />,
    );
    act(() =>
      session.emit({
        status: 'connected',
        participants: [participant({ id: 'p2', name: 'Bob', camera })],
      }),
    );

    for (const isSpeaking of [true, false, true, false]) {
      act(() =>
        session.emit({
          participants: [participant({ id: 'p2', name: 'Bob', camera, isSpeaking })],
        }),
      );
    }

    expect(attach).toHaveBeenCalledTimes(1);
  });
});

describe('MeetingView full view', () => {
  const media = (id: string) => ({ id, attach: () => () => undefined });
  const two = {
    status: 'connected' as const,
    participants: [
      participant({ id: 'me', name: 'Alice', isLocal: true }),
      participant({ id: 'p2', name: 'Bob', camera: media('bob-cam') }),
    ],
  };
  const controls = () => screen.getByRole('toolbar', { name: 'Meeting controls' });
  const meetingSection = () => screen.getByRole('region', { name: 'Meeting' });
  const moveMouse = (clientY: number) => fireEvent.mouseMove(window, { clientY });

  beforeEach(() => {
    Object.defineProperty(window, 'innerHeight', { configurable: true, value: 800 });
  });
  afterEach(() => {
    vi.useRealTimers();
  });

  it('opens in full view, toggles it, and locks page scrolling while it is on', () => {
    const { session } = renderMeeting();
    act(() => session.emit(two));

    expect(meetingSection()).toHaveClass('full-view');
    expect(screen.getByRole('button', { name: 'Full view' })).toHaveAttribute(
      'aria-pressed',
      'true',
    );
    expect(document.documentElement).toHaveClass('meety-full-view');

    fireEvent.click(screen.getByRole('button', { name: 'Full view' }));
    expect(meetingSection()).not.toHaveClass('full-view');
    expect(document.documentElement).not.toHaveClass('meety-full-view');

    fireEvent.click(screen.getByRole('button', { name: 'Full view' }));
    expect(meetingSection()).toHaveClass('full-view');
  });

  it('fades the controls after inactivity and wakes them near the bottom edge only', () => {
    vi.useFakeTimers();
    const { session } = renderMeeting();
    act(() => session.emit(two));
    fireEvent.mouseLeave(controls());

    act(() => vi.advanceTimersByTime(3100));
    expect(controls()).toHaveClass('hidden');
    expect(meetingSection()).toHaveClass('idle');

    act(() => moveMouse(100)); // top of the window: stays hidden
    expect(controls()).toHaveClass('hidden');

    act(() => moveMouse(760)); // near the bottom: back
    expect(controls()).not.toHaveClass('hidden');
    expect(meetingSection()).not.toHaveClass('idle');

    act(() => vi.advanceTimersByTime(3100));
    expect(controls()).toHaveClass('hidden');

    act(() => {
      fireEvent.touchStart(window);
    });
    expect(controls()).not.toHaveClass('hidden');
  });

  it('keeps the controls while the pointer is over them or a control has keyboard focus', () => {
    vi.useFakeTimers();
    const { session } = renderMeeting();
    act(() => session.emit(two));

    fireEvent.mouseEnter(controls());
    act(() => vi.advanceTimersByTime(10_000));
    expect(controls()).not.toHaveClass('hidden');

    fireEvent.mouseLeave(controls());
    act(() => vi.advanceTimersByTime(3100));
    expect(controls()).toHaveClass('hidden');

    act(() => screen.getByRole('button', { name: 'Camera: off' }).focus());
    act(() => vi.advanceTimersByTime(10_000));
    expect(controls()).not.toHaveClass('hidden');
  });

  it('never hides the controls outside full view', () => {
    vi.useFakeTimers();
    const { session } = renderMeeting();
    act(() => session.emit(two));
    fireEvent.click(screen.getByRole('button', { name: 'Full view' })); // back to the page

    act(() => vi.advanceTimersByTime(10_000));

    expect(controls()).not.toHaveClass('hidden');
  });

  it('Escape leaves the focused video first, then full view', () => {
    const { session } = renderMeeting();
    act(() => session.emit(two));
    fireEvent.click(screen.getByRole('button', { name: 'Focus Bob' }));

    fireEvent.keyDown(window, { key: 'Escape' });
    expect(screen.getByRole('list', { name: 'Participants' })).toBeInTheDocument();
    expect(meetingSection()).toHaveClass('full-view');

    fireEvent.keyDown(window, { key: 'Escape' });
    expect(meetingSection()).not.toHaveClass('full-view');
  });

  it('sizes the grid so all tiles fit without scrolling', () => {
    const { session } = renderMeeting();
    act(() =>
      session.emit({
        status: 'connected',
        participants: ['a', 'b', 'c', 'd', 'e'].map((id) => participant({ id, name: id })),
      }),
    );

    const grid = screen.getByRole('list', { name: 'Participants' });
    // jsdom window: 1024 x 800 (innerHeight set above)
    const columns = Number(grid.style.getPropertyValue('--columns'));
    const rows = Number(grid.style.getPropertyValue('--rows'));
    expect(columns * rows).toBeGreaterThanOrEqual(5);
    expect(columns).toBe(2); // 1024 x 800 is nearly square: 2 x 3 gives the largest tiles
  });

  it('releases the page when the meeting ends while in full view', () => {
    const { session } = renderMeeting();
    act(() => session.emit(two));

    act(() => session.emit({ status: 'disconnected', endReason: 'connection-lost' }));

    expect(document.documentElement).not.toHaveClass('meety-full-view');
    expect(screen.getByRole('alert')).toHaveTextContent('connection to the meeting was lost');
  });
});

describe('MeetingView sounds and announcements', () => {
  beforeEach(() => vi.mocked(playCue).mockClear());

  it('plays one cue on entering, then one per join or leave, and announces them', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected));
    expect(vi.mocked(playCue).mock.calls).toEqual([['self-joined']]);
    expect(screen.getByText('You joined the meeting. 1 other person is here.')).toBeInTheDocument();

    const carol = participant({ id: 'p3', name: 'Carol' });
    act(() => session.emit({ participants: [...connected.participants, carol] }));
    expect(vi.mocked(playCue)).toHaveBeenLastCalledWith('joined');
    expect(screen.getByText('Carol joined the meeting.')).toBeInTheDocument();

    act(() => session.emit({ participants: [...connected.participants.slice(0, 1), carol] }));
    expect(vi.mocked(playCue)).toHaveBeenLastCalledWith('left');
    expect(screen.getByText('Bob Stone left the meeting.')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Leave' }));
    expect(vi.mocked(playCue)).toHaveBeenLastCalledWith('self-left');
  });

  it('the sounds button switches sounds off and on', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected));
    await userEvent.click(screen.getByRole('button', { name: 'Sounds: on' }));
    expect(setSoundsEnabled).toHaveBeenLastCalledWith(false);
    expect(screen.getByRole('button', { name: 'Sounds: off' })).toHaveAttribute(
      'aria-pressed',
      'false',
    );
    await userEvent.click(screen.getByRole('button', { name: 'Sounds: off' }));
    expect(setSoundsEnabled).toHaveBeenLastCalledWith(true);
    expect(unlockSounds).toHaveBeenCalled();
  });
});

describe('MeetingView microphone choice', () => {
  const builtIn = { id: 'mic-a', label: 'Built-in microphone' };
  const headset = { id: 'mic-b', label: 'Bluetooth headset' };
  const withMicrophone = {
    status: 'connected' as const,
    microphoneOn: true,
    participants: [participant({ id: 'me', name: 'Alice', isLocal: true, microphoneOn: true })],
  };

  it('offers a choice only while the microphone is on and another one exists', () => {
    const { session } = renderMeeting();
    act(() =>
      session.emit({ ...withMicrophone, microphones: [builtIn], activeMicrophoneId: 'mic-a' }),
    );
    expect(screen.queryByRole('button', { name: 'Choose a microphone' })).toBeNull();
    act(() => session.emit({ microphoneOn: false, microphones: [builtIn, headset] }));
    expect(screen.queryByRole('button', { name: 'Choose a microphone' })).toBeNull();
  });

  it('switches to a headset chosen from the list', async () => {
    const { session } = renderMeeting();
    act(() =>
      session.emit({
        ...withMicrophone,
        microphones: [builtIn, headset],
        activeMicrophoneId: 'mic-a',
      }),
    );
    await userEvent.click(screen.getByRole('button', { name: 'Choose a microphone' }));
    const list = screen.getByRole('list', { name: 'Microphones' });
    expect(within(list).getByRole('button', { name: 'Built-in microphone' })).toHaveAttribute(
      'aria-current',
      'true',
    );
    await userEvent.click(within(list).getByRole('button', { name: 'Bluetooth headset' }));

    expect(session.calls).toContain('switchMicrophone:mic-b');
    expect(screen.queryByRole('list', { name: 'Microphones' })).toBeNull();
  });

  describe('by holding the microphone button', () => {
    afterEach(() => {
      vi.useRealTimers();
    });

    const two = { ...withMicrophone, microphones: [builtIn, headset], activeMicrophoneId: 'mic-a' };
    const microphoneButton = () => screen.getByRole('button', { name: 'Microphone: on' });
    const list = () => screen.queryByRole('list', { name: 'Microphones' });

    it('opens the list on a long press and leaves the microphone on', () => {
      vi.useFakeTimers();
      const { session } = renderMeeting();
      act(() => session.emit(two));

      fireEvent.pointerDown(microphoneButton());
      act(() => vi.advanceTimersByTime(499));
      expect(list()).toBeNull();
      act(() => vi.advanceTimersByTime(1));
      expect(list()).not.toBeNull();
      fireEvent.pointerUp(microphoneButton());
      fireEvent.click(microphoneButton());

      expect(session.calls).not.toContain('microphone:false');
      expect(list()).not.toBeNull();
    });

    it('toggles on a short press, and a press that slides opens nothing', () => {
      vi.useFakeTimers();
      const { session } = renderMeeting();
      act(() => session.emit(two));

      fireEvent.pointerDown(microphoneButton(), { clientX: 10, clientY: 10 });
      fireEvent.pointerMove(microphoneButton(), { clientX: 40, clientY: 10 });
      act(() => vi.advanceTimersByTime(600));
      expect(list()).toBeNull();

      fireEvent.pointerDown(microphoneButton());
      act(() => vi.advanceTimersByTime(200));
      fireEvent.pointerUp(microphoneButton());
      fireEvent.click(microphoneButton());
      act(() => vi.advanceTimersByTime(600));

      expect(session.calls).toContain('microphone:false');
      expect(list()).toBeNull();
    });

    it('opens the list on a right click or the touch menu instead of the browser menu', () => {
      const { session } = renderMeeting();
      act(() => session.emit(two));

      const shown = fireEvent.contextMenu(microphoneButton());

      expect(shown).toBe(false); // the browser's menu is prevented
      expect(list()).not.toBeNull();
    });

    it('keeps an ordinary press with a single microphone', () => {
      vi.useFakeTimers();
      const { session } = renderMeeting();
      act(() =>
        session.emit({ ...withMicrophone, microphones: [builtIn], activeMicrophoneId: 'mic-a' }),
      );

      expect(fireEvent.contextMenu(microphoneButton())).toBe(true);
      fireEvent.pointerDown(microphoneButton());
      act(() => vi.advanceTimersByTime(600));
      fireEvent.click(microphoneButton());

      expect(list()).toBeNull();
      expect(session.calls).toContain('microphone:false');
    });
  });
});

describe('MeetingView camera switch', () => {
  const ownCamera = { id: 'my-cam', attach: () => () => undefined };
  const withCamera = {
    status: 'connected' as const,
    cameraOn: true,
    participants: [participant({ id: 'me', name: 'Alice', isLocal: true, camera: ownCamera })],
  };
  const builtIn = { id: 'cam-a', label: 'Built-in camera' };
  const twoCameras = [builtIn, { id: 'cam-b', label: 'USB camera' }];
  const phoneCameras = [
    { id: 'front', label: 'Front Camera' },
    { id: 'back', label: 'Back Camera' },
  ];

  it('shows no switch with one camera or while the camera is off', () => {
    const { session } = renderMeeting();
    act(() => session.emit({ ...withCamera, cameras: [builtIn], activeCameraId: 'cam-a' }));
    expect(
      screen.queryByRole('button', { name: /camera to|Choose a camera|Switch to the/u }),
    ).toBeNull();

    act(() =>
      session.emit({
        cameraOn: false,
        cameras: [],
        participants: [participant({ id: 'me', name: 'Alice', isLocal: true })],
      }),
    );
    expect(
      screen.queryByRole('button', { name: /camera to|Choose a camera|Switch to the/u }),
    ).toBeNull();
  });

  it('switches to the other of two cameras in one tap, on the own picture only', async () => {
    const { session } = renderMeeting();
    act(() =>
      session.emit({
        ...withCamera,
        participants: [
          ...withCamera.participants,
          participant({
            id: 'p2',
            name: 'Bob',
            camera: { id: 'bob-cam', attach: () => () => undefined },
          }),
        ],
        cameras: twoCameras,
        activeCameraId: 'cam-a',
      }),
    );

    const buttons = screen.getAllByRole('button', { name: 'Switch camera to USB camera' });
    expect(buttons).toHaveLength(1);
    await userEvent.click(buttons[0] as HTMLElement);

    expect(session.calls).toContain('switchCamera');
  });

  it('in full view, the pointer near the switch brings it and the controls back', () => {
    vi.useFakeTimers();
    try {
      Object.defineProperty(window, 'innerHeight', { configurable: true, value: 800 });
      const { session } = renderMeeting();
      act(() => session.emit({ ...withCamera, cameras: twoCameras, activeCameraId: 'cam-a' }));
      const controls = screen.getByRole('toolbar', { name: 'Meeting controls' });
      const meetingSection = screen.getByRole('region', { name: 'Meeting' });
      const button = screen.getByRole('button', { name: 'Switch camera to USB camera' });
      // The switch sits at the top right (jsdom lays nothing out).
      vi.spyOn(button.parentElement as HTMLElement, 'getBoundingClientRect').mockReturnValue(
        new DOMRect(900, 20, 40, 40),
      );
      const moveMouse = (clientX: number, clientY: number) =>
        act(() => {
          fireEvent.mouseMove(window, { clientX, clientY });
        });

      act(() => vi.advanceTimersByTime(3100));
      expect(meetingSection).toHaveClass('idle');

      moveMouse(300, 300); // far from the switch and from the bottom edge
      expect(meetingSection).toHaveClass('idle');

      moveMouse(850, 60); // 50 px from the switch
      expect(meetingSection).not.toHaveClass('idle');
      expect(controls).not.toHaveClass('hidden');
      act(() => vi.advanceTimersByTime(3100));
      expect(meetingSection).toHaveClass('idle');

      moveMouse(920, 40); // over the switch: stays while the pointer rests there
      act(() => vi.advanceTimersByTime(10_000));
      expect(meetingSection).not.toHaveClass('idle');

      moveMouse(300, 300); // away again: fades after the delay
      act(() => vi.advanceTimersByTime(3100));
      expect(meetingSection).toHaveClass('idle');

      act(() => button.focus()); // keyboard focus on the switch keeps it
      act(() => vi.advanceTimersByTime(10_000));
      expect(meetingSection).not.toHaveClass('idle');
    } finally {
      vi.useRealTimers();
    }
  });

  it('moves between computer cameras even when the built-in one reports itself as front-facing', async () => {
    const { session } = renderMeeting();
    act(() =>
      session.emit({
        ...withCamera,
        cameras: twoCameras,
        activeCameraId: 'cam-a',
        cameraFacing: 'user',
      }),
    );

    expect(screen.queryByRole('button', { name: 'Switch to the back camera' })).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: 'Switch camera to USB camera' }));
    expect(session.calls).toContain('switchCamera');
  });

  it('flips front and back on phones and mirrors only the front camera', async () => {
    const { session } = renderMeeting();
    act(() =>
      session.emit({
        ...withCamera,
        cameras: phoneCameras,
        activeCameraId: 'cam-a',
        cameraFacing: 'user',
      }),
    );
    expect(screen.getByLabelText('Video of Alice (you)')).toHaveClass('mirrored');

    await userEvent.click(screen.getByRole('button', { name: 'Switch to the back camera' }));
    expect(session.calls).toContain('switchCamera');

    act(() => session.emit({ cameraFacing: 'environment' }));
    expect(screen.getByRole('button', { name: 'Switch to the front camera' })).toBeInTheDocument();
    expect(screen.getByLabelText('Video of Alice (you)')).not.toHaveClass('mirrored');
  });

  it('offers a list with three or more cameras, marks the current one and closes with Escape', async () => {
    const { session } = renderMeeting();
    act(() =>
      session.emit({
        ...withCamera,
        cameras: [...twoCameras, { id: 'cam-c', label: 'Desk camera' }],
        activeCameraId: 'cam-a',
      }),
    );
    const trigger = screen.getByRole('button', { name: 'Choose a camera' });
    expect(trigger).toHaveAttribute('aria-expanded', 'false');

    await userEvent.click(trigger);
    const list = screen.getByRole('list', { name: 'Cameras' });
    expect(within(list).getByRole('button', { name: 'Built-in camera' })).toHaveAttribute(
      'aria-current',
      'true',
    );
    await userEvent.keyboard('{Escape}');
    expect(screen.queryByRole('list', { name: 'Cameras' })).toBeNull();

    await userEvent.click(trigger);
    await userEvent.click(screen.getByRole('button', { name: 'Desk camera' }));
    expect(session.calls).toContain('switchCamera:cam-c');
    expect(screen.queryByRole('list', { name: 'Cameras' })).toBeNull();
  });

  it('does not switch while reconnecting or busy', async () => {
    const { session } = renderMeeting();
    act(() =>
      session.emit({ ...withCamera, cameras: twoCameras, activeCameraId: 'cam-a', busy: true }),
    );

    const button = screen.getByRole('button', { name: 'Switch camera to USB camera' });
    expect(button).toHaveAttribute('aria-disabled', 'true');
    await userEvent.click(button);

    expect(session.calls).not.toContain('switchCamera');
  });

  describe('by holding the camera button', () => {
    afterEach(() => {
      vi.useRealTimers();
    });

    const cameraButton = () => screen.getByRole('button', { name: 'Camera: on' });
    const controlsList = () =>
      within(screen.getByRole('toolbar', { name: 'Meeting controls' })).queryByRole('list', {
        name: 'Cameras',
      });

    it('lists every camera on a long press, also front and back, and switches to the chosen', () => {
      vi.useFakeTimers();
      const { session } = renderMeeting();
      act(() => session.emit({ ...withCamera, cameras: phoneCameras, activeCameraId: 'front' }));

      fireEvent.pointerDown(cameraButton());
      act(() => vi.advanceTimersByTime(500));
      fireEvent.pointerUp(cameraButton());
      fireEvent.click(cameraButton());

      const list = controlsList();
      if (!list) throw new Error('no list of cameras');
      expect(session.calls).not.toContain('camera:false');
      expect(within(list).getByRole('button', { name: 'Front Camera' })).toHaveAttribute(
        'aria-current',
        'true',
      );
      fireEvent.click(within(list).getByRole('button', { name: 'Back Camera' }));

      expect(session.calls).toContain('switchCamera:back');
      expect(controlsList()).toBeNull();
    });

    it('keeps an ordinary press with a single camera', () => {
      vi.useFakeTimers();
      const { session } = renderMeeting();
      act(() => session.emit({ ...withCamera, cameras: [builtIn], activeCameraId: 'cam-a' }));

      expect(fireEvent.contextMenu(cameraButton())).toBe(true);
      fireEvent.pointerDown(cameraButton());
      act(() => vi.advanceTimersByTime(600));
      fireEvent.click(cameraButton());

      expect(controlsList()).toBeNull();
      expect(session.calls).toContain('camera:false');
    });
  });
});

describe('MeetingView muted hint', () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  const hint = 'You are muted';

  it('tells a visitor entering with the microphone off, then fades', () => {
    vi.useFakeTimers();
    const { session } = renderMeeting();
    act(() => session.emit(connected));
    expect(screen.getByRole('status')).toHaveTextContent(hint);

    act(() => vi.advanceTimersByTime(7000));
    expect(screen.queryByText(hint)).toBeNull();
  });

  it('shows again when the microphone is turned off, and hides when it is on', () => {
    vi.useFakeTimers();
    const { session } = renderMeeting();
    act(() => session.emit({ ...connected, microphoneOn: true }));
    expect(screen.queryByText(hint)).toBeNull();

    act(() => session.emit({ microphoneOn: false }));
    expect(screen.getByText(hint)).toBeInTheDocument();
    act(() => session.emit({ microphoneOn: true }));
    expect(screen.queryByText(hint)).toBeNull();
  });

  it('does not show when the microphone was switched on before joining', () => {
    const session = new FakeSession();
    render(
      <MeetingView
        session={session}
        inviteUrl="https://meet.example.test/conference/x"
        onRejoin={vi.fn()}
        onGone={vi.fn()}
        microphoneOnJoin
      />,
    );
    act(() => session.emit(connected));
    expect(screen.queryByText(hint)).toBeNull();
  });

  it('never listens to the microphone to show the hint', () => {
    const media = watchMediaDevices();
    const { session } = renderMeeting();
    act(() => session.emit(connected));
    expect(screen.getByText(hint)).toBeInTheDocument();
    expectNoMediaAccess(media);
  });
});

describe('cameraSide', () => {
  it.each([
    ['Front Camera', 'user'],
    ['Back Camera', 'environment'],
    ['Back Ultra Wide Camera', 'environment'],
    ['camera2 1, facing front', 'user'],
    ['camera2 0, facing back', 'environment'],
    ['Surface Camera Rear', 'environment'],
    ['FaceTime HD Camera', null],
    ['Integrated Camera', null],
    ['USB Camera (046d:0825)', null],
  ] as const)('%s -> %s', (label, side) => {
    expect(cameraSide(label)).toBe(side);
  });
});

describe('MeetingView copy link', () => {
  it('shows the check mark for 2 s after copying, then the link button again', async () => {
    const writeText = vi.fn(() => Promise.resolve());
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText } });
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    try {
      const session = new FakeSession();
      render(
        <MeetingView
          session={session}
          inviteUrl="https://meet.example.test/conference/x"
          onRejoin={vi.fn()}
          onGone={vi.fn()}
        />,
      );
      act(() => session.emit({ status: 'connected' }));

      fireEvent.click(screen.getByRole('button', { name: 'Copy link' }));
      await act(async () => {
        await Promise.resolve();
      });
      expect(writeText).toHaveBeenCalledWith('https://meet.example.test/conference/x');
      expect(screen.getByRole('button', { name: 'Link copied' })).toBeInTheDocument();

      act(() => vi.advanceTimersByTime(1900));
      expect(screen.getByRole('button', { name: 'Link copied' })).toBeInTheDocument();
      act(() => vi.advanceTimersByTime(100));
      expect(screen.getByRole('button', { name: 'Copy link' })).toBeInTheDocument();
    } finally {
      vi.useRealTimers();
      Reflect.deleteProperty(navigator, 'clipboard');
    }
  });
});

describe('screen wake lock', () => {
  afterEach(() => {
    Reflect.deleteProperty(navigator, 'wakeLock');
  });

  it('is held only while the meeting runs, and let go when it ends', async () => {
    const locks: { released: boolean }[] = [];
    const request = vi.fn(async () => {
      const lock = Object.assign(new EventTarget(), {
        released: false,
        async release() {
          lock.released = true;
        },
      });
      locks.push(lock);
      return lock;
    });
    Object.defineProperty(navigator, 'wakeLock', { configurable: true, value: { request } });
    const held = () => locks.filter((lock) => !lock.released).length;
    const { session } = renderMeeting();

    await act(async () => {}); // connecting: not yet
    expect(request).not.toHaveBeenCalled();

    await act(async () => session.emit(connected));
    expect(held()).toBe(1);

    await act(async () => session.emit({ status: 'reconnecting' }));
    expect(held()).toBe(1); // still the same meeting
    await act(async () => session.emit({ status: 'connected' }));
    expect(held()).toBe(1);
    expect(request).toHaveBeenCalledTimes(1);

    await act(async () => session.emit({ status: 'disconnected', endReason: 'left' }));
    expect(held()).toBe(0);
  });
});
