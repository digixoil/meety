import { useEffect, useState } from 'react';
import { fetchComponentIdentity, formatVersion, type ComponentIdentity } from './componentIdentity';
import { useRoute } from './navigation';
import { AdmissionPage } from './pages/AdmissionPage';
import { ConferencePage } from './pages/ConferencePage';
import { FeedbackPage } from './pages/FeedbackPage';
import { HomePage } from './pages/HomePage';
import { NotFoundPage } from './pages/NotFoundPage';
import { PrivacyPage } from './pages/PrivacyPage';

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
          {/* The logo follows the system theme, like the rest of the page. */}
          <picture>
            <source srcSet="/branding/meety-logo-dark.svg" media="(prefers-color-scheme: dark)" />
            <img src="/branding/meety-logo-light.svg" alt="Meety" width="460" height="145" />
          </picture>
        </a>
      </header>
      <main className="main">
        {route.name === 'home' && <HomePage />}
        {route.name === 'conference' && (
          <ConferencePage key={route.key} conferenceKey={route.key} />
        )}
        {route.name === 'admission' && <AdmissionPage />}
        {route.name === 'privacy' && <PrivacyPage />}
        {route.name === 'feedback' && (
          <FeedbackPage version={identity ? formatVersion(identity) : null} />
        )}
        {route.name === 'notFound' && <NotFoundPage />}
      </main>
      <footer className="footer">
        <span>{identity ? `Meety ${formatVersion(identity)}` : 'Meety'}</span>
        <span>
          No accounts. No recording. No tracking. <a href="/privacy">Privacy</a>
          <span aria-hidden="true"> · </span>
          {/* A new tab, so that a running meeting is not left. */}
          <a href="/feedback" target="_blank" rel="noopener">
            Feedback <span className="visually-hidden">(opens in a new tab)</span>
          </a>
        </span>
      </footer>
    </div>
  );
}
