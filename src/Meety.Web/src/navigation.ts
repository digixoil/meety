import { useEffect, useState } from 'react';
import { parseRoute, type Route } from './routes';

const routeChanged = 'meety:navigate';

/** Client-side navigation without a router library: pushState plus a change event. */
export function navigate(path: string): void {
  if (path !== window.location.pathname) {
    window.history.pushState(null, '', path);
  }
  window.dispatchEvent(new Event(routeChanged));
}

export function useRoute(): Route {
  const [route, setRoute] = useState<Route>(() => parseRoute(window.location.pathname));

  useEffect(() => {
    const update = () => setRoute(parseRoute(window.location.pathname));
    window.addEventListener('popstate', update);
    window.addEventListener(routeChanged, update);
    return () => {
      window.removeEventListener('popstate', update);
      window.removeEventListener(routeChanged, update);
    };
  }, []);

  return route;
}

/** Accepts a same-origin invitation link or a bare key; returns the conference path or null. */
export function invitationPath(
  input: string,
  origin: string = window.location.origin,
): string | null {
  const value = input.trim();
  if (value === '') return null;
  let pathname = value;
  if (/^https?:\/\//i.test(value)) {
    let url: URL;
    try {
      url = new URL(value);
    } catch {
      return null;
    }
    if (url.origin !== origin) return null;
    pathname = url.pathname;
  } else if (!value.startsWith('/')) {
    pathname = `/conference/${value}`;
  }
  const route = parseRoute(pathname);
  return route.name === 'conference' ? `/conference/${route.key}` : null;
}
