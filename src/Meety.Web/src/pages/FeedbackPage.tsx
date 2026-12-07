import { communityLinks } from '../community';
import { PageHeading } from '../components/PageHeading';

/** Where to turn with questions, ideas and problems. Only links: nothing is sent from here. */
export function FeedbackPage({ version }: { version: string | null }) {
  return (
    <section className="stack prose" aria-labelledby="feedback-title">
      <div id="feedback-title">
        <PageHeading>Feedback</PageHeading>
      </div>
      <p>Meety is open-source software. Thanks for helping to make it better.</p>
      <h2>A problem with this server?</h2>
      <p>
        If you cannot join, or a link stopped working, ask whoever runs this server. They can see
        what is wrong and fix it.
      </p>
      <h2>About Meety itself</h2>
      <ul>
        <li>
          <a href={communityLinks.questions}>Ask a question</a>
        </li>
        <li>
          <a href={communityLinks.ideas}>Share an idea or feedback</a>
        </li>
        <li>
          <a href={communityLinks.bug}>Report a bug</a>
          {version && <> (this server runs Meety {version})</>}
        </li>
        <li>
          <a href={communityLinks.security}>Report a security problem privately</a>
        </li>
      </ul>
      <p>
        These links open GitHub, where posting needs an account. Meety sends nothing by itself.
        Please leave out meeting links and names.
      </p>
      <p>
        <a href="/">Back to start</a>
      </p>
    </section>
  );
}
