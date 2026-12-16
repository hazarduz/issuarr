import {
  Archive,
  BookOpen,
  CheckCircle2,
  CircleAlert,
  Copy,
  Database,
  Download,
  HardDrive,
  Info,
  Loader2,
  Play,
  RefreshCw,
  ScrollText,
  Trash2,
  TriangleAlert,
} from 'lucide-react';
import { useCallback, useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { useToast } from '../components/Toast';
import { Grow, Sep, Tool, Toolbar } from '../components/Toolbar';
import { UpdatesPanel } from '../components/UpdatesPanel';
import {
  api,
  formatBytes,
  formatUptime,
  isConnected,
  serverInfo,
  timeAgo,
  type Command,
  type HealthItem,
  type LogEntry,
  type ScheduledTask,
} from '../data/api';
import { stats, titles } from '../data/mock';
import { runCommand, useDocumentTitle, useLibraryVersion } from '../data/store';

const demoHealth: HealthItem[] = [
  {
    source: 'DownloadClientCheck',
    type: 'warning',
    message: 'Transmission is unavailable: unable to connect to 192.168.1.20:9091.',
  },
];

const icon = {
  error: <CircleAlert size={18} color="var(--danger)" />,
  warning: <TriangleAlert size={18} color="var(--warn)" />,
  notice: <Info size={18} color="var(--info)" />,
};

const levelCls: Record<LogEntry['level'], string> = {
  trace: '',
  debug: '',
  info: 'info',
  warning: 'warn',
  error: 'danger',
  critical: 'danger',
};

export default function System() {
  useDocumentTitle('System');
  useLibraryVersion();
  const issues = titles.reduce((n, t) => n + stats(t).have, 0);
  const [health, setHealth] = useState<HealthItem[]>(isConnected() ? [] : demoHealth);
  const [status, setStatus] = useState<Record<string, string | number | boolean> | null>(null);
  const [checking, setChecking] = useState(false);
  const [tasks, setTasks] = useState<ScheduledTask[]>([]);
  const [commands, setCommands] = useState<Command[]>([]);
  const [logs, setLogs] = useState<LogEntry[]>([]);
  const [logLevel, setLogLevel] = useState<'all' | 'info' | 'warning' | 'error'>('all');
  const [logSearch, setLogSearch] = useState('');
  const [running, setRunning] = useState<string | null>(null);
  const toast = useToast();

  const loadLogs = useCallback(() => {
    if (!isConnected()) return;
    api
      .logs(logLevel, logSearch, 200)
      .then(setLogs)
      .catch(() => {});
  }, [logLevel, logSearch]);

  useEffect(() => {
    if (!isConnected()) return;
    const poll = () => {
      api.tasks().then(setTasks).catch(() => {});
      api.commands().then(setCommands).catch(() => {});
    };
    poll();
    const t = setInterval(poll, 5000);
    return () => clearInterval(t);
  }, []);

  useEffect(() => {
    loadLogs();
    if (!isConnected()) return;
    const t = setInterval(loadLogs, 5000);
    return () => clearInterval(t);
  }, [loadLogs]);

  const runTask = async (name: string) => {
    setRunning(name);
    try {
      const cmd = await runCommand(name);
      toast(cmd.message ?? 'Done');
    } catch (e) {
      toast(e instanceof Error ? e.message : 'Failed', 'error');
    } finally {
      setRunning(null);
      api.tasks().then(setTasks).catch(() => {});
    }
  };

  const load = async () => {
    if (!isConnected()) return;
    setChecking(true);
    try {
      const [h, s] = await Promise.all([api.health(), api.status()]);
      setHealth(h);
      setStatus(s);
      loadLogs();
    } finally {
      setChecking(false);
    }
  };

  useEffect(() => {
    load();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const clearLogs = async () => {
    try {
      await api.clearLogs();
      setLogs([]);
      toast('Logs cleared');
    } catch (e) {
      toast(e instanceof Error ? e.message : 'Could not clear logs', 'error');
    }
  };

  const copyLogs = () => {
    const text = logs
      .map((l) => `${l.timestamp} [${l.level.toUpperCase()}] ${l.category}: ${l.message}${l.exception ? `\n${l.exception}` : ''}`)
      .join('\n');
    navigator.clipboard?.writeText(text).then(() => toast('Logs copied to clipboard'));
  };

  const backupUrl = api.backupUrl();

  return (
    <>
      <Toolbar>
        <Tool icon={RefreshCw} label="Run Health Check" onClick={load} spin={checking} />
        {isConnected() && backupUrl && (
          <>
            <Sep />
            <a className="tool" href={backupUrl} download>
              <Download size={18} strokeWidth={1.8} />
              <span>Download Backup</span>
            </a>
          </>
        )}
        <Grow />
      </Toolbar>
      <div className="page">
        <h1 className="page-title">System</h1>
        <div className="stats">
          <div className="card stat">
            <div className="k">
              <BookOpen size={15} /> Titles
            </div>
            <div className="v">{titles.length}</div>
          </div>
          <div className="card stat">
            <div className="k">
              <Database size={15} /> Issues on disk
            </div>
            <div className="v">{issues}</div>
          </div>
          <div className="card stat">
            <div className="k">
              <HardDrive size={15} /> {status?.uptimeSeconds != null ? 'Uptime' : 'Mode'}
            </div>
            <div className="v">
              {status?.uptimeSeconds != null ? formatUptime(Number(status.uptimeSeconds)) : isConnected() ? 'Live' : 'Demo'}
            </div>
          </div>
          <div className="card stat">
            <div className="k">
              <Info size={15} /> Version
            </div>
            <div className="v">{serverInfo()?.version ?? '0.3.0'}</div>
          </div>
        </div>

        <div className="card" style={{ marginBottom: 22 }}>
          <div className="card-head">Health</div>
          {health.length === 0 ? (
            <div className="health">
              <CheckCircle2 size={18} color="var(--ok)" />
              <div style={{ fontWeight: 600 }}>No issues found</div>
            </div>
          ) : (
            health.map((h) => (
              <div className="health" key={h.source + h.message}>
                {icon[h.type]}
                <div style={{ flex: 1 }}>
                  <div style={{ fontWeight: 600 }}>{h.message}</div>
                  <div style={{ color: 'var(--text-faint)', fontSize: 12 }}>{h.source}</div>
                </div>
                {h.link && (
                  <Link className="btn sm" to={h.link}>
                    Fix
                  </Link>
                )}
              </div>
            ))
          )}
        </div>

        {isConnected() && <UpdatesPanel />}

        {isConnected() && backupUrl && (
          <div className="card" style={{ marginBottom: 22 }}>
            <div className="card-head" style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
              <Archive size={16} color="var(--accent)" /> Backup
            </div>
            <div className="card-body" style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 16, flexWrap: 'wrap' }}>
              <div>
                <div style={{ fontWeight: 600, marginBottom: 2 }}>Database &amp; Configuration Snapshot</div>
                <div className="muted" style={{ fontSize: 13 }}>
                  Downloads a consistent SQLite snapshot of <span className="mono">issuarr.db</span> and <span className="mono">config.xml</span> as a zip archive without stopping Issuarr.
                </div>
              </div>
              <a className="btn primary" href={backupUrl} download>
                <Download size={16} /> Download Backup (.zip)
              </a>
            </div>
          </div>
        )}

        {isConnected() && (
          <div className="card table-wrap" style={{ marginBottom: 22 }}>
            <div className="card-head">Scheduled Tasks</div>
            <table className="table">
              <thead>
                <tr>
                  <th>Task</th>
                  <th>Every</th>
                  <th>Last run</th>
                  <th>Next run</th>
                  <th style={{ width: 60 }} />
                </tr>
              </thead>
              <tbody>
                {tasks.map((t) => (
                  <tr key={t.name}>
                    <td style={{ fontWeight: 600 }}>{t.label}</td>
                    <td className="muted">{t.interval >= 60 ? `${t.interval / 60} hours` : `${t.interval} min`}</td>
                    <td className="muted">{timeAgo(t.lastRun)}</td>
                    <td className="muted">{timeAgo(t.nextRun)}</td>
                    <td>
                      <button className="icon-btn" style={{ width: 30, height: 30 }} title="Run now" onClick={() => runTask(t.name)} disabled={running !== null}>
                        {running === t.name ? <Loader2 size={15} className="spin-icon" /> : <Play size={15} />}
                      </button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}

        {commands.length > 0 && (
          <div className="card table-wrap" style={{ marginBottom: 22 }}>
            <div className="card-head">Recent Jobs</div>
            <table className="table">
              <thead>
                <tr>
                  <th>Job</th>
                  <th>Status</th>
                  <th>Result</th>
                  <th>Started</th>
                  <th>Took</th>
                </tr>
              </thead>
              <tbody>
                {commands.slice(0, 15).map((c) => (
                  <tr key={c.id}>
                    <td>
                      {c.name.replace(/([a-z])([A-Z])/g, '$1 $2')} {!c.manual && <span className="pill">scheduled</span>}
                    </td>
                    <td>
                      <span className={`pill ${c.status === 'completed' ? 'ok' : c.status === 'failed' ? 'danger' : 'info'}`}>{c.status}</span>
                    </td>
                    <td className="muted" style={{ whiteSpace: 'normal' }}>
                      {c.message ?? ''}
                    </td>
                    <td className="muted">{timeAgo(c.started ?? c.queued)}</td>
                    <td className="muted num">
                      {c.started && c.ended ? `${((new Date(c.ended).getTime() - new Date(c.started).getTime()) / 1000).toFixed(1)}s` : '—'}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}

        {isConnected() && (
          <div className="card" style={{ marginBottom: 22 }}>
            <div className="card-head log-head">
              <span style={{ display: 'inline-flex', alignItems: 'center', gap: 8 }}>
                <ScrollText size={16} color="var(--accent)" /> Application Logs
                <span className="muted" style={{ fontWeight: 400, fontSize: 12 }}>
                  ({logs.length})
                </span>
              </span>
              <div className="log-controls">
                <div className="segmented">
                  {(['all', 'info', 'warning', 'error'] as const).map((lvl) => (
                    <button key={lvl} className={logLevel === lvl ? 'on' : ''} onClick={() => setLogLevel(lvl)}>
                      {lvl === 'all' ? 'All' : lvl === 'info' ? 'Info+' : lvl === 'warning' ? 'Warn+' : 'Error'}
                    </button>
                  ))}
                </div>
                <input
                  className="input log-search"
                  placeholder="Filter logs…"
                  value={logSearch}
                  onChange={(e) => setLogSearch(e.target.value)}
                  aria-label="Filter logs"
                />
                <button className="btn sm ghost" title="Copy logs" onClick={copyLogs} disabled={logs.length === 0}>
                  <Copy size={14} />
                </button>
                <button className="btn sm ghost" title="Clear logs" onClick={clearLogs} disabled={logs.length === 0}>
                  <Trash2 size={14} />
                </button>
              </div>
            </div>
            {logs.length === 0 ? (
              <div className="muted" style={{ padding: 20, textAlign: 'center' }}>
                No matching log entries.
              </div>
            ) : (
              <div className="log-list scroll">
                {logs.map((entry) => (
                  <div className="log-row" key={entry.id}>
                    <span className="log-time mono" title={new Date(entry.timestamp).toLocaleString()}>
                      {new Date(entry.timestamp).toLocaleTimeString([], { hour12: false })}
                    </span>
                    <span className={`pill ${levelCls[entry.level]}`}>{entry.level}</span>
                    <span className="log-cat mono">{entry.category}</span>
                    <div className="log-msg">
                      <div>{entry.message}</div>
                      {entry.exception && <pre className="log-exc mono">{entry.exception}</pre>}
                    </div>
                  </div>
                ))}
              </div>
            )}
          </div>
        )}

        {status && (
          <div className="card">
            <div className="card-head">About</div>
            <div className="card-body">
              {[
                ['Version', status.version],
                ['App data', status.appData],
                ['Database', `${status.databaseType}${status.databaseSizeBytes ? ` (${formatBytes(Number(status.databaseSizeBytes))})` : ''}`],
                ['Memory', status.memoryMb != null ? `${status.memoryMb} MB` : '—'],
                ['Uptime', status.uptimeSeconds != null ? formatUptime(Number(status.uptimeSeconds)) : '—'],
                ['.NET', status.runtimeVersion],
                ['OS', status.osName],
                ['Docker', status.isDocker ? 'Yes' : 'No'],
                ['Started', new Date(String(status.startTime)).toLocaleString()],
              ].map(([k, v]) => (
                <div className="form-row" key={String(k)} style={{ padding: '8px 0' }}>
                  <label style={{ padding: 0 }}>{k}</label>
                  <div className="mono">{String(v)}</div>
                </div>
              ))}
            </div>
          </div>
        )}
      </div>
    </>
  );
}
