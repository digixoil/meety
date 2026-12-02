import { useEffect, useState } from 'react';
import { fetchComponentIdentity, formatVersion, type ComponentIdentity } from './componentIdentity';
import { useRoute } from './navigation';
import { ConferencePage } from './pages/ConferencePage';
import { HomePage } from './pages/HomePage';
import { NotFoundPage } from './pages/NotFoundPage';

export function App() {
  const route = useRoute();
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
        {route.name === 'home' && <HomePage />}
        {route.name === 'conference' && (
          <ConferencePage key={route.key} conferenceKey={route.key} />
        )}
        {route.name === 'notFound' && <NotFoundPage />}
      </main>
      <footer className="footer">
        <span>{identity ? `Meety ${formatVersion(identity)}` : 'Meety'}</span>
        <span>No accounts. No recording. No tracking.</span>
      </footer>
    </div>
  );
}
