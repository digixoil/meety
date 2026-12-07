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

  it('accepts an 82-character scheduled-meeting link', () => {
    const token =
      'ARAREhMUFRYXGBkaGxwdHh9rH7AQax-3GGsfxShC0yX24BZTw0ok61rUG25K-7JLqrqHBe3Zx4UcrTS8mA';
    expect(parseRoute(`/conference/${token}`)).toEqual({ name: 'conference', key: token });
    expect(parseRoute(`/conference/${token.slice(1)}`)).toEqual({ name: 'notFound' });
    expect(parseRoute(`/conference/${token.slice(0, -1)}B`)).toEqual({ name: 'notFound' });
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
