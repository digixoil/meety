import { useEffect, useId, useState } from 'react';

/** Shows the invitation link with a copy button (falls back to selecting the text), and a share
 * button where the browser has a share sheet. */
export function CopyLink({
  url,
  note = 'Anyone with this link can join while the meeting exists.',
  share = false,
}: {
  url: string;
  note?: string;
  share?: boolean;
}) {
  const inputId = useId();
  const [status, setStatus] = useState<'idle' | 'copied' | 'manual'>('idle');
  // "Link copied." shows briefly; then the note about who can join is back.
  useEffect(() => {
    if (status !== 'copied') return;
    const timer = window.setTimeout(() => setStatus('idle'), 2000);
    return () => window.clearTimeout(timer);
  }, [status]);

  async function copy() {
    try {
      await navigator.clipboard.writeText(url);
      setStatus('copied');
    } catch {
      (document.getElementById(inputId) as HTMLInputElement | null)?.select();
      setStatus('manual');
    }
  }

  const canShare = share && typeof navigator.share === 'function';

  async function shareLink() {
    try {
      await navigator.share({ url });
    } catch {
      // Closed by the visitor, or refused: the link is still there to copy.
    }
  }

  return (
    <div className="copy-link">
      <label htmlFor={inputId}>Invitation link</label>
      <div className="copy-row">
        <input
          id={inputId}
          value={url}
          readOnly
          onFocus={(event) => event.currentTarget.select()}
        />
        <button type="button" onClick={() => void copy()}>
          Copy link
        </button>
        {canShare && (
          <button type="button" className="secondary" onClick={() => void shareLink()}>
            Share
          </button>
        )}
      </div>
      <p className="hint" aria-live="polite">
        {status === 'copied' && 'Link copied.'}
        {status === 'manual' && 'Press Ctrl+C (or ⌘C) to copy the selected link.'}
        {status === 'idle' && note}
      </p>
    </div>
  );
}
