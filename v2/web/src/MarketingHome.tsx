import { useState } from 'react';
import { ArrowDown, ArrowRight, ArrowUpRight, Building2, CalendarDays, ClipboardList, FileCheck2, Gauge, LockKeyhole, Network, Plug, ShieldCheck, UserRound, Wrench } from 'lucide-react';
import { productPreviews } from './productPreviews';
import { ThemeControl } from './ThemeControl';
import { LanguageControl } from './LanguageControl';
import { useLocale } from './locale';
import { useLoad } from './useLoad';
import type { Session } from './api';

const roles = [
  { id: 'company', icon: Building2, de: ['Servicebetrieb', 'Disposition, Aufträge und Freigaben'], en: ['Service company', 'Dispatch, jobs and approvals'] },
  { id: 'technician', icon: Wrench, de: ['Technik', 'Einsätze, Messungen und Berichte'], en: ['Field service', 'Jobs, measurements and reports'] },
  { id: 'customer', icon: UserRound, de: ['Kundenportal', 'Anfragen, Termine und Dokumente'], en: ['Customer portal', 'Requests, appointments and documents'] },
  { id: 'platform', icon: ShieldCheck, de: ['Plattform', 'Unternehmen und Konfiguration'], en: ['Platform', 'Companies and configuration'] },
] as const;

function Wordmark({href}: {href: string}) {
  return <a className="wordmark" href={href} aria-label="TaskService">taskservice<span>.</span></a>;
}

export function MarketingHome() {
  const lang = useLocale();
  const l = (de: string, en: string) => lang === 'de' ? de : en;
  const {data: session, error: sessionError} = useLoad<Session>('/api/v1/session');
  const [selected, setSelected] = useState(0);
  const active = roles[selected];
  const demo = session?.demo && session.demoTenant && /^[a-z0-9][a-z0-9-]{0,62}$/.test(session.demoTenant)
    ? '/unternehmen/' + encodeURIComponent(session.demoTenant) : '';
  const links = ['/demo#rolle-standalone-admin', '/demo#rolle-standalone-technician', '/demo#rolle-standalone-customer', '/demo#praesentation'];
  const steps = [
    {icon: ClipboardList, title: l('Anfrage', 'Request'), detail: l('Leistung wählen und Vorhaben beschreiben.', 'Choose a service and describe the job.')},
    {icon: CalendarDays, title: l('Disposition', 'Dispatch'), detail: l('Auftrag einplanen und Fachkraft zuweisen.', 'Schedule work and assign a technician.')},
    {icon: Wrench, title: l('Einsatz', 'Field work'), detail: l('Termin, Tätigkeit und Nachweise erfassen.', 'Record the appointment, work and evidence.')},
    {icon: Gauge, title: l('Prüfung', 'Inspection'), detail: l('Messwerte dokumentieren und fachlich prüfen.', 'Document measurements and review the evidence.')},
    {icon: FileCheck2, title: l('Freigabe', 'Publication'), detail: l('Freigegebene Dokumente zur Verfügung stellen.', 'Make approved documents available.')},
  ];
  return <div className="product-site">
    <a className="skip" href="#inhalt" onClick={event => {
      const main = document.getElementById('inhalt');
      if (!main) return;
      event.preventDefault(); main.focus({preventScroll:true}); main.scrollIntoView({block:'start'});
    }}>{l('Zum Inhalt', 'Skip to content')}</a>
    <header className="product-header"><div className="product-frame product-header-inner">
      <Wordmark href="/"/>
      <nav aria-label={l('Produktnavigation', 'Product navigation')} className="product-nav">
        <a href="#editionen">{l('Editionen', 'Editions')}</a><a href="#ablauf">{l('Ablauf', 'Workflow')}</a><a href="#arbeitsbereiche">{l('Arbeitsbereiche', 'Workspaces')}</a><a href="#technik">{l('Technik', 'Technology')}</a>
      </nav>
      <div className="product-controls"><ThemeControl/><LanguageControl/><a className="product-nav-cta" href="/demo">{l('Demo ansehen', 'View demo')} <ArrowUpRight size={16} aria-hidden/></a></div>
    </div></header>
    <main id="inhalt" className="product-main" tabIndex={-1}>
      <section className="product-hero"><div className="product-frame product-hero-inner">
        <div className="product-hero-copy">
          <p className="product-kicker"><span/>{l('Serviceplattform für Elektrofachbetriebe', 'Service platform for electrical contractors')}</p>
          <h1>{l('Elektroservice.', 'Electrical service.')}<br/><em>{l('Vom ersten Kontakt bis zur Freigabe.', 'From first contact to approval.')}</em></h1>
          <p className="product-intro">{l('Planen Sie Einsätze, dokumentieren Sie Prüfungen und geben Sie Berichte im Kundenportal frei. Eigenständig oder als Kundenportal für Ihr ERP.', 'Schedule field work, document inspections and publish reports to the customer portal. Run it independently or connect it to your ERP.')}</p>
          <div className="product-actions"><a className="primary" href="/demo">{l('Interaktive Demo entdecken', 'Explore interactive demo')}<ArrowRight size={19} aria-hidden/></a><a href="#editionen" className="product-secondary">{l('Editionen vergleichen', 'Compare editions')} <ArrowDown size={16} aria-hidden/></a></div>
        </div>
        <div className="product-showcase">
          <div className="product-showcase-label"><span><span className="product-live-dot"/>{l('Einblick in die Anwendung', 'Inside the application')}</span><span>{l('Testdaten · DE', 'Sample data · DE')}</span></div>
          <div className="product-screen" aria-live="polite">
            <div className="product-screen-top"><active.icon size={16} aria-hidden/><strong>{active[lang][0]}</strong></div>
            <img key={active.id} src={productPreviews[active.id]} width="720" height="450" alt={l('Originalansicht: ', 'Actual application view: ') + active[lang][0]} fetchPriority="high"/>
          </div>
          <div className="product-screen-picker" aria-label={l('Anwendungsansicht auswählen', 'Select application view')}>{roles.map((role, i) => <button key={role.id} type="button" aria-pressed={selected === i} onClick={() => setSelected(i)}><role.icon size={17} aria-hidden/><span>{role[lang][0]}</span></button>)}</div>
          <div className="product-screen-detail"><span>{active[lang][1]}</span></div>
        </div>
      </div></section>
      <section className="product-editions" id="editionen" aria-labelledby="product-editions-title">
        <div className="product-frame">
          <div className="product-section-heading">
            <h2 id="product-editions-title">{l('Zwei Editionen für Ihren Servicebetrieb', 'Two editions for your service operations')}</h2>
            <p>{l('Wählen Sie, wo Ihr Team die Aufträge bearbeitet.', 'Choose where your team manages service work.')}</p>
          </div>
          <div className="product-edition-grid">
            <article>
              <Wrench size={24} aria-hidden/><h3>Standalone Edition</h3>
              <p>{l('Von der Anfrage bis zum Prüfprotokoll arbeitet Ihr Team in TaskService.', 'Your team works in TaskService from request to inspection report.')}</p>
              <ul><li>{l('Aufträge planen und Fachkräfte zuweisen', 'Schedule work and assign technicians')}</li>
                <li>{l('Einsätze und Prüfungen mobil dokumentieren', 'Document field work and inspections on mobile')}</li>
                <li>{l('Berichte prüfen und im Kundenportal freigeben', 'Review and publish reports to the customer portal')}</li></ul>
              <a href="/demo#standalone">{l('Standalone ansehen', 'Explore Standalone')}<ArrowUpRight size={17} aria-hidden/></a>
            </article>
            <article>
              <Plug size={24} aria-hidden/><h3>ZIEMER ERP Edition</h3>
              <p>{l('Das Kundenportal sammelt Anfragen. Ihr Team bearbeitet sie im ERP.', 'The customer portal collects requests. Your team handles them in the ERP.')}</p>
              <ul><li>{l('Kundenorganisationen und Ansprechpartner verwalten', 'Manage customer organizations and contacts')}</li>
                <li>{l('Anfragen und Bearbeitungsstände mit dem ERP abgleichen', 'Synchronize requests and status updates with the ERP')}</li>
                <li>{l('Freigegebene ERP-Dokumente im Portal abrufen', 'Retrieve approved ERP documents from the portal')}</li></ul>
              <a href="/demo#erp">{l('ERP Edition ansehen', 'Explore ERP Edition')}<ArrowUpRight size={17} aria-hidden/></a>
            </article>
          </div>
        </div>
      </section>
      <section className="product-flow" id="ablauf" aria-labelledby="flow-title"><div className="product-frame">
        <div className="product-section-heading"><div><p className="product-kicker">{l('Der Serviceprozess', 'Service process')}</p><h2 id="flow-title">{l('Ein Vorgang. Klare Übergaben.', 'One job. Clear handovers.')}</h2></div><p>{l('Alle Beteiligten arbeiten an demselben Servicevorgang – mit den Informationen und Aktionen, die zu ihrer Rolle gehören.', 'Every participant works on the same service request, with the information and actions appropriate to their role.')}</p></div>
        <ol className="product-steps">{steps.map((step, i) => <li key={step.title}><div className="product-step-icon"><step.icon size={24} aria-hidden/><span>{String(i + 1).padStart(2, '0')}</span></div><h3>{step.title}</h3><p>{step.detail}</p></li>)}</ol>
      </div></section>
      <section className="product-workspaces" id="arbeitsbereiche" aria-labelledby="workspace-title"><div className="product-frame">
        <div className="product-section-heading"><div><p className="product-kicker">{l('Rollen und Verantwortung', 'Roles and ownership')}</p><h2 id="workspace-title">{l('Für jeden die passende Oberfläche.', 'The right workspace for every role.')}</h2></div><p>{l('Ein System für den Betrieb – vier spezialisierte Arbeitsbereiche für den Alltag.', 'One system for the company, four specialized workspaces for daily work.')}</p></div>
        <div className="product-role-grid">{roles.map((role) => <article key={role.id} className="product-role"><div><role.icon aria-hidden size={24}/><h3>{role[lang][0]}</h3><p>{role[lang][1]}</p></div><img loading="lazy" src={productPreviews[role.id]} width="720" height="450" alt={l('Testansicht: ', 'Test view: ') + role[lang][0]}/></article>)}</div>
      </div></section>
      <section className="product-detail" id="technik" aria-labelledby="technology-title"><div className="product-frame">
        <div className="product-section-heading"><div><p className="product-kicker">{l('Für Elektrofachbetriebe', 'For electrical contractors')}</p><h2 id="technology-title">{l('Technik, die den Arbeitsalltag versteht.', 'Technology designed for the working day.')}</h2></div><p>{l('Von der Anlage bis zum Dokument: die fachliche Arbeit bleibt nachvollziehbar, und der Betrieb behält die Kontrolle.', 'From asset to document: technical work remains traceable, while the company retains control.')}</p></div>
        <div className="product-capabilities">
          <article><Gauge size={28} aria-hidden/><h3>{l('Elektroprüfung & Dokumentation', 'Electrical inspection & documentation')}</h3><p>{l('Anlagenregister, Prüfszenarien, Messwerte, Geräte und Qualifikationen. Freigabe und Veröffentlichung bleiben getrennte Arbeitsschritte.', 'Asset records, inspection scenarios, readings, instruments and qualifications. Review and publication remain separate steps.')}</p></article>
          <article><Building2 size={28} aria-hidden/><h3>White Label</h3><p>{l('Das Kundenportal des eigenen Betriebs: Branding, Leistungskatalog und Anfrageformulare. Unternehmensspezifische Funktionen und Rollen lassen sich konfigurieren.', 'Your company’s customer portal: branding, service catalog and request forms. Company-specific features and roles can be configured.')}</p></article>
          <article><LockKeyhole size={28} aria-hidden/><h3>{l('Mandanten & Zugriffsrechte', 'Tenants & access rights')}</h3><p>{l('Getrennte Unternehmensdaten, rollenbezogene Zugriffe und Prüfpfade. Kunden erhalten nur die für sie veröffentlichten Dokumente.', 'Separate company data, role-specific access and audit trails. Customers receive only documents published for them.')}</p></article>
          <article><Network size={28} aria-hidden/><h3>{l('Offene Integrationsarchitektur', 'Open integration architecture')}</h3><p>{l('Versionierte Schnittstellen und signierte Ereignisse für autorisierte Anbindungen. Eine konkrete SCC-Anbindung setzt die offiziellen Schnittstellen und abgestimmte Datenverantwortung voraus.', 'Versioned interfaces and signed events for authorized connections. SCC integration requires official interfaces and agreed data ownership.')}</p></article>
        </div>
      </div></section>
      <section className="product-demo" id="demo" aria-labelledby="demo-title"><div className="product-frame product-demo-inner"><div><p className="product-kicker">{l('Live erleben', 'Explore live')}</p><h2 id="demo-title">{l('TaskService im Einsatz.', 'TaskService in action.')}</h2><p>{l('Entdecken Sie beide Editionen und die dazugehörigen Rollen in der Präsentationsumgebung mit fiktiven Geschäftsdaten.', 'Explore both editions and their roles in the presentation environment with fictional business data.')}</p></div>
        <div className="product-demo-links">{demo ? roles.map((role,i) => <a key={role.id} href={links[i]}><role.icon size={22} aria-hidden/><span><strong>{role[lang][0]}</strong><small>{role[lang][1]}</small></span><ArrowUpRight size={18} aria-hidden/></a>) : <p role="status">{!session && !sessionError ? l('Demo-Verfügbarkeit wird geprüft …', 'Checking demo availability…') : l('Die interaktive Demo ist in dieser Umgebung nicht verfügbar.', 'The interactive demo is not available in this environment.')}</p>}</div>
      </div></section>
    </main>
    <footer className="product-footer"><div className="product-frame product-footer-inner"><div><Wordmark href="/"/><p>{l('Serviceplattform für Elektrofachbetriebe', 'Service platform for electrical contractors')}</p></div><nav aria-label={l('Weitere Informationen', 'Further information')}><a href="#ablauf">{l('Ablauf', 'Workflow')}</a><a href="#arbeitsbereiche">{l('Arbeitsbereiche', 'Workspaces')}</a><a href="/demo">Demo</a>{demo && <a href="/demo-datenschutz">{l('Demo-Datenschutz', 'Demo privacy')}</a>}</nav><small>{l('TaskService Produktdemonstration', 'TaskService product demonstration')}</small></div></footer>
  </div>;
}
