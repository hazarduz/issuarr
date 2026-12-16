import { AlertTriangle, Home, RotateCw } from 'lucide-react';
import { Component, type ErrorInfo, type ReactNode } from 'react';

interface State {
  error: Error | null;
}

export class ErrorBoundary extends Component<{ children: ReactNode }, State> {
  state: State = { error: null };

  static getDerivedStateFromError(error: Error): State {
    return { error };
  }

  componentDidCatch(error: Error, info: ErrorInfo) {
    console.error('Issuarr UI error:', error, info.componentStack);
  }

  render() {
    if (!this.state.error) return this.props.children;
    return (
      <div className="page" style={{ maxWidth: 620, margin: '48px auto' }}>
        <div className="card card-body" style={{ textAlign: 'center', padding: 32 }}>
          <AlertTriangle size={40} color="var(--danger)" style={{ marginBottom: 12 }} />
          <h2 style={{ margin: '0 0 8px' }}>Something went wrong</h2>
          <p className="muted" style={{ margin: '0 0 18px' }}>
            The page ran into an unexpected error. Your library and settings are safe.
          </p>
          <pre
            className="mono"
            style={{
              textAlign: 'left',
              fontSize: 12,
              padding: 12,
              borderRadius: 8,
              background: 'var(--surface-2)',
              border: '1px solid var(--border)',
              overflow: 'auto',
              maxHeight: 160,
              marginBottom: 20,
            }}
          >
            {this.state.error.message}
          </pre>
          <div style={{ display: 'flex', gap: 10, justifyContent: 'center' }}>
            <button className="btn primary" onClick={() => window.location.reload()}>
              <RotateCw size={15} /> Reload
            </button>
            <button
              className="btn"
              onClick={() => {
                this.setState({ error: null });
                window.location.href = document.querySelector('base')?.getAttribute('href') ?? '/';
              }}
            >
              <Home size={15} /> Go Home
            </button>
          </div>
        </div>
      </div>
    );
  }
}
