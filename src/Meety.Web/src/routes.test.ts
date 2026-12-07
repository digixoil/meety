import { parseRoute } from './routes';

describe('parseRoute', () => {
  it('maps the root path to home', () => {
    expect(parseRoute('/')).toEqual({ name: 'home' });
  });

  it.each(['/feedback', '/feedback/'])('maps %s to the feedback page', (path) => {
    expect(parseRoute(path)).toEqual({ name: 'feedback' });
  });

  it.each(['/privacy', '/privacy/'])('maps %s to the privacy page', (path) => {
    expect(parseRoute(path)).toEqual({ name: 'privacy' });
  });

  it('accepts a canonical 22-character conference key', () => {
    expect(parseRoute('/conference/AbCdEfGhIjKlMnOpQrSt_g')).toEqual({
      name: 'conference',
      key: 'AbCdEfGhIjKlMnOpQrSt_g',
    });
  });

  it.each([
    '/conference/short',
    '/conference/AbCdEfGhIjKlMnOpQrSt_gx',
    '/conference/AbCdEfGhIjKlMnOpQrSt_-', // non-canonical last character
    '/conference/',
    '/other',
  ])('rejects %s', (path) => {
    expect(parseRoute(path)).toEqual({ name: 'notFound' });
  });
});
