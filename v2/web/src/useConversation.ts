import { HubConnectionBuilder, HubConnectionState, HttpTransportType, LogLevel } from '@microsoft/signalr';
import { useEffect, useRef, useState } from 'react';
import { ApiError, get, sessionUrl } from './api';
import type { Message } from './api';

type MessagePage = { items: Message[]; next: number | null };

export function useConversation(tenant: string | undefined, channel: string, requestId: string | undefined, url: string) {
  const [items, setItems] = useState<Message[]>();
  const [error, setError] = useState('');
  const [older, setOlder] = useState(false);
  const [loadingOlder, setLoadingOlder] = useState(false);
  const [live, setLive] = useState(false);
  const actions = useRef({ refresh() {}, loadOlder() {} });

  useEffect(() => {
    if (!tenant) return;
    const lifetime = new AbortController();
    const {signal} = lifetime;
    const hub = new HubConnectionBuilder()
      .withUrl(sessionUrl('/hubs/conversations'), { skipNegotiation: true, transport: HttpTransportType.WebSockets })
      .configureLogging(LogLevel.None)
      .withAutomaticReconnect()
      .build();
    const separator = url.includes('?') ? '&' : '?';
    const read = (cursor: string) => get<MessagePage>(url + separator + cursor, signal);
    let newest: number | undefined;
    let before: number | null = null;
    let syncing = false;
    let refreshRequested = false;
    let readingOlder = false;
    let watching = false;
    let denied = false;
    setItems(undefined);
    setError('');
    setOlder(false);
    setLoadingOlder(false);
    setLive(false);

    function showError(cause: unknown) {
      if (signal.aborted) return;
      if (cause instanceof ApiError && [401, 403, 404].includes(cause.status)) {
        denied = true;
        setItems(undefined);
        setOlder(false);
        void hub.stop();
      }
      setError(cause instanceof ApiError ? cause.message : 'Die Anfrage konnte nicht verarbeitet werden.');
    }

    async function refresh() {
      if (signal.aborted || denied) return;
      refreshRequested = true;
      if (syncing) return;
      syncing = true;
      try {
        while (refreshRequested && !signal.aborted && !denied) {
          refreshRequested = false;
          const first = newest === undefined;
          const page = await read(first ? 'recent=true' : 'after=' + newest);
          if (signal.aborted || denied) return;
          if (first) {
            before = page.next;
            setOlder(before !== null);
            newest = page.items.at(-1)?.sequence ?? 0;
            setItems(page.items);
          } else if (page.items.length) {
            newest = page.items.at(-1)!.sequence;
            setItems(current => [...(current ?? []), ...page.items]);
            refreshRequested ||= page.next !== null;
          }
          setError('');
        }
      } catch (cause) {
        showError(cause);
      } finally {
        syncing = false;
      }
    }

    async function loadOlder() {
      if (before === null || readingOlder || denied || signal.aborted) return;
      readingOlder = true;
      setLoadingOlder(true);
      try {
        const page = await read('before=' + before);
        if (signal.aborted || denied) return;
        before = page.next;
        setOlder(before !== null);
        setItems(current => [...page.items, ...(current ?? [])]);
        setError('');
      } catch (cause) {
        showError(cause);
      } finally {
        readingOlder = false;
        if (!signal.aborted) setLoadingOlder(false);
      }
    }

    function disconnected() {
      watching = false;
      if (!signal.aborted) setLive(false);
    }

    function watch() {
      if (signal.aborted || denied || watching) return;
      watching = true;
      setLive(true);
      hub.stream<number>('Watch', tenant, channel, requestId ?? null, newest ?? 0).subscribe({
        next: () => { void refresh(); },
        error: disconnected,
        complete: disconnected,
      });
      void refresh();
    }

    function recover() {
      if (signal.aborted || denied || watching) return;
      void refresh();
      if (hub.state === HubConnectionState.Disconnected)
        void hub.start().then(watch).catch(disconnected);
      else if (hub.state === HubConnectionState.Connected)
        watch();
    }

    actions.current = { refresh: () => void refresh(), loadOlder: () => void loadOlder() };
    hub.onreconnecting(disconnected);
    hub.onreconnected(watch);
    hub.onclose(disconnected);
    window.addEventListener('online', recover);
    const retry = window.setInterval(recover, 8000);
    recover();
    return () => {
      lifetime.abort();
      window.removeEventListener('online', recover);
      window.clearInterval(retry);
      void hub.stop();
    };
  }, [tenant, channel, requestId, url]);

  return { items, error, older, loadingOlder, live, actions };
}
