import { PageHeading } from '../components/PageHeading';

export function NotFoundPage() {
  return (
    <section className="stack" aria-labelledby="not-found-title">
      <div id="not-found-title">
        <PageHeading>Page not found</PageHeading>
      </div>
      <p>This link does not lead to a page or meeting.</p>
      <a href="/">Back to start</a>
    </section>
  );
}
