import { useState } from 'react';
import { send } from './api';
import type { Detail, ProspectState } from './api';
import { useOwnerLocale } from './ownerLocale';
import { useLoad } from './useLoad';

const stages: Record<ProspectState, [string, string]> = {
  review: ['Zur Prüfung', 'Awaiting review'],
  accepted: ['Angenommen', 'Accepted'],
  rejected: ['Abgelehnt', 'Rejected'],
  spam: ['Spam', 'Spam'],
  converted: ['Als ERP-Kunde verknüpft', 'Linked as an ERP customer'],
};

export const prospectStates = Object.keys(stages) as ProspectState[];

export function prospectLabel(state: ProspectState, english: boolean) {
  return stages[state][english ? 1 : 0];
}

type Policy = {enabled: boolean; forwarding: 'manual' | 'on_acceptance'; reviewers: 'administrators' | 'company'; retentionDays: number | null};
type Settings = {revision: number; policy: Policy; available: boolean};

export function ErpProspectSettings({ api, token }: {api: string; token: string}) {
  const { locale } = useOwnerLocale();
  const en = locale === 'en';
  const [revision, refresh] = useState(0);
  const [notice, setNotice] = useState('');
  const endpoint = api + '/erp-prospects';
  const { data, error } = useLoad<Settings>(endpoint, revision);
  return <>
    {notice && <p role="status">{notice}</p>}
    {error && <p className="notice" role="alert">{error}</p>}
    {data && <SettingsForm key={data.revision} data={data} endpoint={endpoint} token={token} saved={() => {
      setNotice(en ? 'Prospect settings saved.' : 'Interessenteneinstellungen gespeichert.');
      refresh(value => value + 1);
    }}/>}
  </>;
}

function SettingsForm({ data, endpoint, token, saved }: {data: Settings; endpoint: string; token: string; saved: () => void}) {
  const { locale } = useOwnerLocale();
  const en = locale === 'en';
  const tr = (de: string, english: string) => en ? english : de;
  const [policy, setPolicy] = useState(data.policy);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');

  return <section className="panel" aria-labelledby="erp-prospect-policy">
    <h2 id="erp-prospect-policy">{tr('Interessentenzugang', 'Prospect access')}</h2>
    <form className="stack" onSubmit={async event => {
      event.preventDefault();
      setError(''); setBusy(true);
      try { await send(endpoint, policy, token, undefined, data.revision); saved(); }
      catch (reason) { setError((reason as Error).message); }
      finally { setBusy(false); }
    }}>
      <label className="check"><input type="checkbox" checked={policy.enabled} disabled={!data.available && !policy.enabled}
        onChange={event => setPolicy({...policy, enabled: event.currentTarget.checked})}/>
        {tr('Interessentenanfragen erlauben', 'Allow prospect requests')}</label>
      {!data.available && <p>{tr('Dafür sind eine ERP-Verbindung und E-Mail-Bestätigung erforderlich.',
        'An ERP connection and email verification are required.')}</p>}
      <div className="erp-portal-fields">
        <label>{tr('Prüfung durch', 'Reviewed by')}<select value={policy.reviewers}
          onChange={event => setPolicy({...policy, reviewers: event.currentTarget.value as Policy['reviewers']})}>
          <option value="administrators">{tr('Administration', 'Administrators')}</option>
          <option value="company">{tr('Administration und Sachbearbeitung', 'Administrators and service staff')}</option>
        </select></label>
        <label>{tr('Weiterleitung ins ERP', 'Forwarding to ERP')}<select value={policy.forwarding}
          onChange={event => setPolicy({...policy, forwarding: event.currentTarget.value as Policy['forwarding']})}>
          <option value="manual">{tr('Manuell nach Annahme', 'Manually after acceptance')}</option>
          <option value="on_acceptance">{tr('Bei Annahme', 'On acceptance')}</option>
        </select></label>
        <label>{tr('Aufbewahrungsfrist in Tagen', 'Retention period in days')}
          <input type="number" min={1} max={3650} value={policy.retentionDays ?? ''}
            onChange={event => setPolicy({...policy, retentionDays: event.currentTarget.value ? event.currentTarget.valueAsNumber : null})}/>
        </label>
      </div>
      <p>{tr('Die Frist gilt für unbestätigte, abgelehnte und als Spam markierte Anfragen ohne ERP-Weiterleitung.',
        'The period applies to unverified, rejected and spam requests that have never been forwarded to ERP.')}</p>
      <div className="company-workspace-links">
        <button className="primary" disabled={busy}>{tr('Interessentenzugang speichern', 'Save prospect access')}</button>
        {data.policy.retentionDays != null && <button type="button" disabled={busy} onClick={async () => {
          if (!window.confirm(tr('Anfragen anonymisieren, deren Aufbewahrungsfrist abgelaufen ist?',
            'Anonymize eligible requests whose retention period has elapsed?'))) return;
          setError(''); setNotice(''); setBusy(true);
          try {
            const result = await send<{anonymized: number}>(endpoint + '/retention', {}, token);
            setNotice(tr(`Anonymisierte Anfragen: ${result.anonymized}`, `Requests anonymized: ${result.anonymized}`));
          } catch (reason) { setError((reason as Error).message); }
          finally { setBusy(false); }
        }}>{tr('Abgelaufene Anfragen anonymisieren', 'Anonymize expired requests')}</button>}
      </div>
      {error && <p className="notice" role="alert">{error}</p>}
      {notice && <p role="status">{notice}</p>}
    </form>
  </section>;
}

export function ErpProspectPanel({ api, token, request, refresh }: {api: string; token: string; request: Detail; refresh: () => void}) {
  const { locale } = useOwnerLocale();
  const en = locale === 'en';
  const tr = (de: string, english: string) => en ? english : de;
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const prospect = request.prospect;
  if (!prospect) return null;
  const { state, canReview, forwarded, canApproveConversion, conversionApproved, canSetRetentionHold, retentionHold } = prospect;
  const undecided = state === 'review';
  const accepted = state === 'accepted';
  async function change(action: string, fields: Record<string, unknown> = {}) {
    setError(''); setNotice(''); setBusy(true);
    try {
      await send(api + '/requests/' + request.id + '/prospect', {action, ...fields}, token, undefined, request.revision);
      setNotice(tr('Interessentenanfrage aktualisiert.', 'Prospect request updated.'));
      refresh();
    } catch (reason) { setError((reason as Error).message); }
    finally { setBusy(false); }
  }
  return <section className="ticket-surface" aria-labelledby="prospect-request-title">
    <h2 id="prospect-request-title">{tr('Interessentenanfrage', 'Prospect request')}</h2>
    <p role="status"><strong>{prospectLabel(state, en)}</strong>
      {request.canReadInternal && forwarded && <> · {tr('An ERP weitergeleitet', 'Forwarded to ERP')}</>}
    </p>
    {conversionApproved && <p>{tr('Verknüpfung freigegeben. Bestätigung durch das ERP steht aus.',
      'Link approved. Waiting for the ERP to confirm it.')}</p>}
    {state === 'converted' && <p>{tr('Der ERP-Kundenkontakt ist mit dem bestehenden Konto verknüpft. Der bisherige Anfrageverlauf bleibt erhalten.',
      'The ERP customer contact is linked to the existing account. The request history remains available.')}</p>}
    {canReview && <div className="company-workspace-links">
      {undecided && <button className="primary" disabled={busy} onClick={() => void change('accept')}>{tr('Annehmen', 'Accept')}</button>}
      {accepted && !forwarded && <button className="primary" disabled={busy} onClick={() => void change('forward')}>
        {tr('An ERP weiterleiten', 'Forward to ERP')}</button>}
      {(undecided || accepted && !forwarded) && <>
        <button disabled={busy} onClick={() => void change('reject')}>{tr('Ablehnen', 'Reject')}</button>
        <button disabled={busy} onClick={() => void change('spam')}>{tr('Als Spam markieren', 'Mark as spam')}</button>
      </>}
      {canSetRetentionHold && !forwarded && <button disabled={busy} onClick={() => void change(retentionHold ? 'release' : 'hold')}>
        {retentionHold ? tr('Anonymisierungssperre aufheben', 'Release retention hold') : tr('Anonymisierung sperren', 'Place retention hold')}</button>}
    </div>}
    {accepted && canApproveConversion && <form className="stack" onSubmit={event => {
      event.preventDefault();
      void change('approve_conversion', Object.fromEntries(new FormData(event.currentTarget)));
    }}>
      <h3>{tr('ERP-Kundenkontakt zuordnen', 'Link ERP customer contact')}</h3>
      <div className="erp-portal-fields">
        <label>{tr('Kundennummer im ERP', 'ERP customer number')}<input name="customerNumber" maxLength={160} required/></label>
        <label>{tr('Kontaktreferenz im ERP', 'ERP contact reference')}<input name="contactReference" maxLength={160} required/></label>
        <label>{tr('Kundenrolle', 'Customer role')}<select name="role" required defaultValue="">
          <option value="" disabled>{tr('Rolle auswählen', 'Select a role')}</option>
          <option value="primary">{tr('Hauptkontakt', 'Primary contact')}</option>
          <option value="contact">{tr('Zusatzkontakt', 'Additional contact')}</option>
        </select></label>
      </div>
      <button className="primary" disabled={busy}>{tr('Verknüpfung freigeben', 'Approve linking')}</button>
    </form>}
    {error && <p className="notice" role="alert">{error}</p>}
    {notice && <p role="status">{notice}</p>}
  </section>;
}
