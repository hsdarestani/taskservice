import { useState } from 'react';
import type { FormEvent } from 'react';
import { ApiError, send } from './api';
import { useLocale } from './locale';
import { useLoad } from './useLoad';

type ErpCompany = { id: string; externalReference?: string; externalScope?: string; portalName?: string; edition: string; active: boolean; revision: number };
type Installation = {
  id: string; externalReference: string; status: 'unregistered' | 'registered' | 'revoked'; activeCodeExpiresAt?: string;
};
type CompanyDetails = {
  company: ErpCompany; health?: {lastSuccessAt?: string; lastFailureAt?: string}; installations: Installation[]; nextInstallation?: string; nextMapping?: string;
  mappings: { id: string; slug: string; name: string; installationId: string; externalId: string }[];
};
type RegistrationCode = { installationId: string; code: string; expiresAt: string };

export function ErpRegistration({ api, enabled, token, revision, refresh }: {
  api: string; enabled?: boolean; token: string; revision: number; refresh: () => void;
}) {
  const en = useLocale() === 'en';
  const tr = (de: string, english: string) => en ? english : de;
  const path = api + '/erp/companies';
  const [cursor, setCursor] = useState('');
  const [selected, select] = useState('');
  const companies = useLoad<{ items: ErpCompany[]; next?: string }>(enabled ? path + (cursor ? '?after=' + cursor : '') : undefined, revision);
  if (!enabled) return null;
  return <section className="panel" aria-labelledby="erp-registration-title">
    <h2 id="erp-registration-title">{tr('ERP-Registrierung', 'ERP registration')}</h2>
    {companies.error && <p role="alert" className="notice">{companies.error}</p>}
    {companies.data?.items.length === 0 && <p className="muted">{tr('Keine ERP-Unternehmen verfügbar.', 'No ERP companies available.')}</p>}
    {!!companies.data?.items.length && <label>{tr('ERP-Unternehmen', 'ERP company')}
      <select value={selected} onChange={event => select(event.currentTarget.value)}>
        <option value="">{tr('Unternehmen auswählen', 'Select a company')}</option>
        {companies.data.items.map(company => <option key={company.id} value={company.id}>
          {company.portalName || company.externalReference || company.id}{company.externalReference && company.portalName ? ' · ' + company.externalReference : ''}
        </option>)}
      </select>
    </label>}
    <div className="platform-pagination">
      {companies.data?.next && <button onClick={() => { select(''); setCursor(companies.data!.next!); }}>{tr('Weitere Unternehmen', 'More companies')}</button>}
      {cursor && <button onClick={() => { select(''); setCursor(''); }}>{tr('Zur ersten Seite', 'First page')}</button>}
    </div>
    {selected && <ErpCompanyRegistration key={selected} path={path + '/' + selected} token={token} refresh={refresh}/>}
  </section>;
}

function ErpCompanyRegistration({ path, token, refresh }: { path: string; token: string; refresh: () => void }) {
  const en = useLocale() === 'en';
  const tr = (de: string, english: string) => en ? english : de;
  const [updates, setUpdates] = useState(0);
  const [installationCursor, setInstallationCursor] = useState('');
  const [mappingCursor, setMappingCursor] = useState('');
  const params = new URLSearchParams();
  if (installationCursor) params.set('afterInstallation', installationCursor);
  if (mappingCursor) params.set('afterMapping', mappingCursor);
  const { data, error: loadError } = useLoad<CompanyDetails>(path + (params.size ? '?' + params : ''), updates);
  const [issued, setIssued] = useState<RegistrationCode>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [message, setMessage] = useState('');
  const status = { unregistered: tr('Nicht registriert', 'Unregistered'), registered: tr('Registriert', 'Registered'), revoked: tr('Widerrufen', 'Revoked') };
  const time = (value: string) => new Date(value).toLocaleString(en ? 'en-GB' : 'de-DE', { dateStyle: 'medium', timeStyle: 'short' });

  async function change(action: string, body: unknown) {
    setBusy(true);
    setError('');
    setMessage('');
    setIssued(undefined);
    try {
      const result = await send<RegistrationCode | undefined>(path + action, body, token);
      if (action === '/enrollments') setIssued(result);
      setMessage(tr('Änderung gespeichert.', 'Change saved.'));
      setUpdates(value => value + 1);
      if (action === '/state') refresh();
    } catch (reason) {
      setError((reason as Error).message);
      if (reason instanceof ApiError && reason.status === 412) setUpdates(value => value + 1);
    } finally { setBusy(false); }
  }

  function updateState(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!data) return;
    const reason = new FormData(event.currentTarget).get('reason');
    void change('/state', { active: !data.company.active, revision: data.company.revision, reason });
  }

  function enroll(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const installationReference = new FormData(event.currentTarget).get('reference');
    void change('/enrollments', { installationReference, replaceKey: false });
  }

  function revoke(installation: Installation, code: boolean) {
    if (window.confirm(code ? tr('Diesen Registrierungscode widerrufen?', 'Revoke this registration code?') :
      tr('Diese ERP-Installation dauerhaft widerrufen?', 'Permanently revoke this ERP installation?')))
      void change('/installations/' + installation.id + (code ? '/revoke-code' : '/revoke'), {});
  }

  return <div className="feature-settings">
    {(error || loadError) && <p role="alert" className="notice">{error || loadError}</p>}
    {message && <p role="status">{message}</p>}
    {issued && <div className="notice">
      <label>{tr('Einmaliger Registrierungscode', 'One-time registration code')}<input readOnly value={issued.code}/></label>
      <p>{tr('Gültig bis', 'Expires at')} {time(issued.expiresAt)}</p>
      <button onClick={() => setIssued(undefined)}>{tr('Code ausblenden', 'Hide code')}</button>
    </div>}
    {data && <>
      <p><strong>{data.company.active ? tr('Unternehmen aktiv', 'Company active') : tr('Unternehmen gesperrt', 'Company suspended')}</strong></p>
      <dl className="erp-policy-list">
        <div><dt>{tr('Letzter erfolgreicher ERP-Abgleich', 'Last successful ERP sync')}</dt>
          <dd>{data.health?.lastSuccessAt ? time(data.health.lastSuccessAt) : tr('Noch keiner', 'None yet')}</dd></div>
        {data.health?.lastFailureAt && <div><dt>{tr('Letzter ERP-Fehler', 'Last ERP failure')}</dt><dd>{time(data.health.lastFailureAt)}</dd></div>}
      </dl>
      <form className="workspace-filters" onSubmit={updateState} key={data.company.revision}>
        <label>{tr('Begründung', 'Reason')}<input name="reason" required maxLength={500}/></label>
        <button disabled={busy}>{data.company.active ? tr('Unternehmen sperren', 'Suspend company') : tr('Unternehmen aktivieren', 'Activate company')}</button>
      </form>
      {data.company.active && data.company.edition === 'erp' && <form className="workspace-filters" onSubmit={enroll}>
        <label>{tr('ERP-Installationsreferenz', 'ERP installation reference')}<input name="reference" required maxLength={160}/></label>
        <button className="primary" disabled={busy}>{tr('Registrierungscode erstellen', 'Generate registration code')}</button>
      </form>}
      <h3>{tr('ERP-Installationen', 'ERP installations')}</h3>
      {data.installations.length === 0 && <p className="muted">{tr('Keine Installationen.', 'No installations.')}</p>}
      <ul className="rows">{data.installations.map(item => <li key={item.id}>
        <span><strong>{item.externalReference}</strong><small>{status[item.status]}</small>
          {item.activeCodeExpiresAt && <small>{tr('Code gültig bis', 'Code expires at')} {time(item.activeCodeExpiresAt)}</small>}
        </span>
        {item.status !== 'revoked' && <div className="company-workspace-links">
          {data.company.active && data.company.edition === 'erp' && <button disabled={busy} onClick={() => {
            const replaceKey = item.status === 'registered';
            if (!replaceKey || window.confirm(tr('Einen Schlüsselwechsel für diese Installation erlauben?', 'Authorize a key replacement for this installation?')))
              void change('/enrollments', { installationReference: item.externalReference, replaceKey });
          }}>{item.status === 'registered' ? tr('Schlüsselwechsel erlauben', 'Authorize key replacement') : tr('Neuen Code erstellen', 'Generate new code')}</button>}
          {item.activeCodeExpiresAt && <button disabled={busy} onClick={() => revoke(item, true)}>{tr('Code widerrufen', 'Revoke code')}</button>}
          <button disabled={busy} onClick={() => revoke(item, false)}>{tr('Installation widerrufen', 'Revoke installation')}</button>
        </div>}
      </li>)}</ul>
      {data.nextInstallation && <button onClick={() => setInstallationCursor(data.nextInstallation!)}>{tr('Weitere Installationen', 'More installations')}</button>}
      {installationCursor && <button onClick={() => setInstallationCursor('')}>{tr('Erste Installationen', 'First installations')}</button>}
      <h3>{tr('Registrierte Mandantenzuordnungen', 'Registered tenant mappings')}</h3>
      {data.mappings.length === 0 && <p className="muted">{tr('Keine Mandantenzuordnungen.', 'No tenant mappings.')}</p>}
      <ul className="rows">{data.mappings.map(item => <li key={item.id}>
        <span><a href={'/unternehmen/' + encodeURIComponent(item.slug)}>{item.name}</a><small>/unternehmen/{item.slug}</small></span>
        <span>{item.externalId}<small>{data.installations.find(i => i.id === item.installationId)?.externalReference ?? item.installationId}</small></span>
      </li>)}</ul>
      {data.nextMapping && <button onClick={() => setMappingCursor(data.nextMapping!)}>{tr('Weitere Zuordnungen', 'More mappings')}</button>}
      {mappingCursor && <button onClick={() => setMappingCursor('')}>{tr('Erste Zuordnungen', 'First mappings')}</button>}
    </>}
  </div>;
}
