import { useState } from 'react';
import { ArrowDown, ArrowLeft, ArrowRight, Building2, ChevronLeft, ChevronRight, ClipboardList, Clock3, FileText, LockKeyhole, Plug, ShieldCheck, UserRound, Wrench } from 'lucide-react';
import { ApiError, send } from './api';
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

function tenantUrl(slug: string | undefined) {
  return slug && /^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(slug) ? '/unternehmen/' + encodeURIComponent(slug) : undefined;
}

export function DemoPage() {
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
        ? 'Der Zugang konnte nicht bestätigt werden. Melden Sie sich im Präsentationszugang an und versuchen Sie es erneut.'
        : 'Diese Demo-Rolle ist derzeit nicht verfügbar. Öffnen Sie den gewünschten Arbeitsbereich über seine Anmeldung.');
      setBusy(undefined);
    }
  }

  function roleRows(ids: RoleId[], base?: string) {
    return <ul className="presentation-roles">{ids.map(id => {
      const [name, description, Icon] = roles[id];
      const path = id === 'standalone-technician' ? '/technik' : id.endsWith('-admin') ? '/betrieb' : '/konto';
      const workforce = path !== '/konto';
      const directLogin = base ? '/api/v1/login?returnTo=' + encodeURIComponent(base + path) + (workforce ? '&mode=workforce' : '') : undefined;
      return <li key={id} id={'rolle-' + id}>
        <Icon size={20} aria-hidden/><div><strong>{name}</strong><p>{description}</p></div>
        {presenter.data?.roles.includes(id)
          ? <button type="button" className="presentation-role-action" disabled={!!busy}
              aria-label={name + ' öffnen'} onClick={() => void enter(id)}>{busy === id ? 'Öffnet …' : 'Öffnen'}<ArrowRight size={16} aria-hidden/></button>
          : directLogin ? <a className="presentation-role-action" href={directLogin} aria-label={name + ' – zur Anmeldung'}>
              Anmelden<ArrowRight size={16} aria-hidden/></a> : <span className="presentation-role-unavailable">Noch nicht eingerichtet</span>}
      </li>;
    })}</ul>;
  }

  const tourSteps = steps.filter(step => tour === 'full' || step.short).map((step, index) => ({
    ...step, minutes: tour === 'full' ? step.duration : index === 3 ? 2 : 1,
  }));
  const currentIndex = Math.min(stepIndex, tourSteps.length - 1);
  const current = tourSteps[currentIndex];
  const elapsed = tourSteps.slice(0, currentIndex).reduce((total, step) => total + step.minutes, 0);
  const totalTime = tourSteps.reduce((total, step) => total + step.minutes, 0);
  return <div className="presentation" lang="de">
    <a className="skip" href="#inhalt" onClick={event => {
      const main = document.getElementById('inhalt');
      if (!main) return;
      event.preventDefault();
      main.focus({preventScroll: true});
      main.scrollIntoView();
    }}>Zum Inhalt</a>
    <header className="presentation-top"><div className="presentation-frame">
      <a className="wordmark" href="/" aria-label="TaskService">taskservice<span>.</span></a>
      <nav aria-label="Demo-Navigation"><a href="#editionen">Editionen</a><a href="#vorfuehrung">Ablauf</a></nav>
      <ThemeControl/>
    </div></header>
    <main id="inhalt" tabIndex={-1}>
      <section className="presentation-masthead" aria-labelledby="demo-heading">
      <div className="presentation-frame presentation-hero">
        <div><p className="presentation-label">Produktdemo · Fiktive Geschäftsdaten</p>
          <h1 id="demo-heading">TaskService live erleben</h1>
          <p>Begleiten Sie eine Elektroprüfung vom Auftrag bis zum Bericht. Oder verfolgen Sie eine Serviceanfrage vom Kundenportal bis zur ERP-Rückmeldung.</p>
          <div className="presentation-actions">
            <a className="primary" href="#editionen">Edition auswählen <ArrowDown size={18} aria-hidden/></a>
            <a href="#vorfuehrung">Geführte Präsentation <ArrowRight size={16} aria-hidden/></a>
          </div>
        </div>
        <aside className="presentation-access" id="praesentation" aria-label="Präsentationszugang">
          <ShieldCheck size={26} aria-hidden/>
          <h2>Präsentationszugang</h2>
          <p>{presenterSignedIn ? 'Sie sind als Präsentator angemeldet. Öffnen Sie eine Rolle direkt aus der Editionsübersicht.'
            : 'Öffnen Sie freigeschaltete Demo-Rollen mit Ihrem Plattformkonto und einem Code aus Ihrer Authenticator-App.'}</p>
          {presenterSignedIn
            ? <a href="/plattform">Plattformverwaltung öffnen <ArrowRight size={16} aria-hidden/></a>
            : <a href={platformLogin}>Als Präsentator anmelden <ArrowRight size={16} aria-hidden/></a>}
          {!presenterSignedIn && <a className="presentation-setup" href={platformLogin + '&setup=1'}>Plattformzugang einrichten</a>}
        </aside>
      </div>
      </section>
      <div className="presentation-frame presentation-content">
      {(!overview.data && !overview.error) && <p role="status">Demo-Verfügbarkeit wird geprüft …</p>}
      {overview.error && <p role="alert" className="notice">Die interaktive Demo ist in dieser Umgebung derzeit nicht verfügbar.</p>}
      {presenter.error && ![403, 404].includes(presenter.status ?? 0) && <p role="alert" className="notice">Der Präsentationszugang konnte nicht geprüft werden.</p>}
      {error && <p role="alert" className="notice">{error}</p>}
      <section id="editionen" aria-labelledby="editions-title">
        <h2 id="editions-title">Zwei Editionen im Einsatz</h2>
        <div className="presentation-editions">
          <article id="standalone" className="presentation-edition">
            <header><span className="presentation-icon"><Wrench size={24} aria-hidden/></span>
              <p className="presentation-label">Eigenständiges Servicemanagement</p><h3>Standalone Edition</h3>
              <p>Eine Elektroprüfung vom Kundenwunsch über die Einsatzplanung bis zum veröffentlichten Prüfbericht begleiten.</p></header>
            <figure className="presentation-preview"><img src="/assets/product/company.webp" height="450" width="720" loading="lazy"
              alt="Serviceübersicht in der Standalone-Verwaltung mit fiktiven Vorgängen"/></figure>
            {roleRows(standaloneRoles, standalone)}
            {standalone && <a className="presentation-secondary" href={standalone}>Serviceportal ansehen <ArrowRight size={17} aria-hidden/></a>}
          </article>
          <article id="erp" className="presentation-edition">
            <header><span className="presentation-icon"><Plug size={24} aria-hidden/></span>
              <p className="presentation-label">Integriertes Kundenportal</p><h3>ZIEMER ERP Edition</h3>
              <p>Eine Wartungsanfrage einreichen, die Antwort aus der simulierten ERP-Installation lesen und ein freigegebenes Dokument abrufen.</p></header>
            <figure className="presentation-preview"><img src="/assets/product/erp.webp" height="450" width="720" loading="lazy"
              alt="ERP-Kundenkonto mit einer fiktiven Wartungsanfrage und freigegebenen Dokumenten"/></figure>
            {roleRows(erpRoles, erp)}
            {erp && <div className="presentation-edition-links">
              <a className="presentation-secondary" href={erp}>Kundenportal ansehen <ArrowRight size={17} aria-hidden/></a>
              <a className="presentation-secondary" href={erp + '/kundenregistrierung'}>Registrierung für Bestandskunden <ArrowRight size={17} aria-hidden/></a>
            </div>}
          </article>
        </div>
      </section>
      <section id="integration" className="presentation-integration" aria-labelledby="integration-title">
        <div><p className="presentation-label">Synthetische ERP-Integration</p>
          <h2 id="integration-title">Das Portal ist das Postfach, das ERP der Arbeitsplatz.</h2>
          <p>Die Demo verwendet eine simulierte ERP-Installation und einen simulierten ERP-Relay. Für einen Anschluss an das ZIEMER ERP müssen Schnittstellen und Datenfreigaben mit dem Partner abgestimmt werden.</p></div>
        <ol>
          <li><ClipboardList size={21} aria-hidden/><span><strong>Anfrage im Portal</strong>Der Kunde meldet eine Wartung im Technikraum.</span></li>
          <li><Plug size={21} aria-hidden/><span><strong>Übernahme im ERP</strong>Der Connector holt die Anfrage ab und meldet Bearbeitungsstatus und Antwort zurück.</span></li>
          <li><FileText size={21} aria-hidden/><span><strong>Dokument im Kundenkonto</strong>Der berechtigte Ansprechpartner ruft die Rechnung über den Relay ab.</span></li>
        </ol>
      </section>
      <section id="vorfuehrung" className="presentation-walkthrough" aria-labelledby="walkthrough-title">
        <h2 id="walkthrough-title">Geführte Präsentation</h2>
        <div className="presentation-tour-controls" role="group" aria-label="Präsentationsdauer">
          <button type="button" aria-pressed={tour === 'short'} onClick={() => chooseTour('short')}><Clock3 size={17} aria-hidden/> 10 Minuten</button>
          <button type="button" aria-pressed={tour === 'full'} onClick={() => chooseTour('full')}><Clock3 size={17} aria-hidden/> 25 Minuten</button>
        </div>
        <div className="presentation-tour">
          <div className="presentation-tour-detail" aria-live="polite">
            <div className="presentation-tour-heading">
              <p className="presentation-label">Schritt {currentIndex + 1} von {tourSteps.length}</p>
              <span>{elapsed}–{elapsed + current.minutes} Min.</span>
            </div>
            <progress max={totalTime} value={elapsed + current.minutes} aria-label="Zeit im Präsentationsablauf"/>
            <h3>{current.title}</h3>
            <p>{current.text}</p>
            {current.href && <a className="presentation-tour-action" href={current.href}>{current.action}<ArrowRight size={17} aria-hidden/></a>}
          </div>
          <div className="presentation-tour-nav" role="group" aria-label="Präsentationsschritte">
            <button type="button" disabled={currentIndex === 0} onClick={() => chooseStep(currentIndex - 1)}><ChevronLeft size={17} aria-hidden/>Zurück</button>
            <button type="button" disabled={currentIndex === tourSteps.length - 1} onClick={() => chooseStep(currentIndex + 1)}>Weiter<ChevronRight size={17} aria-hidden/></button>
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
      <a href="/"><ArrowLeft size={17} aria-hidden/> Zur TaskService-Startseite</a>
      <a href="/demo-datenschutz"><LockKeyhole size={17} aria-hidden/> Demo-Datenschutz</a>
    </div></footer>
  </div>;
}
