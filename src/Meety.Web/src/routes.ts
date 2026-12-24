/** Client-side routes. The server answers every non-API path with index.html. */
export type Route =
  | { name: 'home' }
  | { name: 'privacy' }
  | { name: 'feedback' }
  | { name: 'conference'; key: string }
  | { name: 'admission' }
  | { name: 'notFound' };

/** Invitation keys: 16 random bytes as unpadded base64url (22 characters; the last character
 * carries 2 data bits, so only A, Q, g and w are canonical there, as on the server). */
const conferenceKeyPattern = /^[A-Za-z0-9_-]{21}[AQgw]$/;

/** Scheduled-meeting links: 61 bytes as unpadded base64url (82 characters, same last-character
 * rule). The server checks the signature; the shape only decides which page opens. */
const scheduledKeyPattern = /^[A-Za-z0-9_-]{81}[AQgw]$/;

export function parseRoute(pathname: string): Route {
  if (pathname === '/' || pathname === '') {
    return { name: 'home' };
  }
  if (pathname === '/privacy' || pathname === '/privacy/') {
    return { name: 'privacy' };
  }
  if (pathname === '/feedback' || pathname === '/feedback/') {
    return { name: 'feedback' };
  }
  // An integration's admission link: the admission is in the fragment, which the page reads.
  if (pathname === '/join' || pathname === '/join/') {
    return { name: 'admission' };
  }
  const match = /^\/conference\/([^/]+)\/?$/.exec(pathname);
  if (match?.[1] && (conferenceKeyPattern.test(match[1]) || scheduledKeyPattern.test(match[1]))) {
    return { name: 'conference', key: match[1] };
  }
  return { name: 'notFound' };
}
