import { PageHeading } from '../components/PageHeading';

/** Plain-language privacy note: what Meety keeps, what it does not, and where media goes. */
export function PrivacyPage() {
  return (
    <section className="stack prose" aria-labelledby="privacy-title">
      <div id="privacy-title">
        <PageHeading>Privacy</PageHeading>
      </div>
      <p>Meety has no accounts and keeps as little as it can.</p>
      <h2>What is kept</h2>
      <ul>
        <li>
          <strong>Your display name</strong>, in a protected cookie in this browser, for up to a
          year. Change it at any time, or remove it with “Forget me” on the start page.
        </li>
        <li>
          <strong>Your time zone</strong>, in this browser&apos;s storage, only if you chose one
          other than your device&apos;s. “Forget me” removes it.
        </li>
        <li>
          <strong>Whether you turned meeting sounds off</strong>, in this browser&apos;s storage,
          only if you did.
        </li>
        <li>
          <strong>Meetings</strong> exist only while they are used. A meeting ends a short time
          after the last person leaves; nothing about it is kept afterwards.
        </li>
      </ul>
      <h2>What is not kept</h2>
      <ul>
        <li>No recordings of audio, video or screens.</li>
        <li>
          No chat history, contact lists, analytics or tracking, and no third-party scripts or
          fonts.
        </li>
        <li>Server logs contain no names, meeting links or access tokens.</li>
      </ul>
      <h2>Camera, microphone and screen</h2>
      <p>
        Meety never turns them on by itself. Each one starts only when you switch it on in a
        meeting, and stops when you switch it off or leave.
      </p>
      <h2>Where your audio and video go</h2>
      <p>
        Audio and video travel encrypted between your browser and this server, which forwards them
        to the other participants. They are not end-to-end encrypted: whoever operates this server
        could technically access them. Use a server you trust.
      </p>
      <h2>Your network address</h2>
      <p>
        Like any website, this server sees your IP address while you use it, to deliver the meeting
        and to limit abuse (for example how often meetings are started). It is not stored with your
        name.
      </p>
      <h2>Who can join</h2>
      <p>
        Anyone with a meeting’s link can join while the meeting runs. Share links only with people
        you want to meet, and check the participant list.
      </p>
      <p>
        <a href="/">Back to start</a>
      </p>
    </section>
  );
}
