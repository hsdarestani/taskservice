import { LanguageControl } from './LanguageControl';
import { useOwnerLocale, ownerText } from './ownerLocale';
import { ThemeControl } from './ThemeControl';
import { useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { ArrowRight, Camera, Check, CheckCircle2, ClipboardList, Grid2X2, Home, MapPin, Search, Zap, Plug, Lightbulb, Cable, ScanLine, Network, Sun, Wrench, UserRound, X } from 'lucide-react';
import { photoBody, send } from './api';
import { erpLogoUrl } from './ErpPortalEditor';
import { companyLogoUrl } from './CompanyLogoEditor';
import { emptyForm } from './ServiceFormEditor';
import type { ServiceForm } from './ServiceFormEditor';
import type { Company, Session } from './api';

export type ServiceCategory = {
  id: string;
  label: string;
  english?: string;
  title: string;
  searchTerms: string;
  group: string;
  image: string;
  featured: boolean;
  form?: ServiceForm;
  formVersion?: string;
};

const symbols: Record<string, typeof Plug> = {
  installation: Plug, fault: Zap, inspection: ScanLine, lighting: Lightbulb,
  network: Network, solar: Sun, maintenance: Wrench, wallbox: Plug,
};
function ServiceSymbol({ id }: { id: string }) {
  const Icon = symbols[id] || Cable;
  return <Icon className="electrical-symbol" aria-hidden/>;
}

export function Wordmark({ href, company, tenantNameFallback = false }: { href: string; company?: Company; tenantNameFallback?: boolean }) {
  const {t} = useOwnerLocale();
  const [failedSource, setFailedSource] = useState<string>();
  const name = company?.portalAppearance?.name ?? company?.name;
  const source = company?.erpLogoId ? erpLogoUrl(company.slug, company.erpLogoId)
    : company?.logoVersion ? companyLogoUrl(company.slug, company.logoVersion) : undefined;
  if (source && source !== failedSource) return <a className="wordmark wordmark-tenant" href={href}>
    <img src={source} alt={name} onError={() => setFailedSource(source)}/>
  </a>;
  if (company && tenantNameFallback) return <a className="wordmark wordmark-company-name" href={href}>{name}</a>;
  return <a className="wordmark" href={href} aria-label={t("TaskService – Startseite")}>taskservice<span>.</span></a>;
}

export function CustomerHeader({ base, company, onRequest, query, onQuery }: {
  base: string; company: Company; onRequest?: () => void; query?: string; onQuery?: (value: string) => void;
}) {
  const {t, locale} = useOwnerLocale();
  const erp = company.edition === 'erp';
  const name = company.portalAppearance?.name ?? company.name;
  return <>
    {onRequest && !erp && <div className="offer-strip">{t('Elektroservice von {name}',{name:company.name})}</div>}
    <header className="customer-header">
      <div className="customer-header-inner">
        <Wordmark href={base} company={company} tenantNameFallback/>
        {(company.logoVersion || company.erpLogoId) && <p className="customer-company"><MapPin size={17} aria-hidden/>{name}</p>}
        {onQuery && <label className="service-search">
          <Search size={20} aria-hidden/><span className="sr-only">{t("Service suchen")}</span>
          <input type="search" value={query} onChange={event => onQuery(event.target.value)}
            placeholder={erp ? locale === 'en' ? 'Find a request category' : 'Anfragekategorie suchen' : t("Service suchen, z. B. Steckdose")} aria-controls="service-results"/>
        </label>}
        <ThemeControl/><LanguageControl/>
        <nav aria-label={t("Kundenmenü")} className="customer-links">
          <a href={base + '#services'}>{locale === 'en' ? 'Services' : 'Leistungen'}</a><a href={base + '/konto'}>{t("Mein Konto")}</a>
          {onRequest && <button type="button" className="primary" onClick={onRequest}>{t("Anfrage stellen")}</button>}
        </nav>
      </div>
    </header>
  </>;
}

export function CustomerNav({ base, account = false, allowRequest, onRequest }: {
  base: string; account?: boolean; allowRequest: boolean; onRequest?: () => void;
}) {
  const {t, locale} = useOwnerLocale();
  return <nav className="consumer-nav" aria-label={t("Mobile Kundennavigation")}>
    <a href={base} aria-current={account ? undefined : 'page'}><Home aria-hidden/>{t("Startseite")}</a>
    <a href={base + '#services'}><Grid2X2 aria-hidden/>{locale === 'en' ? 'Services' : 'Leistungen'}</a>
    {allowRequest && (onRequest
      ? <button type="button" onClick={onRequest}><ClipboardList aria-hidden/>{t("Neue Anfrage")}</button>
      : <a href={base + '?anfrage=neu#services'}><ClipboardList aria-hidden/>{t("Neue Anfrage")}</a>)}
    <a href={base + '/konto'} aria-current={account ? 'page' : undefined}><UserRound aria-hidden/>{t("Mein Konto")}</a>
  </nav>;
}

export function CustomerHome({ base, api, company, session, categories, catalogError }: {
  base: string; api: string; company: Company; session: Session; categories?: ServiceCategory[]; catalogError: string;
}) {
  const {t, locale} = useOwnerLocale();
  const en = locale === 'en';
  const erp = company.edition === 'erp';
  const appearance = company.portalAppearance;
  const name = appearance?.name ?? company.name;
  const prospect = erp && company.erpProspectAccess === true && !company.erpCustomer;
  const requiresLogin = erp && session.native && !session.signedIn && !prospect;
  const heading = (en ? appearance?.englishHeading : appearance?.heading) ||
    (en ? 'How can we help?' : 'Wie können wir dir helfen?');
  const introduction = (en ? appearance?.englishIntroduction : appearance?.introduction) ||
    (en ? 'Send a service request with photos and follow updates in your account.' :
      'Sende uns eine Serviceanfrage mit Fotos und verfolge den Stand in deinem Konto.');
  const [query, setQuery] = useState('');
  const [request, setRequest] = useState<string | null>(() => {
    const url = new URLSearchParams(location.search);
    return !session.canonicalTenantUrl && url.get('anfrage') === 'neu' ? url.get('service') ?? '' : null;
  });
  const term = query.trim().toLocaleLowerCase('de');
  const visible = (categories ?? []).filter(service =>
    `${service.label} ${service.english ?? ownerText("en",service.label)} ${service.title} ${service.searchTerms}`.toLocaleLowerCase('de').includes(term));
  const accepting = company.intakeAvailable && !!categories?.length;
  function open(id: string) {
    if (requiresLogin) {
      location.assign('/api/v1/login?returnTo=' + encodeURIComponent(base + '/konto'));
      return;
    }
    if (session.canonicalTenantUrl) {
      const target = new URL(session.canonicalTenantUrl);
      target.searchParams.set('anfrage', 'neu');
      if (id) target.searchParams.set('service', id);
      location.assign(target);
    } else {
      setRequest(id);
    }
  }
  const start = () => open('');
  function close() {
    if (new URLSearchParams(location.search).get('anfrage') === 'neu')
      history.replaceState(null, '', location.pathname + location.hash);
    setRequest(null);
  }
  return <div className={'consumer' + (erp ? ' consumer-erp' : '') + (prospect ? ' consumer-prospect' : '')}>
    <CustomerHeader base={base} company={company} onRequest={accepting ? start : undefined} query={query} onQuery={setQuery}/>
    <main id="inhalt" className="consumer-main" tabIndex={-1}>
      <section className="discovery" aria-labelledby="services-title">
        <div className="discovery-hero">
          <div className="discovery-hero-copy">
            <p className="customer-hero-brand"><span/>{name}</p>
            <h1 id="services-title">{erp ? heading : t("Elektroservice anfragen")}</h1>
            <p>{erp ? introduction : t('Beschreibe dein Vorhaben und sende Fotos direkt an {name}. Termine und Rückfragen findest du in deinem Kundenkonto.',{name:company.name})}</p>
            <div className="discovery-hero-actions">
              {accepting && <button className="primary" type="button" onClick={start}>{t("Anfrage erstellen")}</button>}
              <a className="discovery-explore-link" href={erp ? base + '/konto' : '#services'}>{erp ? <UserRound size={17} aria-hidden/> : <Grid2X2 size={17} aria-hidden/>} {t(erp ? "Mein Konto" : "Services entdecken")}</a>
            </div>
            {erp && company.erpSelfRegistration && !session.signedIn &&
              <a className="discovery-registration" href={base + '/kundenregistrierung'}>
                {en ? 'Request existing-customer access' : 'Zugang als Bestandskunde beantragen'} <ArrowRight size={16} aria-hidden/>
              </a>}
          </div>
          <div className="discovery-hero-image"><img src="/services/electric-hero-800.webp" srcSet="/services/electric-hero-800.webp 800w, /services/electric-hero-1600.webp 1600w" sizes="(max-width: 760px) 100vw, (max-width: 1320px) 50vw, 660px" alt="" width="1600" height="1067" fetchPriority="high" decoding="async"/>
            <a className="discovery-hero-image-note" href={base + '/konto'}><CheckCircle2 size={20} aria-hidden/>
              <span><strong>{t("Mein Konto")}</strong><small>{t("Deine Anfragen jederzeit im Blick")}</small></span><ArrowRight size={17} aria-hidden/></a>
          </div>
        </div>
        <div className="service-picker" id="services">
          <div className="service-picker-header">
            <div>{!erp && <p className="eyebrow">{t("UNSERE LEISTUNGEN")}</p>}
              <h2>{term ? t("Suchergebnisse") : erp ? en ? 'Request categories' : 'Anfragekategorien' : t("Wobei können wir helfen?")}</h2>
              <p>{t("Wähle deinen Bereich. Die Details kannst du im nächsten Schritt angeben.")}</p></div>
            {term && <button className="text-button" onClick={() => setQuery('')}>{t("Suche zurücksetzen")}</button>}
          </div>
          <div id="service-results">
            {!categories && !catalogError && <p role="status">{t("Services werden geladen …")}</p>}
            {catalogError && <p className="notice" role="alert">{catalogError}</p>}
            {categories && <p className="sr-only" role="status">{t('{count} Services verfügbar.',{count:visible.length})}</p>}
            {categories && categories.length === 0 && <p>{t("Dieser Betrieb nimmt derzeit keine Online-Anfragen an.")}</p>}
            {categories && categories.length > 0 && visible.length === 0 && <p>{t('Zu „{query}“ wurde kein Service gefunden.',{query:query.trim()})}</p>}
            <div className="service-grid">{visible.map(service =>
              <button key={service.id} className="service-tile" onClick={() => open(service.id)} type="button">
                <ServiceSymbol id={service.id}/>
                <span>{(locale === 'en' && service.english || t(service.label))}</span><ArrowRight className="service-tile-arrow" size={18} aria-hidden/>
              </button>
            )}</div>
          </div>
        </div>
      </section>
      <section className="customer-benefits" aria-label={t("So funktioniert deine Anfrage")}>
        <div><Check aria-hidden/><strong>{t("Direkt anfragen")}</strong><p>{prospect ? en ? 'Send your first request and confirm your email address.' : 'Sende deine erste Anfrage und bestätige deine E-Mail-Adresse.'
          : erp ? en ? 'Sign in with your customer account.' : 'Melde dich mit deinem Kundenkonto an.'
          : session.native ? session.demo ? t('Starte mit einem Demo-Kundenkonto.') : en ? 'Sign in to your customer account.' : 'Melde dich in deinem Kundenkonto an.'
          : t('Starte als Gast, auch ohne Kundenkonto.')}</p></div>
        <div><Camera aria-hidden/><strong>{t("Fotos hinzufügen")}</strong><p>{t("Zeige dem Servicebetrieb, worum es geht.")}</p></div>
        <div><ClipboardList aria-hidden/><strong>{t("Anfragen im Blick")}</strong><p>{erp ? en ? 'Track status and replies in your account.' : 'Verfolge Status und Antworten im Kundenkonto.' : t("Verfolge Termine und Nachrichten im Kundenkonto.")}</p></div>
      </section>
    </main>
    <footer className="customer-footer"><Wordmark href={base} company={company} tenantNameFallback/><a href={base + '/konto'}>{t("Mein Konto")}</a>
      {company.privacyNoticeUrl && <a href={company.privacyNoticeUrl}>{t("Datenschutz")}</a>}</footer>
    <CustomerNav base={base} allowRequest={accepting} onRequest={start}/>
    {accepting && !requiresLogin && request !== null && <RequestWizard categories={categories ?? []}
      initial={categories?.some(service => service.id === request) ? request : ''} api={api} base={base}
      session={session} privacyNoticeUrl={company.privacyNoticeUrl} erp={erp} prospect={prospect} onClose={close}/>}
  </div>;
}

const stepTitles = ['Was muss erledigt werden?', 'Erzähl uns mehr darüber', 'Wie können wir dich erreichen?'];
const mimeTypes = ['image/jpeg', 'image/png', 'image/webp'];
const fileHelp = 'Bis zu 3 Fotos im Format JPG, PNG oder WebP, je maximal 350 KB.';

function RequestWizard({ categories, initial, api, session, base, privacyNoticeUrl, erp, prospect, onClose }: {
  categories: ServiceCategory[]; initial: string; api: string; base: string; session: Session; privacyNoticeUrl?: string; erp: boolean; prospect: boolean; onClose: () => void;
}) {
  const {t, locale} = useOwnerLocale();
  const dialog = useRef<HTMLDialogElement>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  const [step, setStep] = useState(0);
  const [category, setCategory] = useState(initial);
  const [title, setTitle] = useState('');
  const [description, setDescription] = useState('');
  const [name, setName] = useState('');
  const [phone, setPhone] = useState('');
  const [email, setEmail] = useState(session.email || '');
  const [answers, setAnswers] = useState<Record<string,string>>({});
  const service = categories.find(s => s.id === category);
  const form = service?.form ?? emptyForm;
  const fields = form.fields.filter(f => !f.whenYes || answers[f.whenYes] === 'yes');
  const [files, setFiles] = useState<File[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [result, setResult] = useState('');
  const key = useRef(crypto.randomUUID());

  useEffect(() => {
    const node = dialog.current!;
    const trigger = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    node.showModal();
    return () => {
      if (node.open) node.close();
      trigger?.focus();
    };
  }, []);

  useEffect(() => {
    heading.current?.focus();
    dialog.current?.scrollTo(0, 0);
  }, [step, result]);

  function edit() {
    key.current = crypto.randomUUID();
    setError('');
  }
  function addPhotos(chosen: FileList | null) {
    const next = [...files, ...Array.from(chosen ?? [])];
    if (next.length > 3 || next.some(file => !mimeTypes.includes(file.type) || file.size < 1 || file.size > 350000)) {
      setError(t(fileHelp));
      return;
    }
    setFiles(next);
    edit();
  }
  async function advance(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    setError('');
    if (step === 0 && (!categories.some(service => service.id === category) || title.trim().length < 3)) {
      setError(t('Gib einen kurzen Titel ein und wähle einen Service.'));
      return;
    }
    if (step === 1 && files.length < form.minimumPhotos) {
      setError(t('Bitte füge mindestens {count} Foto(s) hinzu.',{count:form.minimumPhotos}));
      return;
    }
    if (step === 1 && description.trim().length < 10) {
      setError(t('Beschreibe dein Anliegen mit mindestens 10 Zeichen.'));
      return;
    }
    if (step < 2) {
      setStep(step + 1);
      return;
    }
    if (name.trim().length < 2 || (phone.match(/[0-9]/g)?.length ?? 0) < 5 || !/^[+0-9()/ .-]+$/.test(phone)) {
      setError(t('Prüfe deinen Namen und deine Telefonnummer.'));
      return;
    }
    setBusy(true);
    try {
      const photos = await Promise.all(files.map(photoBody));
      const submitted = await send<{ id: string }>(api + '/requests',
        { title, category, description, name, phone, email, photos, ...(prospect ? {prospect: true} : {}), formVersion: service?.formVersion, answers: Object.fromEntries(fields.filter(f => answers[f.key]).map(f => [f.key, answers[f.key]])) }, session.csrfToken, key.current);
      setResult(submitted.id);
    } catch (cause) {
      setError(t((cause as Error).message));
    } finally { setBusy(false); }
  }

  return <dialog ref={dialog} className="request-dialog" aria-labelledby="wizard-title"
    onCancel={event => { event.preventDefault(); if (!busy) onClose(); }}>
    <div className="wizard-top">
      {step > 0 && !result && <button type="button" className="text-button" disabled={busy}
        onClick={() => {setStep(step - 1); setError('');}}>{t("Zurück")}</button>}
      <button type="button" className="icon-button" aria-label={t("Schließen")} onClick={onClose} disabled={busy}><X aria-hidden/></button>
    </div>
    {session.native && !session.signedIn && !prospect ? <section className="wizard-success">
      <h2 id="wizard-title" ref={heading} tabIndex={-1}>{t("Mit einem Kundenkonto anfragen")}</h2>
      <p>{t("Erstelle ein Konto mit Testdaten, um deine Anfrage später wiederzufinden.")}</p>
      <a className="primary" href={'/api/v1/login?returnTo=' + encodeURIComponent(base)}>{t("Zur Anmeldung")}</a>
    </section> : result ? <section className="wizard-success">
      <span className="success-icon"><Check aria-hidden/></span>
      <h2 id="wizard-title" ref={heading} tabIndex={-1}>{t("Deine Anfrage ist eingegangen.")}</h2>
      <p>{session.native && !prospect ? t("Du findest deine Anfrage in deinem Kundenkonto.")
        : t("Bestätige deine Anfrage über den Link in deiner E-Mail. Danach findest du sie in deinem Kundenkonto.")}</p>
      <a className="primary" href={base + '/konto'}>{t("Zu meinem Konto")}</a>
    </section> : <>
      {prospect && <p className="wizard-position">{locale === 'en' ? 'Prospect request' : 'Interessentenanfrage'}</p>}
      <p className="wizard-position">{t('Schritt {count} von 3',{count:step+1})}</p>
      <progress className="wizard-progress" value={step + 1} max={3} aria-label={t("Fortschritt der Anfrage")}/>
      <form className="wizard-form" onSubmit={advance} onInput={edit}>
        <div className="wizard-content">
          <h2 id="wizard-title" ref={heading} tabIndex={-1}>{t(stepTitles[step])}</h2>
          {step === 0 && <>
            <p>{t("Beschreibe kurz, wobei du Hilfe brauchst.")}</p>
            <label>{t("Titel deiner Anfrage")}<input name="title" value={title} required minLength={3} maxLength={160}
              onChange={event => setTitle(event.target.value)} placeholder={erp ? locale === 'en' ? 'e.g. Question about maintenance' : 'z. B. Frage zur Wartung' : t("z. B. Steckdose versetzen")}/></label>
            <fieldset className="category-options"><legend>{t("Welche Art von Service?")}</legend>
              <div>{categories.map(service => <label key={service.id}>
                <input type="radio" name="category" value={service.id} checked={category === service.id} required
                  onChange={() => { setCategory(service.id); setAnswers({}); }}/><span>{(locale === 'en' && service.english || t(service.label))}</span>
              </label>)}</div>
            </fieldset>
          </>}
          {step === 1 && <>
            <p>{t("Was soll gemacht werden? Gibt es etwas, das der Servicebetrieb wissen sollte?")}</p>
            <label>{t("Dein Anliegen")}<textarea name="description" value={description} required minLength={10} maxLength={4000}
              rows={5} onChange={event => setDescription(event.target.value)}/></label>
            {form.instructions && <p className="notice">{form.instructions}</p>}
            {fields.map(f => <label key={f.key}>{f.label}{f.required ? t(" (Pflichtfeld)") : ''}
              {f.kind === 'yesno' ? <select value={answers[f.key] || ''} required={f.required}
                onChange={e => setAnswers({...answers, [f.key]: e.target.value})}>
                <option value="">{t("Bitte wählen")}</option><option value="yes">{t("Ja")}</option><option value="no">{t("Nein")}</option>
              </select> : <input value={answers[f.key] || ''} required={f.required} maxLength={500}
                onChange={e => setAnswers({...answers, [f.key]: e.target.value})}/>}</label>)}
            <label className="photo-drop">
              <span className="photo-drop-icon"><Camera size={26} aria-hidden/></span>
              <strong>{t('Fotos hinzufügen')} {form.minimumPhotos ? t('(mindestens {count})',{count:form.minimumPhotos}) : t('(optional)')}</strong>
              <small>{t(fileHelp)}</small>
              <span className="photo-drop-action">{t("Fotos auswählen")}</span>
              <input className="photo-drop-native" type="file" aria-label={t("Fotos auswählen")} accept="image/jpeg,image/png,image/webp" multiple
                onChange={event => { addPhotos(event.target.files); event.target.value = ''; }}/>
            </label>
            {files.length > 0 && <ul className="file-list">{files.map((file, index) => <li key={index}>
              <span>{file.name}<small>{Math.ceil(file.size / 1024)} KB</small></span>
              <button type="button" className="text-button" onClick={() => {setFiles(files.filter((_, i) => i !== index)); edit();}}
                aria-label={t('Foto {count} entfernen',{count:index+1})}>{t("Entfernen")}</button>
            </li>)}</ul>}
          </>}
          {step === 2 && <>
            <p>{erp ? locale === 'en' ? 'These contact details help the service team respond to your request.' : 'Mit diesen Kontaktdaten kann das Serviceteam auf deine Anfrage antworten.' : session.native ? t("Verwende ausschließlich Testdaten. Die Anfrage wird deinem Kundenkonto zugeordnet.")
              : t("Du kannst die Anfrage ohne Anmeldung absenden. Zur Bestätigung erhältst du eine E-Mail.")}</p>
            <label>{t("Vor- und Nachname")}<input autoComplete="name" value={name} required minLength={2} maxLength={120}
              onChange={event => setName(event.target.value)}/></label>
            <label>{t("Telefonnummer")}<input autoComplete="tel" type="tel" value={phone} required maxLength={50}
              onChange={event => setPhone(event.target.value)}/></label>
            <label>{t("E-Mail-Adresse")}<input autoComplete="email" type="email" value={email} required maxLength={254} readOnly={session.native && (!prospect || session.signedIn)}
              onChange={event => setEmail(event.target.value)}/></label>
            {privacyNoticeUrl && <p><a href={privacyNoticeUrl} target="_blank" rel="noopener noreferrer">{t("Datenschutzhinweise lesen")}</a></p>}
            <label className="contact-confirmation"><input type="checkbox" required/>
              {t('Der Servicebetrieb darf mich zu dieser Anfrage kontaktieren.')}
            </label>
          </>}
          {error && <p className="notice" role="alert">{error}</p>}
        </div>
        <div className="wizard-footer">
          <span>{t(['Service auswählen', 'Anliegen beschreiben', 'Kontaktdaten angeben'][step])}</span>
          <button className="primary" disabled={busy || (step === 0 && !categories.length)} type="submit">
            {busy ? t("Wird gesendet …") : step === 2 ? t("Anfrage absenden") : t("Weiter")}
          </button>
        </div>
      </form>
    </>}
  </dialog>;
}
