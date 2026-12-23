import { useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { photoBody, send, sessionUrl } from './api';
import { useOwnerLocale } from './ownerLocale';
import { useLoad } from './useLoad';

type PhotoList = {
  items: { id: string; number: number; scanStatus: 'pending' | 'clean' | 'quarantined' | 'failed' }[];
  canUpload: boolean;
};

const types = ['image/jpeg', 'image/png', 'image/webp'];
const invalidFile = 'Wähle ein PNG-, JPEG- oder WebP-Foto mit höchstens 350 kB.';

export function WorkPhotos({ requestUrl, token }: { requestUrl: string; token: string }) {
  const {t} = useOwnerLocale();
  const [revision, setRevision] = useState(0);
  const [file, setFile] = useState<File>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [saved, setSaved] = useState(false);
  const retryKey = useRef(crypto.randomUUID());
  const input = useRef<HTMLInputElement>(null);
  const url = requestUrl + '/work-photos';
  const storage = useLoad<PhotoList>(url, revision);
  const refresh = () => setRevision(value => value + 1);
  async function upload(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!file || busy) return;
    setBusy(true); setError(''); setSaved(false);
    try {
      await send(url, await photoBody(file), token, retryKey.current);
      setFile(undefined);
      if (input.current) input.current.value = '';
      setSaved(true);
      refresh();
    } catch (issue) {setError(t((issue as Error).message));}
    finally {setBusy(false);}
  }
  return <section className="ticket-surface" aria-labelledby="work-photo-title">
    <div className="section-line">
      <h2 id="work-photo-title">{t('Interne Einsatzfotos')}</h2>
      <button type="button" onClick={refresh}>{t('Aktualisieren')}</button>
    </div>
    <p>{t('Diese Einsatzfotos sind für das zuständige Team sichtbar.')}</p>
    {storage.error && <p className="notice" role="alert">{storage.error}</p>}
    {!storage.data && !storage.error && <p role="status">{t('Einsatzfotos werden geladen …')}</p>}
    {storage.data && !storage.data.items.length && <p>{t('Keine Einsatzfotos vorhanden.')}</p>}
    {!!storage.data?.items.length && <ul className="ticket-attachment-list">{storage.data.items.map(photo =>
      <li key={photo.id}>{photo.scanStatus === 'clean'
        ? <a className="ticket-attachment" href={sessionUrl(requestUrl + '/photos/' + photo.id)}>
            {t('Einsatzfoto {count} herunterladen',{count:photo.number})}
          </a>
        : <span>{t('Einsatzfoto')} {photo.number} · {t(photo.scanStatus === 'pending' ? 'Wird geprüft' : 'Nicht verfügbar')}</span>}</li>)}</ul>}
    {storage.data?.canUpload && <form onSubmit={upload}>
      <label>{t('Einsatzfoto')}<input type="file" accept={types.join(',')} ref={input} disabled={busy} onChange={event => {
        const chosen = event.currentTarget.files?.[0];
        setError(''); setSaved(false);
        if (chosen && (!types.includes(chosen.type) || chosen.size < 1 || chosen.size > 350000)) {
          setFile(undefined);
          event.currentTarget.value = '';
          setError(t(invalidFile));
          return;
        }
        setFile(chosen);
        retryKey.current = crypto.randomUUID();
      }}/></label>
      <button className="primary" type="submit" disabled={!file || busy}>{t('Einsatzfoto hinzufügen')}</button>
    </form>}
    {error && <p className="notice" role="alert">{error}</p>}
    {saved && <p role="status">{t('Einsatzfoto zur Prüfung hochgeladen.')}</p>}
  </section>;
}
