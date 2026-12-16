import { ArrowDown, ArrowUp, Filter, LayoutGrid, List, Plus, RefreshCw, Rows3, Search as SearchIcon, X } from 'lucide-react';
import { useEffect, useMemo, useRef, useState } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { Cover } from '../components/Cover';
import { MonitorToggle, ProgressBar } from '../components/Status';
import { Grow, Sep, Tool, Toolbar } from '../components/Toolbar';
import { useToast } from '../components/Toast';
import { api, isConnected, canManage } from '../data/api';
import { kindLabel, kindPlural, parseDate, stats, titles, type Kind, type Title } from '../data/mock';
import { notifyLibrary, runCommand, useDocumentTitle, useLibraryVersion } from '../data/store';

type View = 'posters' | 'overview' | 'table';
type Sort = 'name' | 'missing' | 'next' | 'added';
type FilterId = 'all' | 'monitored' | 'unmonitored' | 'missing' | 'continuing' | 'ended' | 'unmatched';

const filters: { id: FilterId; label: string; test: (t: Title) => boolean }[] = [
  { id: 'all', label: 'All', test: () => true },
  { id: 'monitored', label: 'Monitored only', test: (t) => t.monitored },
  { id: 'unmonitored', label: 'Unmonitored', test: (t) => !t.monitored },
  {
    id: 'missing',
    label: 'Missing issues',
    test: (t) => stats(t).missing > 0,
  },
  {
    id: 'continuing',
    label: 'Continuing',
    test: (t) => t.status === 'continuing',
  },
  { id: 'ended', label: 'Ended', test: (t) => t.status === 'ended' },
  {
    id: 'unmatched',
    label: 'Not matched to a metadata source',
    test: (t) => !t.metadataSource,
  },
];

function readPref<T extends string>(key: string, fallback: T): T {
  try {
    return (localStorage.getItem(key) as T) || fallback;
  } catch {
    return fallback;
  }
}

function writePref(key: string, value: string) {
  try {
    localStorage.setItem(key, value);
  } catch {
    /* ignore */
  }
}

function fmtDate(d?: string) {
  if (!d) return '—';
  return parseDate(d).toLocaleDateString(undefined, {
    day: 'numeric',
    month: 'short',
  });
}

export default function Library() {
  useDocumentTitle('Library');
  const libVersion = useLibraryVersion();
  const [view, setViewState] = useState<View>(() => readPref<View>('issuarr-view', 'posters'));
  const [filter, setFilterState] = useState<FilterId>(() => readPref<FilterId>('issuarr-lib-filter', 'all'));
  const [filterOpen, setFilterOpen] = useState(false);
  const [searching, setSearching] = useState(false);
  const [query, setQuery] = useState('');
  const filterRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    const close = (e: MouseEvent) => filterRef.current && !filterRef.current.contains(e.target as Node) && setFilterOpen(false);
    document.addEventListener('mousedown', close);
    return () => document.removeEventListener('mousedown', close);
  }, []);

  const [params, setParams] = useSearchParams();
  const kindParam = params.get('kind');
  const kind: 'all' | Kind = kindParam === 'comic' || kindParam === 'magazine' || kindParam === 'book' ? kindParam : 'all';
  const setKind = (next: 'all' | Kind) => {
    const p = new URLSearchParams(params);
    if (next === 'all') p.delete('kind');
    else p.set('kind', next);
    setParams(p, { replace: true });
  };

  const [sort, setSortState] = useState<Sort>(() => readPref<Sort>('issuarr-lib-sort', 'name'));
  const [sortDir, setSortDirState] = useState<'asc' | 'desc'>(() => readPref<'asc' | 'desc'>('issuarr-lib-dir', 'asc'));
  const [refreshing, setRefreshing] = useState(false);
  const [posterSize, setPosterSizeState] = useState(() => {
    const saved = Number(readPref('issuarr-poster-size', '168'));
    return Number.isFinite(saved) && saved >= 130 && saved <= 240 ? saved : 168;
  });
  const toast = useToast();
  const navigate = useNavigate();

  const setView = (v: View) => {
    setViewState(v);
    writePref('issuarr-view', v);
  };

  const setFilter = (f: FilterId) => {
    setFilterState(f);
    writePref('issuarr-lib-filter', f);
  };

  const setSort = (s: Sort) => {
    setSortState(s);
    writePref('issuarr-lib-sort', s);
  };

  const toggleSortDir = () => {
    const next = sortDir === 'asc' ? 'desc' : 'asc';
    setSortDirState(next);
    writePref('issuarr-lib-dir', next);
  };

  const setPosterSize = (n: number) => {
    setPosterSizeState(n);
    writePref('issuarr-poster-size', String(n));
  };

  const list = useMemo(() => {
    const test = (filters.find((f) => f.id === filter) ?? filters[0]).test;
    const q = query.trim().toLowerCase();
    const l = titles.filter(
      (t) =>
        (kind === 'all' || t.kind === kind) &&
        test(t) &&
        (!q || t.name.toLowerCase().includes(q) || t.publisher.toLowerCase().includes(q) || t.tags.some((tag) => tag.toLowerCase().includes(q))),
    );
    const s = [...l];
    const dir = sortDir === 'asc' ? 1 : -1;
    if (sort === 'name') s.sort((a, b) => a.name.localeCompare(b.name) * dir);
    if (sort === 'missing') s.sort((a, b) => (stats(b).missing - stats(a).missing) * dir);
    if (sort === 'next') s.sort((a, b) => (stats(a).next?.releaseDate ?? '9999').localeCompare(stats(b).next?.releaseDate ?? '9999') * dir);
    if (sort === 'added') s.sort((a, b) => (b.year - a.year) * dir);
    return s;
  }, [kind, sort, sortDir, filter, query, libVersion]);

  const sorts: Sort[] = ['name', 'missing', 'next', 'added'];
  const sortLabel: Record<Sort, string> = {
    name: 'Title',
    missing: 'Missing',
    next: 'Next Issue',
    added: 'Year',
  };

  const refresh = async () => {
    if (!isConnected()) return toast('Not available with sample data. Run the Issuarr backend to use this.', 'error');
    setRefreshing(true);
    toast('Refreshing every title…', 'info');
    try {
      const cmd = await runCommand('RefreshAll');
      toast(cmd.message ?? 'Library refreshed');
    } catch (e) {
      toast(e instanceof Error ? e.message : 'Refresh failed', 'error');
    } finally {
      setRefreshing(false);
    }
  };

  const searchMissing = async () => {
    if (!isConnected()) return toast('Not available with sample data. Run the Issuarr backend to use this.', 'error');
    setSearching(true);
    toast(`Searching for ${totals.missing} missing issues…`, 'info');
    try {
      const cmd = await runCommand('MissingSearch');
      toast(cmd.message ?? 'Search finished');
    } catch (e) {
      toast(e instanceof Error ? e.message : 'Search failed', 'error');
    } finally {
      setSearching(false);
    }
  };

  const toggleMonitored = (t: Title) => {
    t.monitored = !t.monitored;
    notifyLibrary();
    if (isConnected()) {
      api
        .updateTitle(t, { monitored: t.monitored })
        .then(() => api.loadTitle(t.id))
        .then(notifyLibrary)
        .catch(() => {
          t.monitored = !t.monitored;
          notifyLibrary();
          toast('Could not save', 'error');
        });
    }
  };

  const totals = titles.reduce(
    (acc, t) => {
      const s = stats(t);
      acc.have += s.have;
      acc.missing += s.missing;
      return acc;
    },
    { have: 0, missing: 0 },
  );

  return (
    <>
      <Toolbar>
        {canManage() && (
          <>
            <Tool icon={RefreshCw} label="Update All" onClick={refresh} spin={refreshing} />
            <Tool icon={SearchIcon} label="Search Missing" spin={searching} onClick={searchMissing} />
            <Tool icon={Plus} label="Add New" onClick={() => navigate('/add')} />
          </>
        )}
        <Grow />
        <div className="segmented" style={{ marginRight: 8 }}>
          {(['all', 'comic', 'magazine', 'book'] as const).map((k) => (
            <button key={k} className={kind === k ? 'on' : ''} onClick={() => setKind(k)}>
              {k === 'all' ? 'All' : kindPlural[k]}
            </button>
          ))}
        </div>
        <Sep />
        <Tool icon={LayoutGrid} label="Posters" on={view === 'posters'} onClick={() => setView('posters')} />
        <Tool icon={Rows3} label="Overview" on={view === 'overview'} onClick={() => setView('overview')} />
        <Tool icon={List} label="Table" on={view === 'table'} onClick={() => setView('table')} />
        <Sep />
        <Tool
          icon={sortDir === 'asc' ? ArrowUp : ArrowDown}
          label={`Sort: ${sortLabel[sort]}`}
          onClick={() => setSort(sorts[(sorts.indexOf(sort) + 1) % sorts.length])}
        />
        <button className="icon-btn" style={{ width: 30, height: 30 }} title={`Direction: ${sortDir === 'asc' ? 'Ascending' : 'Descending'}`} aria-label="Toggle sort direction" onClick={toggleSortDir}>
          {sortDir === 'asc' ? <ArrowUp size={15} /> : <ArrowDown size={15} />}
        </button>
        <div className="rel-wrap" ref={filterRef}>
          <Tool icon={Filter} label={filter === 'all' ? 'Filter' : (filters.find((f) => f.id === filter)?.label ?? 'Filter')} on={filter !== 'all'} onClick={() => setFilterOpen((o) => !o)} />
          {filterOpen && (
            <div className="menu">
              {filters.map((f) => (
                <button
                  key={f.id}
                  className={filter === f.id ? 'on' : ''}
                  onClick={() => {
                    setFilter(f.id);
                    setFilterOpen(false);
                  }}
                >
                  {f.label}
                </button>
              ))}
            </div>
          )}
        </div>
      </Toolbar>

      <div className="page">
        <h1 className="page-title">
          Library
          <small>
            {list.length} titles · {totals.have} issues on disk · {totals.missing} missing
          </small>
          <div className="lib-controls">
            <div className="lib-filter-wrap">
              <input
                className="input lib-filter-input"
                placeholder="Filter titles…"
                value={query}
                onChange={(e) => setQuery(e.target.value)}
                aria-label="Filter library titles"
              />
              {query && (
                <button className="lib-filter-clear" onClick={() => setQuery('')} aria-label="Clear filter">
                  <X size={14} />
                </button>
              )}
            </div>
            {view === 'posters' && (
              <input
                type="range"
                min={130}
                max={240}
                value={posterSize}
                onChange={(e) => setPosterSize(+e.target.value)}
                style={{ accentColor: 'var(--accent)' }}
                aria-label="Poster size"
              />
            )}
          </div>
        </h1>

        {list.length === 0 && (
          <div className="card empty">
            <div>
              <div style={{ fontWeight: 600, color: 'var(--text)', fontSize: 16 }}>{titles.length === 0 ? 'Your library is empty' : 'Nothing matches this filter'}</div>
              {titles.length > 0 && (filter !== 'all' || query || kind !== 'all') && (
                <button
                  className="btn sm"
                  style={{ marginTop: 12 }}
                  onClick={() => {
                    setFilter('all');
                    setQuery('');
                    setKind('all');
                  }}
                >
                  Clear filters
                </button>
              )}
              {titles.length === 0 && (
                <>
                  <p>Add a comic series or magazine to start tracking issues, or import a collection you already have.</p>
                  <div
                    style={{
                      display: 'flex',
                      gap: 10,
                      justifyContent: 'center',
                    }}
                  >
                    <button className="btn primary" onClick={() => navigate('/add')}>
                      <Plus size={16} /> Add New
                    </button>
                    <button className="btn" onClick={() => navigate('/import')}>
                      Library Import
                    </button>
                  </div>
                </>
              )}
            </div>
          </div>
        )}

        {view === 'posters' && (
          <div className="poster-grid" style={{ ['--poster-w' as string]: `${posterSize}px` }}>
            {list.map((t) => {
              const s = stats(t);
              return (
                <Link to={`/title/${t.slug}`} key={t.id} className="poster">
                  <div className="cover-wrap">
                    <Cover title={t} />
                    <div className="badges">
                      <span className="pill glass">{kindLabel[t.kind]}</span>
                      {t.status === 'ended' && <span className="pill glass">Ended</span>}
                    </div>
                  </div>
                  <ProgressBar have={s.have} total={s.total} title={t} />
                  <div className="meta">
                    <div className="name">{t.name}</div>
                    <div className="sub">
                      <span>
                        {s.have}/{s.total}
                      </span>
                      <span>{s.next ? `Next ${fmtDate(s.next.releaseDate)}` : t.publisher}</span>
                    </div>
                  </div>
                </Link>
              );
            })}
          </div>
        )}

        {view === 'overview' && (
          <div className="overview-list">
            {list.map((t) => {
              const s = stats(t);
              return (
                <Link to={`/title/${t.slug}`} key={t.id} className="card overview-row">
                  <div style={{ borderRadius: 6, overflow: 'hidden' }}>
                    <Cover title={t} size="sm" />
                  </div>
                  <div style={{ minWidth: 0 }}>
                    <h3>{t.name}</h3>
                    <div className="row-meta">
                      <span className="pill">{kindLabel[t.kind]}</span>
                      <span className="pill">{t.publisher}</span>
                      <span className="pill">{t.frequency}</span>
                      {t.status === 'ended' ? <span className="pill info">Ended</span> : <span className="pill ok">Continuing</span>}
                      {s.missing > 0 && <span className="pill danger">{s.missing} missing</span>}
                    </div>
                    <p>{t.overview}</p>
                    <div style={{ maxWidth: 360 }}>
                      <ProgressBar have={s.have} total={s.total} title={t} large />
                    </div>
                  </div>
                </Link>
              );
            })}
          </div>
        )}

        {view === 'table' && (
          <div className="card table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th style={{ width: 40 }} />
                  <th>Title</th>
                  <th>Type</th>
                  <th>Publisher</th>
                  <th>Frequency</th>
                  <th>Next Issue</th>
                  <th>Profile</th>
                  <th>Size</th>
                  <th style={{ width: 160 }}>Issues</th>
                </tr>
              </thead>
              <tbody>
                {list.map((t) => {
                  const s = stats(t);
                  return (
                    <tr key={t.id}>
                      <td>
                        <MonitorToggle on={t.monitored} onClick={() => toggleMonitored(t)} />
                      </td>
                      <td>
                        <Link className="link" to={`/title/${t.slug}`}>
                          {t.name}
                        </Link>
                      </td>
                      <td className="muted">{kindLabel[t.kind]}</td>
                      <td className="muted">{t.publisher}</td>
                      <td className="muted">{t.frequency}</td>
                      <td className="num">{fmtDate(s.next?.releaseDate)}</td>
                      <td>
                        <span className="pill">{t.qualityProfile}</span>
                      </td>
                      <td className="num muted">{s.size}</td>
                      <td>
                        <ProgressBar have={s.have} total={s.total} title={t} large />
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </>
  );
}
