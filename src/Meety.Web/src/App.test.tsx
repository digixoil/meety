import { render, screen } from '@testing-library/react';
import { App } from './App';
import { json, mockApi } from './test-utils';

describe('App', () => {
  beforeEach(() => window.history.replaceState(null, '', '/'));

  it('shows the version reported by the server', async () => {
    mockApi({
      'GET /system/component-identity': () =>
        json({
          component: 'Meety.Server',
          product: 'Meety',
          version: '0.1.0',
          commit: 'abc1234567',
          branch: 'main',
        }),
      'GET /api/identity': () => json({ displayName: null }),
    });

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
    expect(await screen.findByText('The server cannot be reached.')).toBeInTheDocument();
  });

  it('links to the privacy page from every page', async () => {
    window.history.replaceState(null, '', '/privacy');
    mockApi({});

    render(<App />);

    expect(await screen.findByRole('heading', { name: 'Privacy' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Privacy' })).toHaveAttribute('href', '/privacy');
    expect(screen.getByText(/not end-to-end encrypted/)).toBeInTheDocument();
  });

  it('links to the feedback page in a new tab, which only points to public places', async () => {
    window.history.replaceState(null, '', '/feedback');
    mockApi({
      'GET /system/component-identity': () =>
        json({ component: 'Meety.Server', product: 'Meety', version: '0.1.7', commit: null }),
    });

    render(<App />);

    expect(await screen.findByRole('heading', { name: 'Feedback' })).toBeInTheDocument();
    const footerLink = screen.getByRole('link', { name: 'Feedback (opens in a new tab)' });
    expect(footerLink).toHaveAttribute('href', '/feedback');
    expect(footerLink).toHaveAttribute('target', '_blank');
    expect(screen.getByRole('link', { name: 'Report a bug' })).toHaveAttribute(
      'href',
      'https://github.com/russlank/meety/issues/new?template=bug_report.yml',
    );
    expect(
      screen.getByRole('link', { name: 'Report a security problem privately' }),
    ).toHaveAttribute('href', 'https://github.com/russlank/meety/security/advisories/new');
    expect(await screen.findByText(/this server runs Meety v0\.1\.7/)).toBeInTheDocument();
    expect(screen.getByText(/Meety sends nothing by itself/)).toBeInTheDocument();
  });

  it('shows the not-found page for unknown paths', async () => {
    window.history.replaceState(null, '', '/nope');
    mockApi({});

    render(<App />);

    expect(await screen.findByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
  });
});
