import { useState } from 'react';
import { ArrowDown, ArrowLeft, ArrowRight, Building2, ChevronLeft, ChevronRight, ClipboardList, Clock3, FileText, LockKeyhole, Plug, ShieldCheck, UserRound, Wrench } from 'lucide-react';
import { ApiError, send } from './api';
import { LanguageControl } from './LanguageControl';
import { useLocale } from './locale';
import { productPreviews } from './productPreviews';
import { ThemeControl } from './ThemeControl';
import { useLoad } from './useLoad';

type Demo = { standalone?: string; erp?: string; presenterAccess: boolean };
type Presenter = { csrfToken: string; roles: string[] };
type Launch = { slug: string; workforce: boolean; path: string };

const platformLogin = '/anmelden?mode=workforce&returnTo=%2Fdemo';
const roleLink = (id: string) => '/demo#rolle-' + id;
const roles = {
  'standalone-admin': ['Unternehmensverwaltung', 'Termine planen, Aufträge zuweisen und Berichte freigeben.', Building2],
  'standalone-technician': ['Technik', 'Geplante Einsätze, Prüfdokumentation und Arbeitsberichte.', Wrench],
  'standalone-customer': ['Kundenportal', 'Leistungen anfragen, Termine bestätigen und Berichte abrufen.', UserRound],
  'erp-admin': ['ERP-Unternehmensverwaltung', 'Portal gestalten, Kundenkontakte verwalten und Anfragen nachverfolgen.', Building2],
  'erp-customer': ['ERP-Kundenportal', 'Anfragen senden, Rückmeldungen lesen und Dokumente aus dem ERP abrufen.', UserRound],
  'erp-prospect': ['Interessentenzugang', 'Eine Erstanfrage stellen und den Bearbeitungsstand verfolgen.', ClipboardList],
} as const;
type RoleId = keyof typeof roles;
const roleEnglish = {
  'standalone-admin': ['Company administration', 'Plan appointments, assign work and publish reports.'],
  'standalone-technician': ['Field service', 'Scheduled jobs, inspection records and work reports.'],
  'standalone-customer': ['Customer portal', 'Request services, confirm appointments and open reports.'],
  'erp-admin': ['ERP company administration', 'Configure the portal, manage contacts and track requests.'],
  'erp-customer': ['ERP customer portal', 'Submit requests, read replies and access documents from the ERP.'],
  'erp-prospect': ['Prospect access', 'Submit a first request and follow its status.'],
} as const;
const standaloneRoles: RoleId[] = ['standalone-admin', 'standalone-technician', 'standalone-customer'];
const erpRoles: RoleId[] = ['erp-admin', 'erp-customer', 'erp-prospect'];

const steps = [
  { title: 'TaskService vorstellen', duration: 1, short: true, text: 'TaskService verbindet Servicebetrieb, Technik und Kunden. Die Standalone Edition führt den Serviceprozess im Portal. Die ZIEMER ERP Edition ergänzt das ERP um einen Kundenkanal.' },
  { title: 'Plattformverwaltung zeigen', duration: 2, short: true, text: 'Öffnen Sie die Plattformübersicht. Zeigen Sie die aktiven Portale und wählen Sie ein Unternehmen. Zeigen Sie die getrennten Editionen und Portalzugänge.', href: '/plattform', action: 'Plattformverwaltung' },
  { title: 'Unternehmen und Branding', duration: 2, short: false, text: 'Öffnen Sie das Firmenprofil und das Branding. Vergleichen Sie Unternehmensname, Logo und Markenfarbe mit dem jeweiligen Kundenportal. In der ERP-Edition zeigt die Portalgestaltung auch die Anfragethemen.', href: roleLink('erp-admin'), action: 'ERP-Unternehmensverwaltung' },
  { title: 'Servicebetrieb und Technik', duration: 3, short: true, text: 'Öffnen Sie einen Servicevorgang. Zeigen Sie die Zuweisung und den geplanten Termin. Wechseln Sie zur Technik und zeigen Sie einen Einsatz und die Prüf- oder Arbeitsdokumentation.', href: roleLink('standalone-admin'), action: 'Standalone-Verwaltung' },
  { title: 'Als Bestandskunde anmelden', duration: 1, short: true, text: 'Öffnen Sie das ERP-Kundenkonto. Zeigen Sie den eigenen Verlauf und weisen Sie auf die getrennten Zugänge mehrerer Ansprechpartner hin.', href: roleLink('erp-customer'), action: 'ERP-Kundenportal' },
  { title: 'Serviceanfrage stellen', duration: 2, short: true, text: 'Wählen Sie ein Anfragethema und verwenden Sie als Beispiel eine Wartung im Technikraum. Öffnen Sie anschließend die vorbereitete Wartungsanfrage, um die ERP-Übergabe zu zeigen.', href: roleLink('erp-customer'), action: 'Als ERP-Kunde öffnen' },
  { title: 'ERP-Übernahme erklären', duration: 2, short: true, text: 'Das Portal ist das Postfach, das ERP der Arbeitsplatz. Der synthetische ERP-Connector holt die Anfrage ab und bestätigt die Übernahme. Die demo-eigene Installation zeigt die Übergabe. Sie ist als Simulation gekennzeichnet.', href: '#integration', action: 'ERP-Übergabe ansehen' },
  { title: 'ERP-Antwort und Status zeigen', duration: 2, short: true, text: 'Öffnen Sie die vorbereitete Wartungsanfrage. Zeigen Sie den Status „In Arbeit“ und die Nachricht zur Übernahme. Beides stammt aus der synthetischen ERP-Integration.', href: roleLink('erp-customer'), action: 'ERP-Kundenportal' },
  { title: 'Dokument sicher abrufen', duration: 2, short: true, text: 'Öffnen Sie die Wartungsrechnung im Bereich Dokumente. Der simulierte ERP-Relay liefert sie für den berechtigten Kundenkontakt aus.', href: roleLink('erp-customer'), action: 'Kundendokumente öffnen' },
  { title: 'Bestandskunden registrieren', duration: 2, short: false, text: 'Öffnen Sie die Registrierung mit Kundennummer und E-Mail-Adresse. Zeigen Sie in der Verwaltung, wo bestätigte Anträge geprüft und freigegeben werden. In der Demo wird keine externe E-Mail verschickt.', href: '#erp', action: 'Zur ERP-Demonstration' },
  { title: 'Interessenten prüfen und übernehmen', duration: 3, short: false, text: 'Öffnen Sie die Erstanfrage im Interessentenzugang. Zeigen Sie in der ERP-Verwaltung den Prüfstatus und anhand eines übernommenen Beispiels den Wechsel zum Bestandskundenzugang.', href: roleLink('erp-prospect'), action: 'Interessentenzugang' },
  { title: 'Nutzen zusammenfassen', duration: 3, short: true, text: 'Standalone verbindet Disposition, Technik und Kunden in einem Servicevorgang. Die ERP Edition gibt Kunden einen eigenen Kanal für Anfragen, Rückmeldungen und freigegebene Dokumente. Die betriebliche Bearbeitung bleibt im ERP.' },
];

const tourEnglish = [
  ['Introduce TaskService', 'TaskService connects service operations, field teams and customers. The Standalone Edition runs the service workflow in the portal. The ZIEMER ERP Edition gives the ERP a customer-facing channel.', ''],
  ['Show platform administration', 'Open the platform overview. Show the active portals and select a company. Show the editions and portal access.', 'Platform administration'],
  ['Company profile and branding', 'Open the company profile and branding settings. Compare the company name, logo and accent with its customer portal. In the ERP Edition, the portal editor also shows request topics.', 'ERP company administration'],
  ['Service operations and technicians', 'Open a service request. Show its assignment and appointment. Switch to field service and show the job and its inspection or work records.', 'Standalone administration'],
  ['Sign in as an existing customer', 'Open the ERP customer account. Show the request history and the separate accounts available to customer contacts.', 'ERP customer portal'],
  ['Submit a service request', 'Choose a topic and use maintenance in the plant room as an example. Open the prepared maintenance request to show the ERP handover.', 'Open as ERP customer'],
  ['Explain the ERP handover', 'The portal is the inbox. The ERP is where your team works. The simulated connector retrieves and acknowledges the request in the demo installation.', 'See the ERP handover'],
  ['Show the ERP reply and status', 'Open the prepared maintenance request. Show the In progress status and the acknowledgement message from the simulated ERP integration.', 'ERP customer portal'],
  ['Open a document', 'Open the maintenance invoice in Documents. The simulated ERP Relay serves it to the authorized customer contact.', 'Open customer documents'],
  ['Register existing customers', 'Open registration with a customer number and email address. Show where verified registrations are reviewed and approved. The demo holds outgoing email.', 'Explore the ERP Edition'],
  ['Review and convert prospects', 'Open the first request with prospect access. Show the review status in ERP company administration and how a converted contact becomes an existing customer.', 'Prospect access'],
  ['Recap the workflow', 'Standalone connects dispatch, field teams and customers in one service request. The ERP Edition provides a customer channel for requests, replies and approved documents. The team handles the work in the ERP.', ''],
] as const;

function tenantUrl(slug: string | undefined) {
  return slug && /^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(slug) ? '/unternehmen/' + encodeURIComponent(slug) : undefined;
}

export function DemoPage() {
  const lang = useLocale();
  const en = lang === 'en';
  const l = (de: string, english: string) => en ? english : de;
  const overview = useLoad<Demo>('/api/v1/demo');
  const presenter = useLoad<Presenter>(overview.data?.presenterAccess ? '/api/v1/platform/demo' : undefined);
  const [busy, setBusy] = useState<RoleId>();
  const [error, setError] = useState('');
  const [tour, setTour] = useState<'short' | 'full'>(() => {
    const requested = new URLSearchParams(location.search).get('tour') ?? sessionStorage.getItem('ts-demo-tour');
    return requested === '25' ? 'full' : 'short';
  });
  const [stepIndex, setStepIndex] = useState(() => {
    const saved = Number(sessionStorage.getItem('ts-demo-step'));
    return Number.isInteger(saved) && saved >= 0 && saved < steps.length ? saved : 0;
  });
  function chooseStep(index: number) {
    sessionStorage.setItem('ts-demo-step', String(index));
    setStepIndex(index);
  }
  function chooseTour(mode: 'short' | 'full') {
    sessionStorage.setItem('ts-demo-tour', mode === 'full' ? '25' : '10');
    setTour(mode);
    chooseStep(0);
  }
  const standalone = tenantUrl(overview.data?.standalone);
  const erp = tenantUrl(overview.data?.erp);
  const presenterSignedIn = !!presenter.data;

  async function enter(role: RoleId) {
    if (!presenter.data || busy) return;
    setBusy(role);
    setError('');
    try {
      const session = await send<Launch>('/api/v1/platform/demo/' + role, {}, presenter.data.csrfToken);
      const base = tenantUrl(session.slug);
      const workspace = role === 'standalone-technician' ? '/technik' : role.endsWith('-admin') ? '/betrieb' : '/konto';
      if (!base || session.path !== base + workspace)
        throw new Error('Der Demo-Arbeitsbereich konnte nicht geöffnet werden.');
      sessionStorage.setItem(session.workforce ? 'ts-demo-workforce' : 'ts-demo-customer', session.slug);
      location.assign(session.path);
    } catch (cause) {
      setError(cause instanceof ApiError && cause.status === 403
        ? l('Der Zugang konnte nicht bestätigt werden. Melden Sie sich im Präsentationszugang an und versuchen Sie es erneut.',
          'Presenter access could not be verified. Sign in as a presenter and try again.')
        : l('Diese Demo-Rolle ist derzeit nicht verfügbar. Öffnen Sie den gewünschten Arbeitsbereich über seine Anmeldung.',
          'This demo role is currently unavailable. Use the sign-in for the workspace you want to open.'));
      setBusy(undefined);
    }
  }

  function roleRows(ids: RoleId[], base?: string) {
    return <ul className="presentation-roles">{ids.map(id => {
      const [de, details, Icon] = roles[id];
      const [name, description] = en ? roleEnglish[id] : [de, details];
      const path = id === 'standalone-technician' ? '/technik' : id.endsWith('-admin') ? '/betrieb' : '/konto';
      const workforce = path !== '/konto';
      const directLogin = base ? '/api/v1/login?returnTo=' + encodeURIComponent(base + path) + (workforce ? '&mode=workforce' : '') : undefined;
      return <li key={id} id={'rolle-' + id}>
        <Icon size={20} aria-hidden/><div><strong>{name}</strong><p>{description}</p></div>
        {presenter.data?.roles.includes(id)
          ? <button type="button" className="presentation-role-action" disabled={!!busy}
              aria-label={en ? 'Open ' + name : name + ' öffnen'} onClick={() => void enter(id)}>{busy === id ? l('Öffnet …', 'Opening…') : l('Öffnen', 'Open')}<ArrowRight size={16} aria-hidden/></button>
          : directLogin ? <a className="presentation-role-action" href={directLogin} aria-label={en ? 'Sign in to ' + name : name + ' – zur Anmeldung'}>
              {l('Anmelden', 'Sign in')}<ArrowRight size={16} aria-hidden/></a> : <span className="presentation-role-unavailable">{l('Noch nicht eingerichtet', 'Setup pending')}</span>}
      </li>;
    })}</ul>;
  }

  const tourSteps = steps.map((step, index) => en ? {
    ...step, title: tourEnglish[index][0], text: tourEnglish[index][1], action: tourEnglish[index][2],
  } : step).filter(step => tour === 'full' || step.short).map((step, index) => ({
    ...step, minutes: tour === 'full' ? step.duration : index === 3 ? 2 : 1,
  }));
  const currentIndex = Math.min(stepIndex, tourSteps.length - 1);
  const current = tourSteps[currentIndex];
  const elapsed = tourSteps.slice(0, currentIndex).reduce((total, step) => total + step.minutes, 0);
  const totalTime = tourSteps.reduce((total, step) => total + step.minutes, 0);
  return <div className="presentation" lang={lang}>
    <a className="skip" href="#inhalt" onClick={event => {
      const main = document.getElementById('inhalt');
      if (!main) return;
      event.preventDefault();
      main.focus({preventScroll: true});
      main.scrollIntoView();
    }}>{l("Zum Inhalt", "Skip to content")}</a>
    <header className="presentation-top"><div className="presentation-frame">
      <a className="wordmark" href="/" aria-label="TaskService">taskservice<span>.</span></a>
      <nav aria-label={l("Demo-Navigation", "Demo navigation")}><a href="#editionen">{l("Editionen", "Editions")}</a><a href="#vorfuehrung">{l("Ablauf", "Walkthrough")}</a></nav>
      <ThemeControl/><LanguageControl/>
    </div></header>
    <main id="inhalt" tabIndex={-1}>
      <section className="presentation-masthead" aria-labelledby="demo-heading">
      <div className="presentation-frame presentation-hero">
        <div><p className="presentation-label">{l("Produktdemo · Fiktive Geschäftsdaten", "Product demo · Fictional business data")}</p>
          <h1 id="demo-heading">{l("TaskService live erleben", "Explore TaskService live")}</h1>
          <p>{l("Begleiten Sie eine Elektroprüfung vom Auftrag bis zum Bericht. Oder verfolgen Sie eine Serviceanfrage vom Kundenportal bis zur ERP-Rückmeldung.", "Follow an electrical inspection from assignment to report, or trace a service request from the customer portal to the ERP reply.")}</p>
          <div className="presentation-actions">
            <a className="primary" href="#editionen">{l("Edition auswählen ", "Choose an edition ")}<ArrowDown size={18} aria-hidden/></a>
            <a href="#vorfuehrung">{l("Geführte Präsentation ", "Guided walkthrough ")}<ArrowRight size={16} aria-hidden/></a>
          </div>
        </div>
        <aside className="presentation-access" id="praesentation" aria-label={l("Präsentationszugang", "Presenter access")}>
          <ShieldCheck size={26} aria-hidden/>
          <h2>{l("Präsentationszugang", "Presenter access")}</h2>
          <p>{presenterSignedIn
            ? l('Sie sind als Präsentator angemeldet. Öffnen Sie eine Rolle direkt aus der Editionsübersicht.', 'You are signed in as a presenter. Open a role from the edition overview.')
            : l('Öffnen Sie freigeschaltete Demo-Rollen mit Ihrem Plattformkonto und einem Code aus Ihrer Authenticator-App.',
              'Open the available demo roles with your platform account and a code from your authenticator app.')}</p>
          {presenterSignedIn
            ? <a href="/plattform">{l("Plattformverwaltung öffnen ", "Open platform administration ")}<ArrowRight size={16} aria-hidden/></a>
            : <a href={platformLogin}>{l("Als Präsentator anmelden ", "Sign in as presenter ")}<ArrowRight size={16} aria-hidden/></a>}
          {!presenterSignedIn && <a className="presentation-setup" href={platformLogin + '&setup=1'}>{l("Plattformzugang einrichten", "Set up platform access")}</a>}
        </aside>
      </div>
      </section>
      <div className="presentation-frame presentation-content">
      {(!overview.data && !overview.error) && <p role="status">{l("Demo-Verfügbarkeit wird geprüft …", "Checking demo availability…")}</p>}
      {overview.error && <p role="alert" className="notice">{l("Die interaktive Demo ist in dieser Umgebung derzeit nicht verfügbar.", "The interactive demo is currently unavailable in this environment.")}</p>}
      {presenter.error && ![403, 404].includes(presenter.status ?? 0) && <p role="alert" className="notice">{l("Der Präsentationszugang konnte nicht geprüft werden.", "Presenter access could not be verified.")}</p>}
      {error && <p role="alert" className="notice">{error}</p>}
      <section id="editionen" aria-labelledby="editions-title">
        <h2 id="editions-title">{l("Zwei Editionen im Einsatz", "Explore both editions")}</h2>
        <div className="presentation-editions">
          <article id="standalone" className="presentation-edition">
            <header><span className="presentation-icon"><Wrench size={24} aria-hidden/></span>
              <p className="presentation-label">{l("Eigenständiges Servicemanagement", "Independent service management")}</p><h3>Standalone Edition</h3>
              <p>{l("Eine Elektroprüfung vom Kundenwunsch über die Einsatzplanung bis zum veröffentlichten Prüfbericht begleiten.", "Follow an electrical inspection from the first request through dispatch to the published report.")}</p></header>
            <figure className="presentation-preview"><img src={productPreviews.company} height="450" width="720" loading="lazy"
              alt={l("Serviceübersicht in der Standalone-Verwaltung mit fiktiven Vorgängen", "Standalone administration with fictional service requests")}/></figure>
            {roleRows(standaloneRoles, standalone)}
            {standalone && <a className="presentation-secondary" href={standalone}>{l("Serviceportal ansehen ", "View the service portal ")}<ArrowRight size={17} aria-hidden/></a>}
          </article>
          <article id="erp" className="presentation-edition">
            <header><span className="presentation-icon"><Plug size={24} aria-hidden/></span>
              <p className="presentation-label">{l("Integriertes Kundenportal", "Integrated customer portal")}</p><h3>ZIEMER ERP Edition</h3>
              <p>{l("Eine Wartungsanfrage einreichen, die Antwort aus der simulierten ERP-Installation lesen und ein freigegebenes Dokument abrufen.", "Submit a maintenance request, read the reply from the simulated ERP installation and open a shared document.")}</p></header>
            <figure className="presentation-preview"><img src={productPreviews.erp} height="450" width="720" loading="lazy"
              alt={l("ERP-Unternehmensverwaltung mit Synchronisierungsstatus für fiktive Vorgänge", "ERP company administration with synchronization status for fictional requests")}/></figure>
            {roleRows(erpRoles, erp)}
            {erp && <div className="presentation-edition-links">
              <a className="presentation-secondary" href={erp}>{l("Kundenportal ansehen ", "View the customer portal ")}<ArrowRight size={17} aria-hidden/></a>
              <a className="presentation-secondary" href={erp + '/kundenregistrierung'}>{l("Registrierung für Bestandskunden ", "Existing customer registration ")}<ArrowRight size={17} aria-hidden/></a>
            </div>}
          </article>
        </div>
      </section>
      <section id="integration" className="presentation-integration" aria-labelledby="integration-title">
        <div><p className="presentation-label">{l("Synthetische ERP-Integration", "Simulated ERP integration")}</p>
          <h2 id="integration-title">{l("Das Portal ist das Postfach, das ERP der Arbeitsplatz.", "The portal is the inbox. The ERP is where your team works.")}</h2>
          <p>{l("Die Demo verwendet eine simulierte ERP-Installation und einen simulierten ERP-Relay. Für einen Anschluss an das ZIEMER ERP müssen Schnittstellen und Datenfreigaben mit dem Partner abgestimmt werden.", "The demo uses a simulated ERP installation and ERP Relay. Connecting to the ZIEMER ERP requires agreement on interfaces and data access with the partner.")}</p></div>
        <ol>
          <li><ClipboardList size={21} aria-hidden/><span><strong>{l("Anfrage im Portal", "Request in the portal")}</strong>{l("Der Kunde meldet eine Wartung im Technikraum.", "The customer requests maintenance in the plant room.")}</span></li>
          <li><Plug size={21} aria-hidden/><span><strong>{l("Übernahme im ERP", "Handover to the ERP")}</strong>{l("Der Connector holt die Anfrage ab und meldet Bearbeitungsstatus und Antwort zurück.", "The connector retrieves the request and returns its status and reply.")}</span></li>
          <li><FileText size={21} aria-hidden/><span><strong>{l("Dokument im Kundenkonto", "Document in the customer account")}</strong>{l("Der berechtigte Ansprechpartner ruft die Rechnung über den Relay ab.", "The authorized contact opens the invoice through the Relay.")}</span></li>
        </ol>
      </section>
      <section id="vorfuehrung" className="presentation-walkthrough" aria-labelledby="walkthrough-title">
        <h2 id="walkthrough-title">{l("Geführte Präsentation", "Guided walkthrough")}</h2>
        <div className="presentation-tour-controls" role="group" aria-label={l("Präsentationsdauer", "Presentation duration")}>
          <button type="button" aria-pressed={tour === 'short'} onClick={() => chooseTour('short')}><Clock3 size={17} aria-hidden/>{l(" 10 Minuten", " 10 minutes")}</button>
          <button type="button" aria-pressed={tour === 'full'} onClick={() => chooseTour('full')}><Clock3 size={17} aria-hidden/>{l(" 25 Minuten", " 25 minutes")}</button>
        </div>
        <div className="presentation-tour">
          <div className="presentation-tour-detail" aria-live="polite">
            <div className="presentation-tour-heading">
              <p className="presentation-label">{en ? 'Step' : 'Schritt'} {currentIndex + 1} {en ? 'of' : 'von'} {tourSteps.length}</p>
              <span>{elapsed}–{elapsed + current.minutes} Min.</span>
            </div>
            <progress max={totalTime} value={elapsed + current.minutes} aria-label={l("Zeit im Präsentationsablauf", "Walkthrough timing")}/>
            <h3>{current.title}</h3>
            <p>{current.text}</p>
            {current.href && <a className="presentation-tour-action" href={current.href}>{current.action}<ArrowRight size={17} aria-hidden/></a>}
          </div>
          <div className="presentation-tour-nav" role="group" aria-label={l("Präsentationsschritte", "Walkthrough steps")}>
            <button type="button" disabled={currentIndex === 0} onClick={() => chooseStep(currentIndex - 1)}><ChevronLeft size={17} aria-hidden/>{l("Zurück", "Back")}</button>
            <button type="button" disabled={currentIndex === tourSteps.length - 1} onClick={() => chooseStep(currentIndex + 1)}>{l("Weiter", "Next")}<ChevronRight size={17} aria-hidden/></button>
          </div>
          <ol className="presentation-steps">{tourSteps.map((step, index) => <li key={step.title}>
            <button type="button" aria-current={index === currentIndex ? 'step' : undefined} onClick={() => chooseStep(index)}>
              <span>{step.title}</span><small>{step.minutes} Min.</small>
            </button>
          </li>)}</ol>
        </div>
      </section>
      </div>
    </main>
    <footer className="presentation-footer"><div className="presentation-frame">
      <a href="/"><ArrowLeft size={17} aria-hidden/>{l(" Zur TaskService-Startseite", " TaskService homepage")}</a>
      <a href="/demo-datenschutz"><LockKeyhole size={17} aria-hidden/>{l(" Demo-Datenschutz", " Demo privacy")}</a>
    </div></footer>
  </div>;
}
