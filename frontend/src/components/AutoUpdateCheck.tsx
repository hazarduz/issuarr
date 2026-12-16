import { ArrowUpCircle, X } from 'lucide-react';
import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { canManage, isConnected, updates, type UpdateCheckResult } from '../data/api';

const SESSION_KEY = 'issuarr-update-banner-dismissed';

/**
 * Quietly checks for a newer Issuarr release once when an admin opens the app,
 * showing a dismissible floating card linking to System → Updates.
 */
export function AutoUpdateCheck() {
  const [result, setResult] = useState<UpdateCheckResult | null>(null);
  const [dismissed, setDismissed] = useState(() => {
    try {
      return sessionStorage.getItem(SESSION_KEY) === '1';
    } catch {
      return false;
    }
  });

  useEffect(() => {
    if (!isConnected() || !canManage() || dismissed) return;
    let cancelled = false;
    (async () => {
      try {
        const status = await updates.status();
        if (cancelled || !status.autoCheck) return;
        const check = await updates.check();
        if (!cancelled && check.latest) {
          setResult(check);
        }
      } catch {
        // Background courtesy check — never disrupt the user if offline or rate-limited.
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [dismissed]);

  if (!result?.latest || dismissed) return null;

  const dismiss = () => {
    setDismissed(true);
    try {
      sessionStorage.setItem(SESSION_KEY, '1');
    } catch {
      /* ignore */
    }
  };

  return (
    <div className="update-banner" role="status">
      <div style={{ display: 'flex', alignItems: 'flex-start', gap: 10 }}>
        <ArrowUpCircle size={20} color="var(--accent)" style={{ flexShrink: 0, marginTop: 1 }} />
        <div style={{ flex: 1, minWidth: 0 }}>
          <div style={{ fontWeight: 700, fontSize: 13.5 }}>Issuarr v{result.latest.version} is available</div>
          <div className="muted" style={{ fontSize: 12, marginTop: 2 }}>
            You're on v{result.current}.
          </div>
          <div style={{ display: 'flex', gap: 8, marginTop: 10 }}>
            <Link className="btn primary sm" to="/system" onClick={dismiss}>
              View in System
            </Link>
            <button className="btn ghost sm" onClick={dismiss}>
              Later
            </button>
          </div>
        </div>
        <button className="toast-close" onClick={dismiss} aria-label="Dismiss update notification">
          <X size={14} />
        </button>
      </div>
    </div>
  );
}
