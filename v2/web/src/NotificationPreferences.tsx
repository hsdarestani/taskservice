import { useState } from 'react';
import { send } from './api';
import { useOwnerLocale } from './ownerLocale';
import { useLoad } from './useLoad';
import { PushPreferences } from './PushPreferences';

type Preference = { documentEmail: boolean };

export function NotificationPreferences({ api, token, push }: { api: string; token: string; push: boolean }) {
  const {t} = useOwnerLocale();
  const url = api + '/notification-preferences';
  const [revision, setRevision] = useState(0);
  const response = useLoad<Preference>(url, revision);
  const [stored, setStored] = useState<boolean>();
  const [saved, setSaved] = useState(false);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  async function save(documentEmail: boolean) {
    setBusy(true);
    setError('');
    setSaved(false);
    try {
      const updated = await send<Preference>(url, {documentEmail}, token);
      setStored(updated.documentEmail);
      setSaved(true);
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : t('Die Anfrage konnte nicht verarbeitet werden.'));
    } finally {
      setBusy(false);
    }
  }

  return <section className="panel" aria-labelledby="notification-preferences">
    <h2 id="notification-preferences">{t('Benachrichtigungen')}</h2>
    <p>{t('Optionaler E-Mail-Hinweis, wenn ein neues Dokument im Kundenkonto verfügbar ist.')}</p>
    {(response.error || error) && <p role="alert" className="notice">{response.error || error}</p>}
    {!response.data && !response.error && <p role="status">{t('Wird geladen …')}</p>}
    {response.error && <button className="text-button" onClick={() => setRevision(value => value + 1)}>{t('Aktualisieren')}</button>}
    {response.data && <label className="notification-email-choice">
      <input type="checkbox" checked={stored ?? response.data.documentEmail} disabled={busy}
        onChange={event => void save(event.currentTarget.checked)}/>
      {t('E-Mail für neue Dokumente')}
    </label>}
    {saved && <p role="status">{t('Benachrichtigungseinstellung gespeichert.')}</p>}
    {push && <PushPreferences api={api} token={token}/>}
  </section>;
}
