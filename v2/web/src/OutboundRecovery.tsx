import { useState } from 'react';
import { send } from './api';
import { useLocale } from './locale';
import { useOwnerLocale } from './ownerLocale';
import { useLoad } from './useLoad';

type FailedWebhook = { id: string; attempts: number; deadAt: string; mayRetry: boolean };

export function OutboundRecovery({ endpoint, token, deliveryHeld, onResolved }: {
  endpoint: string; token: string; deliveryHeld: boolean; onResolved: () => void;
}) {
  const {t} = useOwnerLocale();
  const lang = useLocale();
  const [cursor, setCursor] = useState('');
  const [revision, refresh] = useState(0);
  const [busy, setBusy] = useState(false);
  const [feedback, setFeedback] = useState('');
  const [error, setError] = useState('');
  const failures = useLoad<{ items: FailedWebhook[]; nextCursor: string | null; replayEnabled: boolean }>(
    endpoint + (cursor ? '?cursor=' + encodeURIComponent(cursor) : ''), revision);
  const date = new Intl.DateTimeFormat(lang === 'en' ? 'en-GB' : 'de-DE', {
    dateStyle: 'medium', timeStyle: 'short', timeZone: 'Europe/Berlin',
  });

  async function resolve(item: FailedWebhook, action: 'retry' | 'acknowledge') {
    if (busy || !window.confirm(t(action === 'retry' ? 'Dieses Webhook-Ereignis erneut zur Zustellung vormerken?' :
      'Diesen Zustellfehler als bearbeitet markieren?'))) return;
    setBusy(true); setFeedback(''); setError('');
    try {
      await send(`${endpoint}/${item.id}/commands`, {action, deadAt: item.deadAt}, token);
      setFeedback(t(action === 'retry' ? 'Webhook-Ereignis erneut vorgemerkt.' : 'Zustellfehler als bearbeitet markiert.'));
      setCursor('');
      refresh(value => value + 1);
      onResolved();
    } catch (cause) { setError((cause as Error).message); }
    finally { setBusy(false); }
  }

  return <section aria-labelledby="outbound-recovery-heading">
    <h3 id="outbound-recovery-heading">{t('Fehlgeschlagene Webhook-Zustellungen')}</h3>
    {feedback && <p role="status">{feedback}</p>}
    {(error || failures.error) && <p role="alert" className="notice">{error || failures.error}</p>}
    {!failures.data && !failures.error && <p role="status">{t('Zustellfehler werden geladen …')}</p>}
    {failures.data?.items.length === 0 && <p>{t('Keine offenen Zustellfehler.')}</p>}
    {!!failures.data?.items.length && <>
      {!deliveryHeld && !failures.data.replayEnabled && <p className="muted">{t('Die manuelle Webhook-Zustellung ist in dieser Umgebung gesperrt.')}</p>}
      <ul className="rows mail-recovery-list">{failures.data.items.map(item => <li key={item.id}>
        <div><small>{date.format(new Date(item.deadAt))} · {t('{count} Zustellversuche',{count:item.attempts})}</small>
          <small>{item.id}</small></div>
        <div className="actions">
          {item.mayRetry && <button type="button" disabled={busy} onClick={() => void resolve(item, 'retry')}>{t('Erneut versuchen')}</button>}
          <button type="button" disabled={busy} onClick={() => void resolve(item, 'acknowledge')}>{t('Als bearbeitet markieren')}</button>
        </div>
      </li>)}</ul>
    </>}
    {failures.data?.nextCursor && <button type="button" onClick={() => setCursor(failures.data!.nextCursor!)}>{t('Weitere Zustellfehler')}</button>}
    {cursor && <button type="button" onClick={() => setCursor('')}>{t('Zur ersten Seite')}</button>}
  </section>;
}
