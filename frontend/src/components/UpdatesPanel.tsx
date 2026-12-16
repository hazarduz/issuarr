import { ArrowUpCircle, CheckCircle2, CircleAlert, ExternalLink, Loader2, RefreshCw, Sparkles } from 'lucide-react';
import { useCallback, useEffect, useRef, useState } from 'react';
import { api, isConnected, timeAgo, updates, type LastUpdateResult, type UpdateCheckResult, type UpdateStatusResult } from '../data/api';
import { Modal } from './Modal';
import { useToast } from './Toast';

function Switch({ on, disabled, onChange }: { on: boolean; disabled?: boolean; onChange: (v: boolean) => void }) {
  return (
    <button
      type="button"
      className={`switch ${on ? 'on' : ''}`}
      disabled={disabled}
      onClick={() => !disabled && onChange(!on)}
      aria-pressed={on}
      style={disabled ? { opacity: 0.45, cursor: 'not-allowed' } : undefined}
    />
  );
}

export function UpdatesPanel() {
  const toast = useToast();
  const [status, setStatus] = useState<UpdateStatusResult | null>(null);
  const [repo, setRepo] = useState('hazarduz/issuarr');
  const [tokenInput, setTokenInput] = useState('');
  const [saving, setSaving] = useState(false);

  const [checking, setChecking] = useState(false);
  const [check, setCheck] = useState<UpdateCheckResult | null>(null);
  const [applying, setApplying] = useState(false);
  const [progress, setProgress] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [done, setDone] = useState(false);
  const pollTimer = useRef<number | undefined>(undefined);

  const loadStatus = useCallback(async () => {
    if (!isConnected()) return;
    try {
      const s = await updates.status();
      setStatus(s);
      setRepo(s.repo || 'hazarduz/issuarr');
    } catch {
      /* ignore */
    }
  }, []);

  useEffect(() => {
    loadStatus();
    return () => window.clearTimeout(pollTimer.current);
  }, [loadStatus]);

  const saveConfig = async (patch: Record<string, string>) => {
    setSaving(true);
    try {
      await api.saveConfig(patch);
      await loadStatus();
      setTokenInput('');
      toast('Update settings saved');
    } catch (e) {
      toast(e instanceof Error ? e.message : 'Could not save update settings', 'error');
    } finally {
      setSaving(false);
    }
  };

  const runCheck = async () => {
    setChecking(true);
    setError(null);
    setProgress(null);
    setDone(false);
    try {
      const res = await updates.check();
      setCheck(res);
      if (!res.latest) {
        toast(`You're up to date (v${res.current})`);
      }
    } catch (e) {
      toast(e instanceof Error ? e.message : 'Update check failed', 'error');
    } finally {
      setChecking(false);
    }
  };

  // Polls /api/v1/update/status until the version changes (the new container started)
  // or the detached update helper finishes and reports its result.
  const watchUpdate = (targetVersion: string, startedVersion: string, since: number) => {
    const poll = async () => {
      try {
        const d = await updates.status();
        setStatus(d);
        if (d.version && d.version !== startedVersion) {
          setProgress(`Updated to v${d.version}! Reloading…`);
          setDone(true);
          setApplying(false);
          window.setTimeout(() => window.location.reload(), 1500);
          return;
        }
        if (!d.running && d.last?.finishedAt && new Date(d.last.finishedAt).getTime() >= since - 5000) {
          if (d.last.ok) {
            setProgress(d.last.message || `Updated to v${targetVersion}. Reloading…`);
            setDone(true);
            setApplying(false);
            window.setTimeout(() => window.location.reload(), 1500);
            return;
          }
          setError(d.last.message || 'Update failed.');
          setApplying(false);
          return;
        }
      } catch {
        // Container is restarting — keep polling until it comes back up.
        setProgress('Restarting Issuarr on the new version…');
      }

      if (Date.now() - since < 15 * 60_000) {
        pollTimer.current = window.setTimeout(poll, 3000);
      } else {
        setError("The update is taking longer than expected. Check the Issuarr container's logs.");
        setApplying(false);
      }
    };
    pollTimer.current = window.setTimeout(poll, 4000);
  };

  const applyUpdate = async (targetVersion: string) => {
    setApplying(true);
    setError(null);
    setDone(false);
    setProgress('Downloading and restarting…');
    const since = Date.now();
    const startedVersion = status?.version ?? check?.current ?? '';
    try {
      const res = await updates.apply(targetVersion);
      setProgress(res.message);
      watchUpdate(targetVersion, startedVersion, since);
    } catch (e) {
      setError(e instanceof Error ? e.message : "Couldn't start the update.");
      setApplying(false);
    }
  };

  const closeModal = () => {
    if (applying && !done) return;
    window.clearTimeout(pollTimer.current);
    setCheck(null);
    setError(null);
    setProgress(null);
    setDone(false);
  };

  const mode = status?.mode ?? 'manual';
  const last: LastUpdateResult | undefined = status?.last;

  return (
    <>
      <div className="card" style={{ marginBottom: 22 }}>
        <div className="card-head log-head">
          <span style={{ display: 'inline-flex', alignItems: 'center', gap: 8 }}>
            <ArrowUpCircle size={16} color="var(--accent)" /> Updates
            <span className={`pill ${mode === 'docker' ? 'ok' : ''}`}>
              {mode === 'docker' ? 'One-click OTA on' : 'Manual Docker'}
            </span>
          </span>
          <button className="btn sm" onClick={runCheck} disabled={checking || !isConnected()}>
            {checking ? <Loader2 size={14} className="spin-icon" /> : <RefreshCw size={14} />}
            {checking ? 'Checking…' : 'Check now'}
          </button>
        </div>

        <div className="card-body">
          <p className="muted" style={{ marginTop: 0, marginBottom: 14, fontSize: 13 }}>
            Issuarr <b>v{status?.version ?? '…'}</b> · Releases from <span className="mono">github.com/{status?.repo ?? repo}</span>
            {mode === 'docker'
              ? ' · Docker socket detected: one-click & automatic OTA updates are ready.'
              : ' · Mount /var/run/docker.sock for one-click OTA updates, or redeploy with docker compose pull && docker compose up -d.'}
          </p>

          {last && (
            <div className={`callout ${last.ok === false ? 'warn' : ''}`} style={{ marginBottom: 16 }}>
              {last.ok === false ? (
                <CircleAlert size={18} color="var(--danger)" style={{ flexShrink: 0, marginTop: 2 }} />
              ) : last.ok === true ? (
                <CheckCircle2 size={18} color="var(--ok)" style={{ flexShrink: 0, marginTop: 2 }} />
              ) : (
                <Loader2 size={18} className="spin-icon" color="var(--accent)" style={{ flexShrink: 0, marginTop: 2 }} />
              )}
              <div style={{ minWidth: 0, flex: 1 }}>
                <div style={{ fontWeight: 600 }}>
                  {last.ok === false ? 'Last update failed' : last.ok === true ? 'Last update succeeded' : 'Update in progress'}
                  {last.finishedAt && <span className="muted" style={{ fontWeight: 400, fontSize: 12 }}> · {timeAgo(last.finishedAt)}</span>}
                </div>
                <div className="muted" style={{ fontSize: 13 }}>
                  {last.message}
                </div>
                {last.steps && last.steps.length > 0 && (
                  <div className="mono muted" style={{ fontSize: 11.5, marginTop: 6 }}>
                    {last.steps.map((step, i) => (
                      <div key={i}>• {step}</div>
                    ))}
                  </div>
                )}
              </div>
            </div>
          )}

          <div className="form-row">
            <label>Check for updates automatically</label>
            <div>
              <Switch
                on={status?.autoCheck ?? true}
                disabled={saving || !status}
                onChange={(v) => saveConfig({ autoCheckUpdates: String(v) })}
              />
              <div className="help">Checks GitHub Releases when you open Issuarr and every 6 hours in the background.</div>
            </div>
          </div>

          <div className="form-row">
            <label>Install updates automatically (OTA)</label>
            <div>
              <Switch
                on={status?.autoInstall ?? false}
                disabled={saving || !status || mode !== 'docker'}
                onChange={(v) => saveConfig({ autoInstallUpdates: String(v) })}
              />
              <div className="help">
                {mode === 'docker'
                  ? 'Automatically pulls new releases and recreates the container during scheduled checks, with automatic rollback if startup fails.'
                  : 'Requires /var/run/docker.sock to be mounted into the container.'}
              </div>
            </div>
          </div>

          <div className="form-row">
            <label>GitHub repository</label>
            <div>
              <div style={{ display: 'flex', gap: 8, maxWidth: 420 }}>
                <input
                  className="input mono"
                  value={repo}
                  onChange={(e) => setRepo(e.target.value)}
                  placeholder="hazarduz/issuarr"
                />
                <button
                  className="btn sm"
                  disabled={saving || !repo.trim() || repo.trim() === status?.repo}
                  onClick={() => saveConfig({ updateRepo: repo.trim() })}
                >
                  Save
                </button>
              </div>
              <div className="help">Repository to check for published releases (owner/name).</div>
            </div>
          </div>

          <div className="form-row">
            <label>
              GitHub token {status?.hasToken && <span className="pill ok" style={{ marginLeft: 6 }}>Set</span>}
            </label>
            <div>
              <div style={{ display: 'flex', gap: 8, maxWidth: 420 }}>
                <input
                  className="input mono"
                  type="password"
                  autoComplete="off"
                  placeholder={status?.hasToken ? '••••••••' : 'Optional (private repos or higher rate limits)'}
                  value={tokenInput}
                  onChange={(e) => setTokenInput(e.target.value)}
                />
                <button
                  className="btn sm"
                  disabled={saving || !tokenInput.trim()}
                  onClick={() => saveConfig({ updateGithubToken: tokenInput.trim() })}
                >
                  Save
                </button>
                {status?.hasToken && (
                  <button
                    className="btn sm ghost"
                    disabled={saving}
                    onClick={() => saveConfig({ updateGithubToken: '' })}
                  >
                    Clear
                  </button>
                )}
              </div>
              <div className="help">Only needed for a private repository or to avoid GitHub anonymous API rate limits.</div>
            </div>
          </div>
        </div>
      </div>

      {check && (
        <Modal
          title={check.latest ? 'A new Issuarr is here' : "You're up to date"}
          icon={check.latest ? <Sparkles size={18} color="var(--accent)" /> : <CheckCircle2 size={18} color="var(--ok)" />}
          onClose={closeModal}
          wide
          footer={
            check.latest ? (
              <>
                <span style={{ flex: 1 }} />
                <button className="btn ghost" onClick={closeModal} disabled={applying && !done}>
                  {done ? 'Close' : 'Update later'}
                </button>
                {check.mode === 'docker' ? (
                  <button className="btn primary" onClick={() => applyUpdate(check.latest!.version)} disabled={applying}>
                    {applying ? <Loader2 size={15} className="spin-icon" /> : <ArrowUpCircle size={15} />}
                    {applying ? 'Updating…' : 'Update now'}
                  </button>
                ) : (
                  <a className="btn primary" href={check.latest.url} target="_blank" rel="noopener noreferrer">
                    <ExternalLink size={15} /> View release
                  </a>
                )}
              </>
            ) : (
              <>
                <span style={{ flex: 1 }} />
                <button className="btn" onClick={closeModal}>
                  Close
                </button>
              </>
            )
          }
        >
          {check.latest ? (
            <>
              <p className="muted" style={{ marginTop: 0 }}>
                <b>v{check.current} → v{check.latest.version}</b> · {check.changes.length} release{check.changes.length === 1 ? '' : 's'} since yours
              </p>
              <div className="update-notes">
                {check.changes.map((c) => (
                  <div key={c.tag} className="update-release">
                    <div style={{ display: 'flex', alignItems: 'center', gap: 8, marginBottom: 6 }}>
                      <span className="pill accent">v{c.version}</span>
                      {c.publishedAt && (
                        <span className="muted" style={{ fontSize: 12 }}>
                          {new Date(c.publishedAt).toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' })}
                        </span>
                      )}
                      <a href={c.url} target="_blank" rel="noopener noreferrer" className="muted" style={{ marginLeft: 'auto', fontSize: 12, display: 'inline-flex', alignItems: 'center', gap: 4 }}>
                        GitHub <ExternalLink size={12} />
                      </a>
                    </div>
                    <pre className="update-notes-body">{c.notes || 'No release notes.'}</pre>
                  </div>
                ))}
              </div>
              {(progress || error) && (
                <div className={`callout ${error ? 'warn' : ''}`} style={{ marginTop: 14, marginBottom: 0 }}>
                  {error ? <CircleAlert size={16} color="var(--danger)" /> : done ? <CheckCircle2 size={16} color="var(--ok)" /> : <Loader2 size={16} className="spin-icon" color="var(--accent)" />}
                  <span style={{ fontSize: 13 }}>{error ?? progress}</span>
                </div>
              )}
              {check.mode !== 'docker' && (
                <p className="help" style={{ marginTop: 12 }}>
                  No Docker socket mounted — update by running <span className="mono">docker compose pull &amp;&amp; docker compose up -d</span> on the host, or mount <span className="mono">/var/run/docker.sock</span> for one-click OTA updates.
                </p>
              )}
            </>
          ) : (
            <p className="muted" style={{ margin: 0 }}>
              Issuarr is running the latest version (<b>v{check.current}</b>).
            </p>
          )}
        </Modal>
      )}
    </>
  );
}
