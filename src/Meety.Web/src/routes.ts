/** Client-side routes. The server answers every non-API path with index.html. */
export type Route = { name: 'home' } | { name: 'conference'; key: string } | { name: 'notFound' };

/** Invitation keys: 16 random bytes as unpadded base64url (22 characters). */
const conferenceKeyPattern = /^[A-Za-z0-9_-]{22}$/;

export function parseRoute(pathname: string): Route {
  if (pathname === '/' || pathname === '') {
    return { name: 'home' };
  }
  const match = /^\/conference\/([^/]+)\/?$/.exec(pathname);
  if (match?.[1] && conferenceKeyPattern.test(match[1])) {
    return { name: 'conference', key: match[1] };
  }
  return { name: 'notFound' };
}
