import { useId, useState, type FormEvent } from 'react';
import { api, describeError } from '../api';

const maxLength = 64;

interface NameFormProps {
  initialName?: string;
  submitLabel: string;
  onSaved: (name: string) => void;
  onCancel?: () => void;
}

/** Asks for the display name and saves it on the server (protected cookie). */
export function NameForm({ initialName = '', submitLabel, onSaved, onCancel }: NameFormProps) {
  const inputId = useId();
  const errorId = useId();
  const [name, setName] = useState(initialName);
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (name.trim() === '') {
      setError('Enter a name so others know who you are.');
      return;
    }
    setSaving(true);
    setError(null);
    try {
      const saved = await api.setIdentity(name);
      onSaved(saved.displayName);
    } catch (caught) {
      setError(describeError(caught));
    } finally {
      setSaving(false);
    }
  }

  return (
    <form className="name-form" onSubmit={(event) => void submit(event)} noValidate>
      <label htmlFor={inputId}>Your name</label>
      <input
        id={inputId}
        name="displayName"
        value={name}
        maxLength={maxLength}
        autoComplete="nickname"
        autoFocus
        aria-invalid={error !== null}
        aria-describedby={error ? errorId : undefined}
        onChange={(event) => setName(event.target.value)}
      />
      <p className="hint">Shown to others in the meeting. Not verified, and not an account.</p>
      {error && (
        <p id={errorId} className="error" role="alert">
          {error}
        </p>
      )}
      <div className="actions">
        <button type="submit" disabled={saving}>
          {saving ? 'Saving…' : submitLabel}
        </button>
        {onCancel && (
          <button type="button" className="secondary" onClick={onCancel} disabled={saving}>
            Cancel
          </button>
        )}
      </div>
    </form>
  );
}
