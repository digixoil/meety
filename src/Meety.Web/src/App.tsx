import { useEffect, useState } from 'react';
import { fetchComponentIdentity, formatVersion, type ComponentIdentity } from './componentIdentity';
import { parseRoute } from './routes';

export function App() {
  const route = parseRoute(window.location.pathname);
  const [identity, setIdentity] = useState<ComponentIdentity | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    void fetchComponentIdentity(controller.signal).then(setIdentity);
    return () => controller.abort();
  }, []);

  return (
    <div className="page">
      <header className="header">
        <a className="brand" href="/">
          Meety
        </a>
      </header>
      <main className="main">
        {route.name === 'home' && (
          <section aria-labelledby="home-title">
            <h1 id="home-title">Just share a link and meet.</h1>
            <p>Meety is being built. Starting conferences will be available here soon.</p>
          </section>
        )}
        {route.name === 'conference' && (
          <section aria-labelledby="conference-title">
            <h1 id="conference-title">Conference</h1>
            <p>Joining conferences is not available yet.</p>
            <a href="/">Back to start</a>
          </section>
        )}
        {route.name === 'notFound' && (
          <section aria-labelledby="not-found-title">
            <h1 id="not-found-title">Page not found</h1>
            <p>This link does not lead to a page or conference.</p>
            <a href="/">Back to start</a>
          </section>
        )}
      </main>
      <footer className="footer">
        <span>{identity ? `Meety ${formatVersion(identity)}` : 'Meety'}</span>
        <span>No accounts. No recording. No tracking.</span>
      </footer>
    </div>
  );
}
