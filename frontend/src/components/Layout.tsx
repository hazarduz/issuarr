import { Activity, BookOpen, CalendarDays, Cog, HeartPulse, Menu, Moon, Search, Sun, TriangleAlert, Bell, House, CheckCircle2, CircleAlert, Info, LogOut, UserRound, Users } from 'lucide-react';
import { useEffect, useMemo, useRef, useState } from 'react';
import { Link, NavLink, Outlet, useLocation, useNavigate } from 'react-router-dom';
import { queue, titles, kindLabel, stats } from '../data/mock';
import { Cover } from './Cover';
import { AutoUpdateCheck } from './AutoUpdateCheck';
import { api, canManage, currentUser, isConnected, serverInfo, type HealthItem } from '../data/api';
import { useLibraryVersion } from '../data/store';

type NavItem = {
  to: string;
  label: string;
  icon: typeof House;
  home?: boolean;
  end?: boolean;
  count?: number;
  sub?: { to: string; label: string }[];
};

/** What a reader (an invited friend) sees: browsing and reading only. */
const readerNav: NavItem[] = [
  { to: '/', label: 'Home', icon: House, home: true },
  { to: '/library', label: 'Library', icon: BookOpen, end: true },
  { to: '/calendar', label: 'Calendar', icon: CalendarDays },
];

const buildNav = (missingCount: number, queueCount: number): NavItem[] => [
  { to: '/', label: 'Home', icon: House, home: true },
  {
    to: '/library',
    label: 'Library',
    icon: BookOpen,
    end: true,
    sub: [
      { to: '/add', label: 'Add New' },
      { to: '/import', label: 'Library Import' },
    ],
  },
  { to: '/calendar', label: 'Calendar', icon: CalendarDays },
  {
    to: '/activity',
    label: 'Activity',
    icon: Activity,
    count: queueCount,
    sub: [
      { to: '/activity', label: 'Queue' },
      { to: '/activity/history', label: 'History' },
      { to: '/activity/blocklist', label: 'Blocklist' },
    ],
  },
  {
    to: '/wanted',
    label: 'Wanted',
    icon: TriangleAlert,
    count: missingCount,
    sub: [
      { to: '/wanted', label: 'Missing' },
      { to: '/wanted/cutoff', label: 'Cutoff Unmet' },
    ],
  },
  {
    to: '/settings',
    label: 'Settings',
    icon: Cog,
    sub: [
      { to: '/settings/media', label: 'Media Management' },
      { to: '/settings/profiles', label: 'Profiles' },
      { to: '/settings/indexers', label: 'Indexers' },
      { to: '/settings/downloadclients', label: 'Download Clients' },
      { to: '/settings/connect', label: 'Connect' },
      { to: '/settings/general', label: 'General' },
      { to: '/settings/users', label: 'Users' },
    ],
  },
  { to: '/system', label: 'System', icon: HeartPulse },
];

function useTheme() {
  const [theme, setTheme] = useState<'dark' | 'light'>(() => {
    try {
      return (localStorage.getItem('issuarr-theme') as 'dark' | 'light') || 'dark';
    } catch {
      return 'dark';
    }
  });
  useEffect(() => {
    document.documentElement.dataset.theme = theme;
    try {
      localStorage.setItem('issuarr-theme', theme);
    } catch {
      /* private mode */
    }
  }, [theme]);
  return [theme, () => setTheme((t) => (t === 'dark' ? 'light' : 'dark'))] as const;
}

function AccountMenu() {
  const user = currentUser();
  const [open, setOpen] = useState(false);
  const ref = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const close = (e: MouseEvent) => ref.current && !ref.current.contains(e.target as Node) && setOpen(false);
    document.addEventListener('mousedown', close);
    return () => document.removeEventListener('mousedown', close);
  }, []);
  if (!user) return null;
  const base = serverInfo()?.urlBase ?? '';
  return (
    <div className="rel-wrap" ref={ref}>
      <button className="avatar-btn" aria-label="Account" title={user.username} onClick={() => setOpen((o) => !o)}>
        {user.username.slice(0, 1).toUpperCase()}
      </button>
      {open && (
        <div className="menu account-pop">
          <div className="account-head">
            <div style={{ fontWeight: 600 }}>{user.username}</div>
            <div className="muted" style={{ fontSize: 12 }}>
              {user.isOwner ? 'Owner' : user.role === 'admin' ? 'Admin' : 'Reader'}
              {!user.loggedIn && ' · not logged in'}
            </div>
          </div>
          <Link to="/account" onClick={() => setOpen(false)}>
            <UserRound size={15} /> My Account
          </Link>
          {user.role === 'admin' && (
            <Link to="/settings/users" onClick={() => setOpen(false)}>
              <Users size={15} /> Users
            </Link>
          )}
          {user.loggedIn ? (
            <a href={`${base}/logout`}>
              <LogOut size={15} /> Log out
            </a>
          ) : (
            <a href={`${base}/login`}>
              <LogOut size={15} /> Log in as someone else
            </a>
          )}
        </div>
      )}
    </div>
  );
}

function GlobalSearch() {
  const libVersion = useLibraryVersion();
  const [q, setQ] = useState('');
  const [open, setOpen] = useState(false);
  const [sel, setSel] = useState(0);
  const ref = useRef<HTMLInputElement>(null);
  const navigate = useNavigate();
  const base = serverInfo()?.urlBase ?? '';

  const results = useMemo(() => {
    const s = q.trim().toLowerCase();
    if (!s) return [];
    return titles
      .filter(
        (t) =>
          t.name.toLowerCase().includes(s) ||
          t.publisher.toLowerCase().includes(s) ||
          t.tags.some((tag) => tag.toLowerCase().includes(s)) ||
          t.issues.some((i) => i.number.toLowerCase().includes(s) || (i.title?.toLowerCase().includes(s) ?? false)),
      )
      .slice(0, 8);
  }, [q, libVersion]);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.metaKey || e.ctrlKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        ref.current?.focus();
        ref.current?.select();
        return;
      }
      const el = document.activeElement as HTMLElement | null;
      const typing = el && (['INPUT', 'TEXTAREA', 'SELECT'].includes(el.tagName) || el.isContentEditable);
      if (e.key === '/' && !e.metaKey && !e.ctrlKey && !e.altKey && !typing) {
        e.preventDefault();
        ref.current?.focus();
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);

  const go = (slug: string) => {
    navigate(`/title/${slug}`);
    setQ('');
    setOpen(false);
    ref.current?.blur();
  };

  return (
    <div className="search">
      <Search size={16} />
      <input
        ref={ref}
        value={q}
        placeholder="Search library, books, tags…"
        aria-label="Search library"
        onChange={(e) => {
          setQ(e.target.value);
          setSel(0);
          setOpen(true);
        }}
        onFocus={() => setOpen(true)}
        onBlur={() => setTimeout(() => setOpen(false), 120)}
        onKeyDown={(e) => {
          if (e.key === 'ArrowDown') {
            e.preventDefault();
            setSel((s) => Math.min(s + 1, Math.max(0, results.length - 1)));
          }
          if (e.key === 'ArrowUp') {
            e.preventDefault();
            setSel((s) => Math.max(s - 1, 0));
          }
          if (e.key === 'Enter' && results[sel]) go(results[sel].slug);
          if (e.key === 'Escape') {
            setOpen(false);
            ref.current?.blur();
          }
        }}
      />
      {!q && <kbd>/</kbd>}
      {open && q && (
        <div className="search-results">
          {results.length === 0 && canManage() && (
            <Link to={`/add?term=${encodeURIComponent(q)}`} style={{ padding: 8, display: 'block' }}>
              No matches. <span style={{ color: 'var(--accent)' }}>Search for "{q}" to add it →</span>
            </Link>
          )}
          {results.length === 0 && !canManage() && <div className="muted" style={{ padding: 8 }}>No matches in library</div>}
          {results.map((t, i) => (
            <a
              key={t.id}
              className={i === sel ? 'active' : ''}
              onMouseDown={(e) => {
                e.preventDefault();
                go(t.slug);
              }}
              href={`${base}/title/${t.slug}`}
            >
              <div className="thumb">
                <Cover title={t} size="sm" />
              </div>
              <div>
                <div style={{ fontWeight: 600 }}>{t.name}</div>
                <div style={{ fontSize: 12, color: 'var(--text-faint)' }}>
                  {kindLabel[t.kind]}
                  {t.publisher ? ` · ${t.publisher}` : ''} · {t.year}
                </div>
              </div>
            </a>
          ))}
        </div>
      )}
    </div>
  );
}

export function Layout() {
  const [theme, toggleTheme] = useTheme();
  const [menuOpen, setMenuOpen] = useState(false);
  const location = useLocation();
  useLibraryVersion();
  const [queueCount, setQueueCount] = useState(isConnected() ? 0 : queue.length);
  const [health, setHealth] = useState<HealthItem[]>([]);
  const [healthOpen, setHealthOpen] = useState(false);
  const healthRef = useRef<HTMLDivElement>(null);

  // Poll the queue size and health every 30s for the sidebar badge and the bell.
  useEffect(() => {
    if (!isConnected() || !canManage()) return;
    const poll = () => {
      api
        .queue()
        .then((q) => setQueueCount(q.records.length))
        .catch(() => {});
      api
        .health()
        .then(setHealth)
        .catch(() => {});
    };
    poll();
    const t = setInterval(poll, 30000);
    return () => clearInterval(t);
  }, [location.pathname]);

  useEffect(() => {
    const close = (e: MouseEvent) => healthRef.current && !healthRef.current.contains(e.target as Node) && setHealthOpen(false);
    document.addEventListener('mousedown', close);
    return () => document.removeEventListener('mousedown', close);
  }, []);

  const nav = canManage()
    ? buildNav(
        titles.reduce((n, t) => n + (t.monitored ? stats(t).missing : 0), 0),
        queueCount,
      )
    : readerNav;
  const worst = health.some((h) => h.type === 'error') ? 'var(--danger)' : health.some((h) => h.type === 'warning') ? 'var(--warn)' : health.length ? 'var(--info)' : null;

  useEffect(() => setMenuOpen(false), [location.pathname]);

  return (
    <div className="shell">
      <Link to="/" className="brand">
        <img src={`${serverInfo()?.urlBase ?? ''}/logo.svg`} alt="" />
        <span>
          Issu<span className="arr">arr</span>
        </span>
      </Link>

      <header className="header">
        <button className="icon-btn mobile-only" onClick={() => setMenuOpen((o) => !o)} aria-label="Menu">
          <Menu size={20} />
        </button>
        <GlobalSearch />
        <span className="header-spacer" />
        {!isConnected() && (
          <span className="pill warn" title="The Issuarr backend isn't reachable, so the UI is showing sample data.">
            Demo data
          </span>
        )}
        {canManage() && (
          <div className="rel-wrap" ref={healthRef}>
            <button className="icon-btn" aria-label="Health" onClick={() => setHealthOpen((o) => !o)}>
              <Bell size={19} />
              {worst && <span className="dot" style={{ background: worst }} />}
            </button>
            {healthOpen && (
              <div className="menu health-pop">
                <div style={{ fontWeight: 600, padding: '6px 10px' }}>Health</div>
                {!isConnected() && (
                  <div className="muted" style={{ padding: 10 }}>
                    Showing sample data. Run the Issuarr backend for live status.
                  </div>
                )}
                {isConnected() && health.length === 0 && (
                  <div className="health">
                    <CheckCircle2 size={18} color="var(--ok)" /> Everything looks good
                  </div>
                )}
                {health.map((h) => (
                  <Link key={h.source + h.message} to={h.link ?? '/system'} className="health" onClick={() => setHealthOpen(false)} style={{ display: 'flex' }}>
                    {h.type === 'error' ? (
                      <CircleAlert size={18} color="var(--danger)" />
                    ) : h.type === 'warning' ? (
                      <TriangleAlert size={18} color="var(--warn)" />
                    ) : (
                      <Info size={18} color="var(--info)" />
                    )}
                    <span style={{ fontSize: 13 }}>{h.message}</span>
                  </Link>
                ))}
              </div>
            )}
          </div>
        )}
        <button className="icon-btn" onClick={toggleTheme} aria-label="Toggle theme">
          {theme === 'dark' ? <Sun size={19} /> : <Moon size={19} />}
        </button>
        <AccountMenu />
      </header>

      <nav className={`sidebar ${menuOpen ? 'open' : ''}`}>
        {nav.map((item) => {
          const active = item.home
            ? location.pathname === '/'
            : item.end
              ? location.pathname.startsWith('/library') || location.pathname.startsWith('/title') || ['/add', '/import'].includes(location.pathname)
              : location.pathname.startsWith(item.to);
          const Icon = item.icon;
          return (
            <div className="nav-group" key={item.to}>
              <NavLink to={item.to} className={() => `nav-link ${active ? 'active' : ''}`} end={item.end}>
                <Icon size={19} strokeWidth={1.8} />
                {item.label}
                {item.count ? <span className="count">{item.count}</span> : null}
              </NavLink>
              {active && item.sub && (
                <div className="nav-sub">
                  {item.sub.map((s) => (
                    <NavLink key={s.to} to={s.to} end>
                      {s.label}
                    </NavLink>
                  ))}
                </div>
              )}
            </div>
          );
        })}

        <div className="sidebar-footer">
          <div style={{ fontWeight: 600, color: 'var(--text)' }}>Issuarr v{serverInfo()?.version ?? '0.3.0'}</div>
          <div className="row">
            <span>Library</span>
            <span>{titles.length} titles</span>
          </div>
          <div className="row">
            <span>Mode</span>
            <span>{isConnected() ? 'Live' : 'Demo'}</span>
          </div>
        </div>
      </nav>

      <main className="main">
        <Outlet />
      </main>
      <AutoUpdateCheck />
    </div>
  );
}
