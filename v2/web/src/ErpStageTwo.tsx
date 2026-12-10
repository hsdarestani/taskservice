import { useEffect, useState } from 'react';
import { Download, ExternalLink, FileText } from 'lucide-react';
import { send, sessionUrl } from './api';
import { useOwnerLocale } from './ownerLocale';
import { useLoad } from './useLoad';

const categories = {
  invoice: ['Rechnungen', 'Invoices'], quote: ['Angebote', 'Quotes'],
  report: ['Berichte', 'Reports'], 'service-information': ['Serviceinformationen', 'Service information'],
} as const;
const roles = { primary: ['Hauptkontakt', 'Primary contact'], contact: ['Zusatzkontakt', 'Additional contact'] } as const;

export function ErpDocuments({ api }: {api: string}) {
  const { locale } = useOwnerLocale();
  const en = locale === 'en';
  const [revision, refresh] = useState(0);
  const endpoint = api + '/erp-documents';
  const { data, error, status } = useLoad<{items: {reference: string; title: string; category: keyof typeof categories;
    issuedOn: string}[]}>(endpoint, revision);
  const date = new Intl.DateTimeFormat(en ? 'en-GB' : 'de-DE', { timeZone: 'UTC', dateStyle: 'medium' });
  return <section className="panel" aria-labelledby="erp-documents-title">
    <h2 id="erp-documents-title">{en ? 'ERP documents' : 'ERP-Dokumente'}</h2>
    {!data && !error && <p role="status">{en ? 'Loading documents …' : 'Dokumente werden geladen …'}</p>}
    {error && <><p className="notice" role="alert">{status === 503
      ? en ? 'The ERP is currently unavailable. Try again later.' : 'Das ERP ist derzeit nicht erreichbar. Versuche es später erneut.'
      : error}</p><button onClick={() => refresh(value => value + 1)}>{en ? 'Try again' : 'Erneut versuchen'}</button></>}
    {data?.items.length === 0 && <p>{en ? 'There are no documents shared with you.' : 'Für dich sind keine Dokumente freigegeben.'}</p>}
    {!!data?.items.length && <ul className="rows erp-document-list">{data.items.map(doc => {
      const url = endpoint + '/' + encodeURIComponent(doc.reference);
      return <li key={doc.reference}>
        <span><strong><FileText size={16} aria-hidden/> {doc.title}</strong>
          <small>{categories[doc.category][en ? 1 : 0]} · {date.format(new Date(doc.issuedOn))}</small></span>
        <div className="company-workspace-links">
          <a href={sessionUrl(url)} target="_blank" rel="noopener noreferrer"><ExternalLink size={16}/>{en ? 'View PDF' : 'PDF ansehen'}</a>
          <a href={sessionUrl(url + '?download=true')} download><Download size={16}/>{en ? 'Download PDF' : 'PDF herunterladen'}</a>
        </div>
      </li>;
    })}</ul>}
  </section>;
}

type Visibility = {documents: boolean; categories?: (keyof typeof categories)[] | null; roles?: (keyof typeof roles)[] | null;
  selfRegistration: boolean};
type Settings = {revision: number; policy: Visibility; documentsAllowed: boolean; registrationAllowed: boolean;
  additionalContactsAllowed: boolean};

export function ErpVisibilitySettings({ api, token }: {api: string; token: string}) {
  const { locale } = useOwnerLocale();
  const en = locale === 'en';
  const [revision, refresh] = useState(0);
  const [notice, setNotice] = useState('');
  const endpoint = api + '/erp-visibility';
  const { data, error } = useLoad<Settings>(endpoint, revision);
  return <>
    {notice && <p role="status">{notice}</p>}
    {error && <p className="notice" role="alert">{error}</p>}
    {data && <VisibilityForm key={data.revision} data={data} endpoint={endpoint} token={token} saved={() => {
      setNotice(en ? 'Visibility settings saved.' : 'Sichtbarkeitseinstellungen gespeichert.');
      refresh(value => value + 1);
    }}/>}
    {data?.registrationAllowed && data.policy.selfRegistration && <RegistrationQueue
      api={api} token={token} additionalContactsAllowed={data.additionalContactsAllowed}/>}
  </>;
}

function VisibilityForm({ data, endpoint, token, saved }: {data: Settings; endpoint: string; token: string; saved: () => void}) {
  const { locale } = useOwnerLocale();
  const en = locale === 'en';
  const [policy, setPolicy] = useState({
    documents: data.documentsAllowed && data.policy.documents, categories: data.policy.categories ?? [], roles: data.policy.roles ?? [],
    selfRegistration: data.registrationAllowed && data.policy.selfRegistration,
  });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const invalid = policy.documents && (policy.categories.length === 0 || policy.roles.length === 0);
  return <section className="panel" aria-labelledby="erp-visibility-title">
    <h2 id="erp-visibility-title">{en ? 'Visibility and registration' : 'Sichtbarkeit und Registrierung'}</h2>
    <form onSubmit={async event => {
      event.preventDefault();
      setBusy(true);
      setError('');
      try { await send(endpoint, policy, token, undefined, data.revision); saved(); }
      catch (reason) { setError((reason as Error).message); }
      finally { setBusy(false); }
    }}>
      <label className="check"><input type="checkbox" checked={policy.documents} disabled={!data.documentsAllowed}
        onChange={event => setPolicy({...policy, documents: event.currentTarget.checked})}/>
        {en ? 'Share live ERP documents' : 'ERP-Dokumente live freigeben'}</label>
      {!data.documentsAllowed && <p>{en ? 'The platform has not enabled Relay for this company.' : 'Für diesen Betrieb ist der Relay-Zugriff nicht aktiviert.'}</p>}
      <div className="erp-portal-fields">
        <fieldset disabled={!policy.documents}>
          <legend>{en ? 'Information categories' : 'Informationskategorien'}</legend>
          {(Object.keys(categories) as (keyof typeof categories)[]).map(key => <label className="check" key={key}>
            <input type="checkbox" checked={policy.categories.includes(key)} onChange={event => setPolicy({...policy,
              categories: event.currentTarget.checked ? [...policy.categories, key] : policy.categories.filter(item => item !== key)})}/>
            {categories[key][en ? 1 : 0]}</label>)}
        </fieldset>
        <fieldset disabled={!policy.documents}>
          <legend>{en ? 'Customer roles' : 'Kundenrollen'}</legend>
          {(Object.keys(roles) as (keyof typeof roles)[]).map(key => <label className="check" key={key}>
            <input type="checkbox" checked={policy.roles.includes(key)} onChange={event => setPolicy({...policy,
              roles: event.currentTarget.checked ? [...policy.roles, key] : policy.roles.filter(item => item !== key)})}/>
            {roles[key][en ? 1 : 0]}</label>)}
        </fieldset>
      </div>
      <label className="check"><input type="checkbox" checked={policy.selfRegistration} disabled={!data.registrationAllowed}
        onChange={event => setPolicy({...policy, selfRegistration: event.currentTarget.checked})}/>
        {en ? 'Allow existing customers to request access' : 'Bestandskunden dürfen Zugang beantragen'}</label>
      <p>{!data.registrationAllowed
        ? en ? 'The platform has not enabled self-registration for this company.' : 'Für diesen Betrieb ist die Selbstregistrierung nicht aktiviert.'
        : en ? 'Every request requires email verification and company approval.' : 'Jede Anfrage erfordert eine E-Mail-Bestätigung und eine Freigabe durch den Betrieb.'}</p>
      {error && <p className="notice" role="alert">{error}</p>}
      {invalid && <p role="status">{en ? 'Select at least one category and one role.' : 'Wähle mindestens eine Kategorie und eine Rolle.'}</p>}
      <button className="primary" disabled={busy || invalid}>{en ? 'Save visibility' : 'Sichtbarkeit speichern'}</button>
    </form>
  </section>;
}

function RegistrationQueue({ api, token, additionalContactsAllowed }: {api: string; token: string; additionalContactsAllowed: boolean}) {
  const { locale } = useOwnerLocale();
  const en = locale === 'en';
  const [revision, refresh] = useState(0);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState('');
  const [error, setError] = useState('');
  const endpoint = api + '/erp-self-registration';
  const queue = useLoad<{id: string; email: string; externalNumber: string; customerName: string; contactName: string}[]>(
    endpoint + '/pending', revision);
  async function decide(id: string, decision: 'primary' | 'contact' | 'decline') {
    setBusy(true); setError(''); setNotice('');
    try {
      await send(endpoint + '/' + id + '/decision', {decision}, token);
      setNotice(decision === 'decline' ? en ? 'Request declined.' : 'Anfrage abgelehnt.'
        : en ? 'Access approved. The invitation is queued.' : 'Zugang freigegeben. Die Einladung ist vorgemerkt.');
      refresh(value => value + 1);
    } catch (reason) { setError((reason as Error).message); }
    finally { setBusy(false); }
  }
  return <section className="panel" aria-labelledby="erp-registrations-title">
    <h2 id="erp-registrations-title">{en ? 'Registration approvals' : 'Registrierungsfreigaben'}</h2>
    {(queue.error || error) && <p className="notice" role="alert">{queue.error || error}</p>}
    {notice && <p role="status">{notice}</p>}
    <button disabled={busy} onClick={() => refresh(value => value + 1)}>{en ? 'Refresh requests' : 'Anfragen aktualisieren'}</button>
    {queue.data?.length === 0 && <p>{en ? 'No verified requests are waiting for approval.' : 'Keine bestätigten Anfragen warten auf Freigabe.'}</p>}
    {!!queue.data?.length && <ul className="rows">{queue.data.map(row => <li key={row.id}>
      <span><strong>{row.contactName} · {row.customerName}</strong><small>{row.externalNumber} · {row.email}</small></span>
      <div className="company-workspace-links">
        <button disabled={busy} onClick={() => void decide(row.id, 'primary')}>{en ? 'Approve primary contact' : 'Hauptkontakt freigeben'}</button>
        {additionalContactsAllowed && <button disabled={busy} onClick={() => void decide(row.id, 'contact')}>
          {en ? 'Approve additional contact' : 'Zusatzkontakt freigeben'}</button>}
        <button disabled={busy} onClick={() => void decide(row.id, 'decline')}>{en ? 'Decline' : 'Ablehnen'}</button>
      </div>
    </li>)}</ul>}
  </section>;
}

export function ErpSelfRegistration({ api, base, token, requestId }: {api: string; base: string; token: string; requestId?: string}) {
  const { locale } = useOwnerLocale();
  const en = locale === 'en';
  const [proof] = useState(() => requestId ? location.hash.slice(1) : '');
  const [done, setDone] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const endpoint = api + '/erp-self-registration';
  const validLink = /^[0-9a-f]{64}$/i.test(proof);
  useEffect(() => {
    if (requestId && location.hash) history.replaceState(null, '', location.pathname + location.search);
  }, [requestId]);

  return <section className="panel native-login" aria-labelledby="erp-self-registration-title">
    <h1 id="erp-self-registration-title">{requestId ? en ? 'Verify your email address' : 'E-Mail-Adresse bestätigen'
      : en ? 'Request access as an existing customer' : 'Zugang als Bestandskunde beantragen'}</h1>
    {done ? <><p role="status">{requestId
      ? en ? 'Your email is verified. The company will review your request.' : 'Deine E-Mail-Adresse ist bestätigt. Der Betrieb prüft deine Anfrage.'
      : en ? 'If your details match, we will email you a verification link.' : 'Wenn deine Angaben übereinstimmen, erhältst du einen Bestätigungslink per E-Mail.'}</p>
      <a href={base + '/konto'}>{en ? 'Back to customer account' : 'Zurück zum Kundenkonto'}</a></>
      : requestId && !validLink ? <p role="alert">{en ? 'This verification link is incomplete.' : 'Dieser Bestätigungslink ist unvollständig.'}</p>
      : <form onSubmit={async event => {
        event.preventDefault();
        const fields = new FormData(event.currentTarget);
        setError(''); setBusy(true);
        try {
          if (requestId) await send(endpoint + '/' + encodeURIComponent(requestId) + '/verify', {token: proof}, token);
          else await send(endpoint, {customerNumber: String(fields.get('customerNumber')).trim(), email: fields.get('email')}, token);
          setDone(true);
        } catch (reason) { setError((reason as Error).message); }
        finally { setBusy(false); }
      }}>
        {!requestId && <><p>{en ? 'Use the customer number and email address already held by the company.'
          : 'Verwende die Kundennummer und E-Mail-Adresse, die beim Betrieb hinterlegt sind.'}</p>
          <label>{en ? 'Customer number' : 'Kundennummer'}<input name="customerNumber" maxLength={160} required autoFocus/></label>
          <label>{en ? 'Email address' : 'E-Mail-Adresse'}<input name="email" type="email" autoComplete="email" maxLength={254} required/></label></>}
        {error && <p className="notice" role="alert">{error}</p>}
        <button className="primary" disabled={busy}>{requestId ? en ? 'Verify email' : 'E-Mail bestätigen'
          : en ? 'Send access request' : 'Zugang beantragen'}</button>
      </form>}
  </section>;
}
