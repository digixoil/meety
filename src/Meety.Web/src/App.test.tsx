import { render, screen } from '@testing-library/react';
import { App } from './App';

describe('App', () => {
  it('shows the version reported by the server', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(
      new Response(
        JSON.stringify({
          component: 'Meety.Server',
          product: 'Meety',
          version: '0.1.0',
          commit: 'abc1234567',
          branch: 'main',
        }),
        { status: 200, headers: { 'Content-Type': 'application/json' } },
      ),
    );

    render(<App />);

    expect(await screen.findByText('Meety v0.1.0 (abc1234567)')).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent(
      'Just share a link and meet.',
    );
  });

  it('still renders when the server is unavailable', async () => {
    vi.spyOn(globalThis, 'fetch').mockRejectedValue(new TypeError('network down'));

    render(<App />);

    expect(await screen.findByText('No accounts. No recording. No tracking.')).toBeInTheDocument();
  });
});
