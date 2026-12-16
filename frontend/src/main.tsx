import { BookOpen, Loader2 } from 'lucide-react';
import { lazy, StrictMode, Suspense, type ReactNode } from 'react';
import { createRoot } from 'react-dom/client';
import { BrowserRouter, Link, Navigate, Route, Routes } from 'react-router-dom';
import { ErrorBoundary } from './components/ErrorBoundary';
import { Layout } from './components/Layout';
import { ToastProvider } from './components/Toast';
import { bootstrap, canManage, serverInfo } from './data/api';
import Home from './pages/Home';
import Library from './pages/Library';
import TitleDetail from './pages/TitleDetail';
import './styles.css';

// Lazy-load secondary and heavy routes so initial load stays fast.
const Reader = lazy(() => import('./pages/Reader'));
const Account = lazy(() => import('./pages/Account'));
const Activity = lazy(() => import('./pages/Activity'));
const AddNew = lazy(() => import('./pages/AddNew'));
const Calendar = lazy(() => import('./pages/Calendar'));
const LibraryImport = lazy(() => import('./pages/LibraryImport'));
const Settings = lazy(() => import('./pages/Settings'));
const System = lazy(() => import('./pages/System'));
const Wanted = lazy(() => import('./pages/Wanted'));

try {
  document.documentElement.dataset.theme = localStorage.getItem('issuarr-theme') || 'dark';
} catch {
  document.documentElement.dataset.theme = 'dark';
}

await bootstrap();

function PageFallback() {
  return (
    <div className="page">
      <div className="card empty">
        <Loader2 className="spin-icon" />
      </div>
    </div>
  );
}

function NotFound() {
  return (
    <div className="page">
      <div className="card empty">
        <div>
          <BookOpen size={40} />
          <div style={{ fontWeight: 600, color: 'var(--text)', fontSize: 16 }}>Page not found</div>
          <p className="muted">That link doesn't match anything in Issuarr.</p>
          <Link className="btn primary" to="/">
            Back to Home
          </Link>
        </div>
      </div>
    </div>
  );
}

const lazyPage = (node: ReactNode) => <Suspense fallback={<PageFallback />}>{node}</Suspense>;

/** Pages only admins use; readers are sent Home. */
const admin = (page: ReactNode) => (canManage() ? lazyPage(page) : <Navigate to="/" replace />);

const basename = serverInfo()?.urlBase || undefined;

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <ErrorBoundary>
      <BrowserRouter basename={basename}>
        <ToastProvider>
          <Routes>
            <Route
              path="read/:issueId"
              element={
                <Suspense fallback={null}>
                  <Reader />
                </Suspense>
              }
            />
            <Route element={<Layout />}>
              <Route index element={<Home />} />
              <Route path="library" element={<Library />} />
              <Route path="add" element={admin(<AddNew />)} />
              <Route path="import" element={admin(<LibraryImport />)} />
              <Route path="title/:slug" element={<TitleDetail />} />
              <Route path="calendar" element={lazyPage(<Calendar />)} />
              <Route path="activity/*" element={admin(<Activity />)} />
              <Route path="wanted/*" element={admin(<Wanted />)} />
              <Route path="settings" element={admin(<Settings />)} />
              <Route path="settings/:section" element={admin(<Settings />)} />
              <Route path="system" element={admin(<System />)} />
              <Route path="account" element={lazyPage(<Account />)} />
              <Route path="*" element={<NotFound />} />
            </Route>
          </Routes>
        </ToastProvider>
      </BrowserRouter>
    </ErrorBoundary>
  </StrictMode>,
);
