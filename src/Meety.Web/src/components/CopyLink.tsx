import { useId, useState } from 'react';

/** Shows the invitation link with a copy button (falls back to selecting the text). */
export function CopyLink({ url }: { url: string }) {
  const inputId = useId();
  const [status, setStatus] = useState<'idle' | 'copied' | 'manual'>('idle');

  async function copy() {
    try {
      await navigator.clipboard.writeText(url);
      setStatus('copied');
    } catch {
      (document.getElementById(inputId) as HTMLInputElement | null)?.select();
      setStatus('manual');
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
      </div>
      <p className="hint" aria-live="polite">
        {status === 'copied' &&
          'Link copied. Anyone with the link can join while the meeting exists.'}
        {status === 'manual' && 'Press Ctrl+C (or ⌘C) to copy the selected link.'}
        {status === 'idle' && 'Anyone with this link can join while the meeting exists.'}
      </p>
    </div>
  );
}
