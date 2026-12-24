import { useState } from 'react';
import { api, type HostDiagnosis } from './bridge';

/** Shown instead of a session when the host does not answer: what is wrong and, if possible, a button that fixes it. */
export function HostUnreachable({ diagnosis, onRetry }: { diagnosis: HostDiagnosis; onRetry: () => void }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  const start = async () => {
    setBusy(true);
    setError('');
    try {
      const { state } = await api.tailscaleStart();
      if (state === 'running') onRetry();
      else if (state === 'login') setError('Tailscale is waiting for you to sign in. Sign in there, then try again.');
      else setError('Tailscale is not connected yet. Try again in a moment.');
    } catch (err) {
      setError((err as Error).message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <>
      <div className="error">{diagnosis.message}</div>
      <div className="muted">{error || diagnosis.hint}</div>
      <div className="row">
        {diagnosis.canStartTailscale && (
          <button className="primary" disabled={busy} onClick={() => void start()}>
            {busy ? 'Starting Tailscale …' : 'Start Tailscale and connect'}
          </button>
        )}
        <button className={diagnosis.canStartTailscale ? '' : 'primary'} disabled={busy} onClick={onRetry}>
          Try again
        </button>
      </div>
    </>
  );
}
