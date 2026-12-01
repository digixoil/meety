import { parseRoute } from './routes';

describe('parseRoute', () => {
  it('maps the root path to home', () => {
    expect(parseRoute('/')).toEqual({ name: 'home' });
  });

  it('accepts a canonical 22-character conference key', () => {
    expect(parseRoute('/conference/AbCdEfGhIjKlMnOpQrSt_-')).toEqual({
      name: 'conference',
      key: 'AbCdEfGhIjKlMnOpQrSt_-',
    });
  });

  it.each(['/conference/short', '/conference/AbCdEfGhIjKlMnOpQrSt_-x', '/conference/', '/other'])(
    'rejects %s',
    (path) => {
      expect(parseRoute(path)).toEqual({ name: 'notFound' });
    },
  );
});
