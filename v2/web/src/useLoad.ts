import { useEffect, useState } from 'react';
import { ApiError, get } from './api';

export function useLoad<T>(url: string | undefined, revision = 0, keepOnRefresh = false) {
  const [result, setResult] = useState<{ url: string; data: T }>();
  const [error, setError] = useState('');
  const [status, setStatus] = useState<number>();
  useEffect(() => {
    let active = true;
    if (!keepOnRefresh) setResult(undefined);
    setError('');
    setStatus(undefined);
    if (url) get<T>(url).then(x => { if (active) setResult({url, data: x}); })
      .catch(x => {
        if (!active) return;
        setResult(undefined);
        setError(x instanceof Error ? x.message : 'Die Anfrage konnte nicht verarbeitet werden.');
        setStatus(x instanceof ApiError ? x.status : undefined);
      });
    return () => { active = false; };
  }, [url, revision, keepOnRefresh]);
  return { data: result?.url === url ? result?.data : undefined, error, status };
}
