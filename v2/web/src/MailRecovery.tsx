import { useState } from 'react';
import { send } from './api';
import { useLocale } from './locale';
import { useOwnerLocale } from './ownerLocale';
import { useLoad } from './useLoad';

type DeliveryFailure = { id: string; kind: 'mail' | 'mail_document'; attempts: number; deadAt: string; mayRetry: boolean };

export function MailRecovery({ api, token }: { api: string; token: string }) {
  const {t} = useOwnerLocale();
  const lang = useLocale();
  const endpoint = api + '/mail-recovery';
  const [revision, refresh] = useState(0);
  const [cursor, setCursor] = useState('');
  const [busy, setBusy] = useState(false);
  const [feedback, setFeedback] = useState('');
  const [error, setError] = useState('');
  const results = useLoad<{ items: DeliveryFailure[]; nextCursor?: string; replayEnabled: boolean }>(
    endpoint + (cursor ? '?cursor=' + encodeURIComponent(cursor) : ''), revision);
  const date = new Intl.DateTimeFormat(lang === 'en' ? 'en-GB' : 'de-DE', {
    dateStyle: 'medium', timeStyle: 'short', timeZone: 'Europe/Berlin',
  });

  async function resolve(item: DeliveryFailure, action: 'retry' | 'acknowledge') {
    if (busy) return;
    if (!window.confirm(t(action === 'retry' ? 'Diesen Dokumenthinweis erneut zur Zustellung vormerken?' :
      'Diesen Zustellfehler als bearbeitet markieren?'))) return;
    setBusy(true); setFeedback(''); setError('');
    try {
      await send(`${endpoint}/${item.id}/commands`, {action, deadAt: item.deadAt}, token, crypto.randomUUID());
      setFeedback(t(action === 'retry' ? 'Dokumenthinweis erneut vorgemerkt.' : 'Zustellfehler als bearbeitet markiert.'));
      refresh(value => value + 1);
    } catch (cause) { setError(t((cause as Error).message)); }
    finally { setBusy(false); }
  }

  return <section className="panel" aria-labelledby="mail-recovery-heading">
    <div className="section-line"><h2 id="mail-recovery-heading">{t('Fehlgeschlagene E-Mail-Zustellungen')}</h2>
      <button type="button" disabled={busy} onClick={() => refresh(value => value + 1)}>{t('Aktualisieren')}</button></div>
    {feedback && <p role="status">{feedback}</p>}
    {(results.error || error) && <p role="alert" className="notice">{error || results.error}</p>}
    {!results.data && !results.error && <p role="status">{t('Zustellfehler werden geladen …')}</p>}
    {results.data && <>
      {!results.data.replayEnabled && <p className="muted">{t('Die manuelle E-Mail-Zustellung ist in dieser Umgebung gesperrt.')}</p>}
      {results.data.items.length === 0 && <p>{t('Keine offenen Zustellfehler.')}</p>}
      {results.data.items.length > 0 && <ul className="rows mail-recovery-list">{results.data.items.map(item => <li key={item.id}>
        <div><strong>{t(item.kind === 'mail_document' ? 'Dokumenthinweis' : 'Servicenachricht')}</strong>
          <small>{date.format(new Date(item.deadAt))} · {t('{count} Zustellversuche',{count:item.attempts})}</small>
          <small>{item.id}</small></div>
        <div className="actions">
          {item.mayRetry && <button type="button" disabled={busy} onClick={() => void resolve(item, 'retry')}>{t('Erneut versuchen')}</button>}
          <button type="button" disabled={busy} onClick={() => void resolve(item, 'acknowledge')}>{t('Als bearbeitet markieren')}</button>
        </div>
      </li>)}</ul>}
      {results.data.nextCursor && <button type="button" onClick={() => setCursor(results.data!.nextCursor!)}>{t('Weitere Zustellfehler')}</button>}
      {cursor && <button type="button" onClick={() => setCursor('')}>{t('Zur ersten Seite')}</button>}
    </>}
  </section>;
}
