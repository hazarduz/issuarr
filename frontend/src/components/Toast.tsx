import { CheckCircle2, CircleAlert, Info, X } from 'lucide-react';
import { createContext, useCallback, useContext, useRef, useState, type ReactNode } from 'react';

export type ToastKind = 'success' | 'error' | 'info';

interface ToastItem {
  id: number;
  msg: string;
  kind: ToastKind;
}

const ToastCtx = createContext<(msg: string, kind?: ToastKind) => void>(() => {});

export function ToastProvider({ children }: { children: ReactNode }) {
  const [items, setItems] = useState<ToastItem[]>([]);
  const nextId = useRef(1);
  const timers = useRef(new Map<number, number>());

  const dismiss = useCallback((id: number) => {
    const t = timers.current.get(id);
    if (t != null) {
      window.clearTimeout(t);
      timers.current.delete(id);
    }
    setItems((list) => list.filter((x) => x.id !== id));
  }, []);

  const show = useCallback(
    (msg: string, kind: ToastKind = 'success') => {
      const id = nextId.current++;
      setItems((list) => [...list.slice(-3), { id, msg, kind }]);
      const duration = kind === 'error' ? 6000 : 3000;
      const timer = window.setTimeout(() => dismiss(id), duration);
      timers.current.set(id, timer);
    },
    [dismiss],
  );

  return (
    <ToastCtx.Provider value={show}>
      {children}
      {items.length > 0 && (
        <div className="toast-stack" aria-live="polite">
          {items.map((item) => (
            <div key={item.id} className={`toast ${item.kind}`} role={item.kind === 'error' ? 'alert' : 'status'}>
              {item.kind === 'error' ? (
                <CircleAlert size={18} color="var(--danger)" style={{ flexShrink: 0 }} />
              ) : item.kind === 'info' ? (
                <Info size={18} color="var(--info)" style={{ flexShrink: 0 }} />
              ) : (
                <CheckCircle2 size={18} color="var(--ok)" style={{ flexShrink: 0 }} />
              )}
              <span style={{ flex: 1 }}>{item.msg}</span>
              <button className="toast-close" onClick={() => dismiss(item.id)} aria-label="Dismiss notification">
                <X size={14} />
              </button>
            </div>
          ))}
        </div>
      )}
    </ToastCtx.Provider>
  );
}

export const useToast = () => useContext(ToastCtx);
