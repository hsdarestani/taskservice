import { useState } from 'react';
import type { FormEvent } from 'react';
import { send } from './api';
import type { Session } from './api';
import { useLoad } from './useLoad';
import { useOwnerLocale } from './ownerLocale';

type Contacts = {
  customers: {id: string; externalNumber: string; name: string}[];
  contacts: {id: string; customerId: string; externalId: string; name: string}[];
  invitations: {id: string; contactId: string; expiresAt: string; isPrimary: boolean}[];
  grants: {contactId: string; isPrimary: boolean}[];
  canSetPrimary: boolean; additionalContacts: boolean;
};

export function ErpCustomerManagement({ api, session }: { api: string; session: Session }) {
  const [revision, refresh] = useState(0);
  const [busy, setBusy] = useState(false);
  const [feedback, setFeedback] = useState('');
  const [error, setError] = useState('');
  const root = api + '/erp-customers';
  const data = useLoad<Contacts>(root, revision);
  const format = (time: string) => new Date(time).toLocaleString();

  async function change(path: string, body: unknown) {
    setBusy(true); setFeedback(''); setError('');
    try {
      await send(root + path, body, session.csrfToken);
      setFeedback(path.endsWith('/revoke') ? 'Zugang oder Einladung widerrufen.' : 'Einladung zur Zustellung vorgemerkt.');
      refresh(i => i + 1);
    } catch (reason) { setError((reason as Error).message); }
    finally { setBusy(false); }
  }

  return <section className="panel" aria-labelledby="erp-contacts-title">
    <h2 id="erp-contacts-title">ERP-Kundenkontakte</h2>
    {(error || data.error) && <p role="alert" className="notice">{error || data.error}</p>}
    {feedback && <p role="status">{feedback}</p>}
    {data.data?.customers.length === 0 && <p>Es sind noch keine synchronisierten Kundenkontakte verfügbar.</p>}
    {data.data?.customers.map(customer => <details key={customer.id}>
      <summary>{customer.name} · {customer.externalNumber}</summary>
      <ul className="rows">{data.data?.contacts.filter(c => c.customerId === customer.id).map(contact => {
        const invite = data.data?.invitations.find(x => x.contactId === contact.id);
        const grant = data.data?.grants.find(x => x.contactId === contact.id);
        const payload = { customerNumber: customer.externalNumber, contactReference: contact.externalId };
        return <li key={contact.id}>
          <span><strong>{contact.name}</strong><small>{grant ? grant.isPrimary ? 'Hauptkontakt' : 'Zusatzkontakt' :
            invite ? `Einladung bis ${format(invite.expiresAt)}` : contact.externalId}</small></span>
          <div className="company-workspace-links">
            {grant && (data.data?.canSetPrimary || !grant.isPrimary) && <button disabled={busy}
              onClick={() => window.confirm('Diesen Kundenzugang widerrufen?') && void change(`/${customer.id}/contacts/${contact.id}/revoke`, {})}>Zugang widerrufen</button>}
            {invite && <>
              <button disabled={busy} onClick={() => void change('/invitations', {...payload, isPrimary: invite.isPrimary, resend: true})}>Erneut einladen</button>
              <button disabled={busy} onClick={() => void change(`/invitations/${invite.id}/revoke`, {})}>Einladung widerrufen</button>
            </>}
            {!grant && !invite && <>
              {data.data?.canSetPrimary && <button disabled={busy} onClick={() => void change('/invitations', {...payload, isPrimary: true})}>Hauptkontakt einladen</button>}
              {data.data?.additionalContacts && <button disabled={busy} onClick={() => void change('/invitations', {...payload, isPrimary: false})}>Zusatzkontakt einladen</button>}
            </>}
          </div>
        </li>;
      })}</ul>
    </details>)}
  </section>;
}

export function ErpAccessLanding({ api, base, id, session, staff }: {api: string; base: string; id: string; session: Session; staff: boolean}) {
  const { locale } = useOwnerLocale();
  const en = locale === 'en';
  const cacheKey = `ts:customer-invite:${id}`;
  const [token] = useState(() => {
    const fragment = location.hash.slice(1);
    return /^[a-f0-9]{64}$/i.test(fragment) ? fragment : staff ? '' : sessionStorage.getItem(cacheKey) || '';
  });
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [destination, setDestination] = useState('');
  const title = staff ? en ? 'Open ERP workspace' : 'ERP-Arbeitsbereich öffnen'
    : en ? 'Accept customer invitation' : 'Kundeneinladung annehmen';
  async function redeem(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const fields = new FormData(event.currentTarget);
    setError(''); setBusy(true);
    try {
      const response = await send<{path: string} | undefined>(api + (staff ? `/erp-launch/${id}/accept` : `/erp-customers/invitations/${id}/accept`),
        { token, ...(staff ? {} : {password: fields.get('password')}) }, session.csrfToken);
      sessionStorage.removeItem(cacheKey);
      history.replaceState(null, '', location.pathname);
      setDestination(staff && response?.path === base + '/betrieb' ? response.path : base + '/konto');
    } catch (reason) { setError((reason as Error).message); }
    finally { setBusy(false); }
  }
  return <section className="panel native-login" aria-labelledby="erp-access-title">
    <h1 id="erp-access-title">{title}</h1>
    {error && <p className="notice" role="alert">{error}</p>}
    {destination ? <><p role="status">{staff ? en ? 'ERP access confirmed.' : 'ERP-Zugang bestätigt.' : en ? 'Invitation accepted.' : 'Einladung angenommen.'}</p>
      <a className="primary" href={destination}>{staff ? en ? 'Open workspace' : 'Zum Arbeitsbereich' : en ? 'Open customer account' : 'Zum Kundenkonto'}</a></>
      : !token ? <p>{en ? 'The link is missing or invalid.' : 'Der Link fehlt oder ist ungültig.'}</p>
      : <><p>{staff ? en ? 'Confirm the single-use launch from your ERP.' : 'Bestätige den einmaligen Start aus dem ERP.'
        : en ? 'This invitation links your account to the approved customer contact.' : 'Die Einladung verknüpft dein Konto mit dem freigegebenen Kundenkontakt.'}</p>
        <form className="stack" onSubmit={redeem}>
          {!staff && !session.signedIn && <label>{en ? 'Password for a new customer account' : 'Passwort für ein neues Kundenkonto'}
            <input name="password" type="password" minLength={12} maxLength={128} autoComplete="new-password" required/>
          </label>}
          <button type="submit" className="primary" disabled={busy}>{staff ? en ? 'Confirm ERP access' : 'ERP-Zugang bestätigen' : en ? 'Accept invitation' : 'Einladung annehmen'}</button>
        </form>
        {!staff && !session.signedIn && <p><a href={'/api/v1/login?returnTo=' + encodeURIComponent(location.pathname)}
          onClick={() => sessionStorage.setItem(cacheKey, token)}>{en ? 'Sign in with an existing customer account' : 'Mit bestehendem Kundenkonto anmelden'}</a></p>}
      </>}
  </section>;
}

export function ErpTenantSwitcher({ api, slug }: {api: string; slug: string}) {
  const tenants = useLoad<{slug: string; name: string}[]>(api + '/erp-customers/tenants');
  if (!tenants.data || tenants.data.length < 2) return null;
  return <section className="panel"><label>Serviceportal wechseln
    <select value={slug} onChange={event => location.assign(`/unternehmen/${encodeURIComponent(event.target.value)}/konto`)}>
      {tenants.data.map(tenant => <option key={tenant.slug} value={tenant.slug}>{tenant.name}</option>)}
    </select></label></section>;
}

export function CustomerSessions({ session }: {session: Session}) {
  const [revision, refresh] = useState(0);
  const [error, setError] = useState('');
  const root = '/api/v1/auth/customer-sessions';
  const data = useLoad<{id: string; expiresAt: string; current: boolean}[]>(root, revision);
  async function revoke(id: string) {
    try { await send(`${root}/${id}/revoke`, {}, session.csrfToken); refresh(value => value + 1); }
    catch (reason) { setError((reason as Error).message); }
  }
  return <details className="panel"><summary>Aktive Sitzungen</summary>
    {(error || data.error) && <p role="alert" className="notice">{error || data.error}</p>}
    <ul className="rows">{data.data?.map(item => <li key={item.id}>
      <span>{item.current ? 'Aktuelle Sitzung' : 'Weitere Sitzung'}<small>Bis {new Date(item.expiresAt).toLocaleString()}</small></span>
      {!item.current && <button onClick={() => void revoke(item.id)}>Sitzung beenden</button>}
    </li>)}</ul>
  </details>;
}
