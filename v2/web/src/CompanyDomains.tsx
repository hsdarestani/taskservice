import { useState } from 'react';
import type { FormEvent } from 'react';
import { send } from './api';
import { useOwnerLocale } from './ownerLocale';
import { useLoad } from './useLoad';

type Claim = { hostname: string; revision: number; expiresAt: string; verifiedAt?: string; retiredAt?: string };
type Proof = { domain: Claim; txtName: string; txtValue: string | null };
type Action = 'reserve' | 'renew' | 'verify' | 'retire';

export function CompanyDomains({ companyPath, token, allowChanges }: { companyPath: string; token: string; allowChanges: boolean }) {
  const {t} = useOwnerLocale();
  const endpoint = companyPath + '/domains';
  const [revision, refresh] = useState(0);
  const [cursor, setCursor] = useState('');
  const [proof, setProof] = useState<Proof>();
  const [feedback, setFeedback] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const domains = useLoad<{ available: boolean; items?: Claim[]; nextCursor?: string }>(
    endpoint + (cursor ? '?after=' + encodeURIComponent(cursor) : ''), revision);
  if (!domains.data?.available && !domains.error) return null;

  async function change(action: Action, hostname: string, version: number) {
    if (busy) return false;
    if (action === 'retire' && !window.confirm(t('Diese Domain für das Kundenportal sperren?'))) return false;
    setError(''); setFeedback(''); setBusy(true);
    try {
      const result = await send<Proof>(endpoint, {action, hostname}, token, crypto.randomUUID(), version);
      if (result.txtValue) setProof(result);
      if (action === 'verify' || action === 'retire') {
        setProof(current => current?.domain.hostname === hostname ? undefined : current);
        setFeedback(t(action === 'verify' ? 'DNS-Inhaberschaft bestätigt.' : 'Domain gesperrt. Die ursprüngliche Portaladresse bleibt verfügbar.'));
      }
      refresh(value => value + 1);
      return true;
    } catch (issue) {setError(t((issue as Error).message)); return false;}
    finally {setBusy(false);}
  }

  async function reserve(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = event.currentTarget;
    if (await change('reserve', String(new FormData(form).get('hostname') ?? '').trim(), 0)) form.reset();
  }

  return <section className="company-domains" aria-label={t('Eigene Portal-Domains')}>
    <h3>{t('Eigene Portal-Domains')}</h3>
    <p className="muted">{t('DNS-Nachweise vorbereiten und prüfen. TLS und die Weiterleitung werden am freigegebenen Edge verwaltet.')}</p>
    {feedback && <p role="status">{feedback}</p>}
    {(error || domains.error) && <p role="alert" className="notice">{error || domains.error}</p>}
    {allowChanges && <form onSubmit={reserve}>
      <label>{t('Domainname')}<input name="hostname" required maxLength={227} spellCheck={false} autoComplete="off"/></label>
      <button className="primary" disabled={busy}>{t('Domain reservieren')}</button>
    </form>}
    {proof?.txtValue && <div className="domain-proof" role="status">
      <p>{t('Veröffentlichen Sie diesen TXT-Eintrag, bevor Sie die DNS-Prüfung starten.')}</p>
      <dl><dt>{t('DNS-Name')}</dt><dd><code>{proof.txtName}</code></dd>
        <dt>{t('TXT-Wert')}</dt><dd><code>{proof.txtValue}</code></dd></dl>
    </div>}
    {domains.data?.items?.length === 0 && <p>{t('Keine eigenen Domains reserviert.')}</p>}
    {!!domains.data?.items?.length && <ul className="rows domain-claims">{domains.data.items.map(item =>
      <li key={item.hostname}><div><strong>{item.hostname}</strong><small>{t(item.retiredAt ? 'Gesperrt' : item.verifiedAt ? 'DNS bestätigt' : 'DNS-Nachweis offen')}</small></div>
        {!item.retiredAt && <div className="actions">
          {allowChanges && !item.verifiedAt && <button type="button" disabled={busy} onClick={() => void change('renew', item.hostname, item.revision)}>{t('Neuen DNS-Nachweis erstellen')}</button>}
          {allowChanges && <button type="button" disabled={busy} onClick={() => void change('verify', item.hostname, item.revision)}>{t('DNS prüfen')}</button>}
          <button type="button" disabled={busy} onClick={() => void change('retire', item.hostname, item.revision)}>{t('Domain sperren')}</button>
        </div>}</li>)}</ul>}
    {domains.data?.nextCursor && <button type="button" onClick={() => setCursor(domains.data!.nextCursor!)}>{t('Weitere Domains')}</button>}
    {cursor && <button type="button" onClick={() => setCursor('')}>{t('Zur ersten Seite')}</button>}
  </section>;
}
