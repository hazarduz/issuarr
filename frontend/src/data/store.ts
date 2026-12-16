import { useEffect, useSyncExternalStore } from 'react';
import { api, isConnected, reloadTitles, serverInfo, type Command } from './api';

/**
 * External store using React 19's useSyncExternalStore for tear-free updates
 * whenever the in-memory library changes.
 */
const listeners = new Set<() => void>();
let version = 0;
let inflightRefresh: Promise<void> | null = null;

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

function getSnapshot() {
  return version;
}

export function notifyLibrary() {
  version++;
  listeners.forEach((l) => l());
}

export function useLibraryVersion() {
  return useSyncExternalStore(subscribe, getSnapshot, getSnapshot);
}

/** Deduplicated library reload so concurrent command completions coalesce into one fetch. */
export async function refreshLibrary() {
  if (!isConnected()) return;
  if (!inflightRefresh) {
    inflightRefresh = reloadTitles()
      .then(() => {
        notifyLibrary();
      })
      .finally(() => {
        inflightRefresh = null;
      });
  }
  return inflightRefresh;
}

/** Keeps the browser tab title synchronized with the active page and instance name. */
export function useDocumentTitle(page?: string) {
  useEffect(() => {
    const app = serverInfo()?.instanceName || 'Issuarr';
    document.title = page ? `${page} · ${app}` : app;
  }, [page]);
}

/**
 * Starts a background command and resolves when it finishes, then reloads the
 * library so the result (new issues, grabbed downloads, renamed files) shows up.
 */
export async function runCommand(name: string, titleId?: number | string, issueIds?: number[]): Promise<Command> {
  let cmd = await api.command(name, titleId, issueIds);
  const started = Date.now();
  while (cmd.status === 'queued' || cmd.status === 'started') {
    await new Promise((r) => setTimeout(r, 1000));
    cmd = await api.getCommand(cmd.id);
    if (Date.now() - started > 10 * 60 * 1000) break;
  }
  await refreshLibrary().catch(() => {});
  if (cmd.status === 'failed') throw new Error(cmd.message ?? `${name} failed`);
  return cmd;
}
