import { PlatformSystemStatus } from './PlatformSystemStatus';
import { createContext, useContext, useEffect, useRef, useState } from 'react';
import type { FormEvent, ReactNode } from 'react';
import { ApiError, send, sessionUrl, uploadInvoice } from './api';
import type { Company, Detail, InvoiceItem, InvoiceVersion, ProspectState, ReportView, RequestPriority, RequestRow, Session } from './api';
import { Activity, ArrowLeft, Building2, CalendarDays, ChevronRight, ClipboardList, FileText, History, LayoutDashboard, LockKeyhole, LogOut, MessagesSquare, Plug, Plus, Receipt, ShieldCheck, UploadCloud, UserRound, UsersRound } from 'lucide-react';
import { CustomerHeader, CustomerHome, CustomerNav, Wordmark } from './CustomerPortal';
import type { ServiceCategory } from './CustomerPortal';
import { useLoad } from './useLoad';
import { useConversation } from './useConversation';
import { navigationForRole, resolveWorkspaceAccess } from './workspaceAccess';
import { SearchableSelect } from './SearchableSelect';
import { useLocale, textFor, currentLocale } from './locale';
import { ThemeControl } from './ThemeControl';
import { DemoNavigation } from './DemoNavigation';
import { InspectionPanel } from './InspectionPanel';
import { InspectionPublicationPanel } from './InspectionPublicationPanel';
import { InstrumentRegister } from './InstrumentRegister';
import { QualificationRegister } from './QualificationRegister';
import { InspectionSchedules } from './InspectionSchedules';
import { LanguageControl } from './LanguageControl';
import { useOwnerLocale } from './ownerLocale';
import { AssetPassport, AssetRegister } from './AssetRegister';
import { WorkspaceSearch } from './WorkspaceSearch';
import { DispatchCalendar } from './DispatchCalendar';
import { slotAvailabilityLabel } from './WorkingAvailability';
import { PolicyCenter, plans } from './PolicyCenter';
import { CompanyFeatures } from './CompanyFeatures';
import { ErpProspectPanel, ErpProspectSettings, prospectLabel, prospectStates } from './ErpProspects';
import { ErpDocuments, ErpSelfRegistration, ErpVisibilitySettings } from './ErpStageTwo';
import { ErpPortalEditor } from './ErpPortalEditor';
import { CompanyEdition } from './CompanyEdition';
import { ErpRegistration } from './ErpRegistration';
import { CompanyLogoEditor } from './CompanyLogoEditor';
import { CompanyDomains } from './CompanyDomains';
import { NativeLogin } from './NativeLogin';
import { CustomerSessions, ErpAccessLanding, ErpCustomerManagement, ErpTenantSwitcher } from './ErpOnboarding';
import { NotificationPreferences } from './NotificationPreferences';
import { MailRecovery } from './MailRecovery';
import { OutboundRecovery } from './OutboundRecovery';
import { IntegrationMappings } from './IntegrationMappings';
import { CustomerPrivacyCases, CompanyPrivacyCases } from './PrivacyCases';
import { WorkPhotos } from './WorkPhotos';
import { clearPushNotifications } from './PushPreferences';
import { AcceptInvitation, InitialAdminSetup, Team } from './Team';

const states: Record<string, string> = {
  received: 'Eingegangen', verified: 'Bestätigt', under_review: 'In Prüfung',
  triage: 'In Prüfung', assigned: 'Zugewiesen', scheduled: 'Termin vereinbart',
  awaiting_customer: 'Rückfrage offen', in_progress: 'In Arbeit',
  completed: 'Erledigt', cancelled: 'Storniert',
  planned: 'Anfahrt geplant', departed: 'Unterwegs', delayed: 'Verspätet', arrived: 'Vor Ort',
};
const actions: Record<string, string> = {
  triage: 'Prüfung beginnen', request_information: 'Rückfrage vormerken', assign: 'Fachkraft zuweisen',
  schedule: 'Termin speichern', start: 'Einsatz beginnen', complete: 'Abschließen',
  cancel: 'Stornieren', reopen: 'Wieder öffnen', resume: 'Vorgang fortsetzen', arrival: 'Anfahrt melden',
  confirm_appointment: 'Termin bestätigen', appointment_note: 'Terminhinweis ändern',
};
const date = (value: string) => new Intl.DateTimeFormat(currentLocale() === 'en' ? 'en-GB' : 'de-DE', {
  dateStyle: 'medium', timeStyle: 'short', timeZone: 'Europe/Berlin',
}).format(new Date(value));
const path = location.pathname.split('/').filter(Boolean);
const slug = path[0] === 'unternehmen' ? path[1] : undefined;
const base = slug ? '/unternehmen/' + encodeURIComponent(slug) : '';
const api = slug ? '/api/v1/tenants/' + encodeURIComponent(slug) : '';
const login = '/api/v1/login?returnTo=' + encodeURIComponent(location.pathname);
const staffRequest = (path[2] === 'betrieb' || path[2] === 'technik') && path[3] === 'anfragen';
const requestId = path[2] === 'anfragen' ? path[3] : staffRequest ? path[4] : undefined;
const isClaimLink = path[2] === 'anfragen' && path[4] === 'bestaetigen';
const passportId = path[2] === 'anlagen' ? path[3] : undefined;

function Notice({ text }: { text: string }) {
  return text ? <p className="notice" role="alert">{text}</p> : null;
}
function Panel({ children }: { children: ReactNode }) {
  return <section className="panel">{children}</section>;
}
function Badge({ state }: { state: string }) {
  const {t} = useOwnerLocale();
  return <span className={'badge ' + state}>{t(states[state] || state)}</span>;
}
const priorityLabels: Record<RequestPriority, string> = { normal: 'Normal', high: 'Hoch', urgent: 'Dringend' };

type Portal = 'customer' | 'company' | 'technician' | 'platform';

export function App() {
  const {t} = useOwnerLocale();
  const session = useLoad<Session>('/api/v1/session');
  const company = useLoad<Company>(slug ? api : undefined, session.data?.signedIn ? 1 : 0);
  // Authorization is checked with the real platform API before any platform UI is mounted.
  const platformProbe = useLoad<{ items: PlatformCompany[] }>(
    path[0] === 'plattform' && session.data?.signedIn ? '/api/v1/platform/overview' : undefined);
  const role = company.data?.role;
  const requestedView = new URLSearchParams(location.search).get('ansicht');
  const staffDetail = requestId && !isClaimLink && requestedView !== 'konto';
  const portal: Portal = path[0] === 'plattform' ? 'platform'
    : path[2] === 'technik' || passportId && role === 'technician' || staffDetail && (requestedView === 'technik' || role === 'technician') ? 'technician'
    : path[2] === 'betrieb' || passportId || staffDetail && (requestedView === 'betrieb' || role === 'admin' || role === 'dispatcher') ? 'company'
    : 'customer';
  const atCustomerHome = portal === 'customer' && !path[2] && Boolean(slug);
  const workspaceAccess = resolveWorkspaceAccess(portal, !!session.data?.signedIn, role,
    { ready: !!platformProbe.data, error: platformProbe.error, status: platformProbe.status });
  const catalog = useLoad<ServiceCategory[]>(atCustomerHome ? api + '/catalog' : undefined);
  useEffect(() => {
    const accent = company.data?.portalAppearance?.accent ?? company.data?.accent;
    if (accent && /^#[a-f0-9]{6}$/i.test(accent)) document.documentElement.style.setProperty('--tenant-accent', accent);
  }, [company.data?.accent, company.data?.portalAppearance?.accent]);

  if (!session.data || slug && !company.data) return <main id="inhalt"><Notice text={session.error || company.error}/>
    {!session.error && !company.error && <p role="status">{t("TaskService wird geladen …")}</p>}</main>;
  const loginLink = '/api/v1/login?returnTo=' + encodeURIComponent(
    atCustomerHome ? base + '/konto' : location.pathname);
  async function logout() {
    try {
      await send('/api/v1/logout', {}, session.data!.csrfToken);
      if (portal === 'customer') await clearPushNotifications().catch(() => {});
      location.assign(base || '/');
    }
    catch { location.reload(); }
  }
  const demoBanner = session.data.demo && <><aside className="demo-bar" aria-label={t("Demoversion")}>
    <strong>DEMO</strong><span>{t('Nur Testdaten verwenden.')}{session.data.mailEnabled === false && ' '+t('E-Mail-Versand ist deaktiviert.')}</span>
    {atCustomerHome && <a className="demo-product-link" href={session.data.canonicalTenantUrl ? new URL('/#demo', session.data.canonicalTenantUrl).href : '/#demo'}>TaskService · Demo</a>}
  </aside>{!atCustomerHome && <DemoNavigation tenant={slug || session.data.demoTenant} compact={session.data.signedIn} erp={company.data?.edition === 'erp'}/>}</>;
  if (path[0] === 'anmelden' && session.data.native) return <><SkipToContent label={t('Zum Inhalt')}/>{demoBanner}
    <header className="bar"><Wordmark href="/"/><ThemeControl/><LanguageControl/></header>
    <main id="inhalt" className="account-main" tabIndex={-1}><NativeLogin session={session.data}/></main></>;
  if (path[0] === 'demo-datenschutz' && session.data.demo) return <><SkipToContent label={t('Zum Inhalt')}/>{demoBanner}
    <header className="bar"><Wordmark href="/"/><ThemeControl/><LanguageControl/></header>
    <main id="inhalt" className="account-main" tabIndex={-1}><Panel><h1>{t("Datenschutzhinweis zur Demo")}</h1>
      <p>{t("Verwende ausschließlich Testdaten. Gib keine echten Kundendaten, vertraulichen Informationen oder privaten Dokumente ein.")}</p>
      <p>{t("Die Demo speichert die Anmeldedaten deines Testkontos, geschützte Sitzungsschlüssel sowie die von dir erstellten Testanfragen.")}</p>
    </Panel></main></>;
  if (portal !== 'customer' && workspaceAccess !== 'allowed') return <><SkipToContent label={t('Zum Inhalt')}/>{demoBanner}
    <WorkspaceGate portal={portal} access={workspaceAccess} companyName={company.data?.name} accountEmail={session.data.email}/>
  </>;
  if (atCustomerHome && company.data) return <>
    <SkipToContent label={t('Zum Inhalt')}/>{demoBanner}
    <CustomerHome base={base} api={api} company={company.data} session={session.data}
      categories={catalog.data} catalogError={catalog.error}/>
  </>;
  const body = path[2] === 'kundenregistrierung' && company.data?.erpSelfRegistration
    ? <ErpSelfRegistration api={api} base={base} token={session.data.csrfToken} requestId={path[3]}/>
    : (path[2] === 'kundeneinladung' || path[2] === 'erp-start') && path[3] && company.data?.erpOnboarding
    ? <ErpAccessLanding api={api} base={base} session={session.data} id={path[3]} staff={path[2] === 'erp-start'}/>
    : path[2] === 'einladungen' && path[3]
    ? <AcceptInvitation endpoint={api} base={base} login={loginLink + '&mode=workforce'} session={session.data} id={path[3]}/>
    : requestId && isClaimLink
    ? <ClaimRequest session={session.data} id={requestId}/>
    : passportId ? <AssetPassport api={api} id={passportId}/>
    : requestId ? <RequestDetail session={session.data} id={requestId} portal={portal} company={company.data}
        canCheckAvailability={portal === 'company' && !!company.data?.dispatchAvailable}/>
    : portal === 'platform' ? <Platform session={session.data}/>
    : company.data && portal !== 'customer'
      ? <Dashboard company={company.data} session={session.data} portal={portal}/>
      : company.data ? <Account company={company.data} intakeAvailable={company.data.intakeAvailable} session={session.data} loginLink={loginLink} logout={logout}/>
      : <Panel><h1>{t("Ihr Kontakt zum Servicebetrieb")}</h1><p>{t("Öffnen Sie das Portal Ihres Servicebetriebs über dessen persönlichen Link.")}</p></Panel>;

  return <>
    <SkipToContent label={t('Zum Inhalt')}/>{demoBanner}
    {portal === 'customer' ? <div className="consumer-account">
      {company.data ? <CustomerHeader base={base} company={company.data}/> : <header className="bar"><Wordmark href="/"/><ThemeControl/><LanguageControl/></header>}
      <main id="inhalt" className="account-main" tabIndex={-1}>{body}</main>
      {company.data && <CustomerNav base={base} allowRequest={company.data.intakeAvailable} account/>}
    </div> : <Workspace portal={portal} company={company.data} signedIn={session.data.signedIn} logout={logout}>{body}</Workspace>}
  </>;
}

function SkipToContent({label}: {label: string}) {
  return <a className="skip" href="#inhalt" onClick={event => {
    const main = document.getElementById('inhalt');
    if (!main) return;
    // The URL fragment selects the active workforce workspace section.
    event.preventDefault();
    main.focus({preventScroll: true});
    main.scrollIntoView({block: 'start'});
  }}>{label}</a>;
}

// The active workspace section is a real view, not a scroll target in an endless page.
const WorkspaceSectionContext = createContext('overview');
const workspaceLabels = { platform: 'Plattformverwaltung', company: 'Servicebetrieb', technician: 'Technik' };
const workspaceMenus = {
  platform: [{ name: 'Übersicht', id: 'overview', icon: LayoutDashboard },
    { name: 'Unternehmen', id: 'companies', icon: Building2 }, { name: 'Funktionsverwaltung', id: 'features', icon: Plug }, { name: 'Änderungsprotokoll', id: 'audit', icon: ShieldCheck }],
  company: [{ name: 'Übersicht', id: 'overview', icon: LayoutDashboard }, { name: 'Disposition', id: 'dispatch', icon: CalendarDays }, { name: 'Servicevorgänge', id: 'requests', icon: ClipboardList },
    { name: 'Kunden und Anlagen', id: 'register', icon: Building2 }, { name: 'Prüfplanung', id: 'inspection-schedules', icon: CalendarDays }, { name: 'Messgeräte', id: 'instruments', icon: Activity }, { name: 'Qualifikationen', id: 'qualifications', icon: ShieldCheck }, { name: 'Techniker', id: 'technicians', icon: UsersRound }, { name: 'Team und Rechte', id: 'team', icon: ShieldCheck },
    { name: 'Integrationen', id: 'integrations', icon: Plug }, { name: 'Edition', id: 'edition', icon: ShieldCheck },
    { name: 'Unternehmenschat', id: 'conversations', icon: MessagesSquare }],
  technician: [{ name: 'Einsätze', id: 'requests', icon: ClipboardList }, { name: 'Tagesplan', id: 'schedule', icon: CalendarDays },
    { name: 'Chat', id: 'conversations', icon: MessagesSquare }]
};

const erpMenu = [
  { id: 'overview', name: 'Portalübersicht', english: 'Portal overview', icon: LayoutDashboard },
  { id: 'requests', name: 'Anfragen', english: 'Requests', icon: ClipboardList },
  { id: 'portal', name: 'Portalgestaltung', english: 'Portal appearance', icon: Building2 },
  { id: 'customers', name: 'Kunden und Kontakte', english: 'Customers and contacts', icon: UsersRound },
  { id: 'integrations', name: 'ERP-Verbindung', english: 'ERP connection', icon: Plug },
  { id: 'edition', name: 'Funktionsrichtlinien', english: 'Feature policies', icon: ShieldCheck },
  { id: 'team', name: 'Team und Rechte', english: 'Team and permissions', icon: UserRound },
  { id: 'conversations', name: 'Unternehmenschat', english: 'Company chat', icon: MessagesSquare },
];

function WorkspaceGate({ portal, access, companyName, accountEmail }: {
  portal: Exclude<Portal, 'customer'>; access: 'sign-in' | 'checking' | 'denied' | 'unavailable'; companyName?: string; accountEmail?: string;
}) {
  const {t} = useOwnerLocale();
  const heading = access === 'sign-in' ? t("Im Arbeitsbereich anmelden")
    : access === 'checking' ? t("Zugriff wird geprüft")
    : access === 'unavailable' ? t("Zugriff konnte nicht geprüft werden")
    : t("Kein Zugriff auf diesen Bereich");
  const destination = '/anmelden?mode=workforce&returnTo=' + encodeURIComponent(location.pathname);
  const message = access === 'sign-in' ? t("Melde dich mit deinem Arbeitskonto an, um den Bereich zu öffnen.")
    : access === 'checking' ? t("Deine Berechtigungen werden sicher überprüft.")
    : access === 'unavailable' ? t("Die Berechtigungsprüfung ist derzeit nicht erreichbar. Dies bedeutet nicht, dass dein Konto gesperrt ist.")
    : t("Die aktuelle Anmeldung hat keine Berechtigung für diesen Arbeitsbereich. Melde dich bei Bedarf mit dem richtigen Arbeitskonto an.");
  return <div className="workspace-gate">
    <header className="workspace-gate-top"><Wordmark href={base || '/'}/><span>{companyName || t(workspaceLabels[portal])}</span><ThemeControl/><LanguageControl/></header>
    <main id="inhalt" className="workspace-gate-main" tabIndex={-1}><div className="workspace-gate-card">
      <div className="workspace-gate-icon"><LockKeyhole size={25} aria-hidden/></div>
      <p className="eyebrow">{t("Sicherer Arbeitsbereich")}</p><h1>{heading}</h1><p>{message}</p>
      {access === 'denied' && accountEmail && <p className="muted">{t('Aktuelles Arbeitskonto:')} <strong>{accountEmail}</strong></p>}
      {(access === 'sign-in' || access === 'denied') && <a className="primary" href={destination}>
        {access === 'sign-in' ? t("Zur Anmeldung") : t("Anderes Arbeitskonto verwenden")}</a>}
      {access === 'unavailable' && <button className="primary" type="button" onClick={() => location.reload()}>
        Erneut versuchen</button>}
    </div></main>
  </div>;
}

function Workspace({ portal, company, signedIn, logout, children }: {
  portal: Exclude<Portal, 'customer'>; company?: Company; signedIn: boolean; logout: () => Promise<void>; children: ReactNode;
}) {
  const lang = useLocale();
  const t = (de: string) => textFor(lang,de);
  const root = portal === 'platform' ? '/plattform' : base + (portal === 'technician' ? '/technik' : '/betrieb');
  const permitted = navigationForRole(portal, company?.role);
  const erp = portal === 'company' && company?.edition === 'erp';
  const menu = erp ? erpMenu.filter(item => {
    switch (item.id) {
      case 'portal': return company.erpPortalEditing;
      case 'customers': return company.erpManageCustomers;
      case 'integrations': return company.integrationsAvailable || company.outboundIntegrationsAvailable;
      case 'conversations': return company.companyRoomAvailable;
      case 'team':
      case 'edition': return company.role === 'admin';
      default: return true;
    }
  }) : workspaceMenus[portal].filter(item => permitted.includes(item.id) && (item.id !== 'register' || company?.registerAvailable) && (item.id !== 'inspection-schedules' || company?.inspectionSchedulesAvailable) && (item.id !== 'instruments' || company?.instrumentsAvailable) && (item.id !== 'qualifications' || company?.qualificationsAvailable) && (item.id !== 'integrations' || company?.integrationsAvailable || company?.outboundIntegrationsAvailable) &&
    (item.id !== 'conversations' || company?.companyRoomAvailable) &&
    (item.id !== 'technicians' || company?.technicianAvailable !== false) &&
    (!['dispatch', 'schedule'].includes(item.id) || company?.dispatchAvailable));
  const menuLabel = (item: (typeof menu)[number]) =>
    lang === 'en' && 'english' in item ? String(item.english) : t(item.name);
  const defaultSection = menu[0].id;
  const [hash, setHash] = useState(location.hash.slice(1) || defaultSection);
  const activeSection = menu.some(item => item.id === hash) ? hash : defaultSection;
  useEffect(() => {
    const listener = () => setHash(location.hash.slice(1) || defaultSection);
    addEventListener('hashchange', listener);
    return () => removeEventListener('hashchange', listener);
  }, [defaultSection]);
  return <div className={'workspace workspace-' + portal + (requestId ? ' workspace-detail' : '')}>
    <aside className="workspace-sidebar" aria-label={t(workspaceLabels[portal])}>
      <div className="workspace-brand"><Wordmark href={root} company={company}/><span className="workspace-brand-mark">ONE</span></div>
      <p className="workspace-label">{erp ? lang === 'en' ? 'Company administration' : 'Unternehmensverwaltung' : t(workspaceLabels[portal])}</p>
      <div className="workspace-mobile-choose">
        <label htmlFor="workspace-section">{t('Bereich auswählen')}</label>
        <select id="workspace-section" value={activeSection}
          onChange={event => location.assign(root + '#' + event.currentTarget.value)}>
          {menu.map(item => <option key={item.id} value={item.id}>{menuLabel(item)}</option>)}
        </select>
      </div>
      <nav aria-label={t("Arbeitsbereiche")}>
        {menu.map(item => <a key={item.id} href={root + '#' + item.id} aria-current={!requestId && activeSection === item.id ? 'page' : undefined}>
          <item.icon size={19} aria-hidden/><span>{menuLabel(item)}</span>
        </a>)}
      </nav>
      <div className="workspace-sidebar-bottom"><ShieldCheck size={15} aria-hidden/>{t("Geschützter Arbeitsbereich")}</div>
    </aside>
    <div className="workspace-content">
      <header className="workspace-top">
        <div className="workspace-breadcrumb"><span>TaskService</span><ChevronRight size={14} aria-hidden/>
          <strong>{company?.portalAppearance?.name ?? company?.name ?? t(workspaceLabels[portal])}</strong></div>
        <div className="workspace-top-actions"><ThemeControl/>{portal !== 'platform' && company?.searchAvailable && <WorkspaceSearch api={api} root={root}/>}<LanguageControl/><span className="workspace-role-tag">{t(portal === 'platform' ? 'Plattformadmin' : company?.role === 'dispatcher' ? 'Disposition' : portal === 'technician' ? 'Technik' : 'Administration')}</span>
          {signedIn && <button className="workspace-signout" onClick={logout}><LogOut size={16} aria-hidden/><span>{t('Abmelden')}</span></button>}
        </div>
      </header>
      <main id="inhalt" className="workspace-main" tabIndex={-1}><WorkspaceSectionContext.Provider value={activeSection}>{children}</WorkspaceSectionContext.Provider></main>
    </div>
  </div>;
}

type PlatformCompany = {
  slug: string; name: string; accent: string; edition?: 'standalone' | 'erp'; companyActive?: boolean; logoVersion?: number | null; planCode: string; lifecycle: 'active' | 'suspended' | 'deactivated'; revision: number;
};
type PlatformAuditEntry = { id: string; slug: string; action: string; reason?: string; recordedAt: string };
const platformApi = '/api/v1/platform';
const companyState = { active: 'Aktiv', suspended: 'Gesperrt', deactivated: 'Deaktiviert' };
const platformAction: Record<string, string> = {
  edition: 'Edition ändern', branch: 'Standort ändern', branch_assignment: 'Standortzuordnung ändern', scoped_feature: 'Funktionssperre ändern', features: 'Mehrere Funktionen konfigurieren', form: 'Anfrageformular ändern', plan: 'Tarif ändern', feature: 'Funktion konfigurieren', provision: 'Unternehmen anlegen', brand: 'Marke ändern', logo_publish: 'Firmenlogo veröffentlicht', logo_remove: 'Firmenlogo entfernt', suspend: 'Portal sperren',
  activate: 'Portal aktivieren', deactivate: 'Unternehmen deaktivieren', initial_admin_invited: 'Erste Administration eingeladen', initial_admin_revoked: 'Erste Einladung wurde widerrufen',
};

function Platform({ session }: { session: Session }) {
  const {t,locale} = useOwnerLocale();
  const section = useContext(WorkspaceSectionContext);
  const [expandedCompany, setExpandedCompany] = useState<string | null>(null);
  const [companyFeedback, setCompanyFeedback] = useState('');
  const [createdCompany, setCreatedCompany] = useState<string>();
  const [reload, setReload] = useState(0);
  const [cursor, setCursor] = useState('');
  const [auditCursor, setAuditCursor] = useState<{ id: string; before: string }>();
  const [companySearch, setCompanySearch] = useState('');
  const [companyQuery, setCompanyQuery] = useState('');
  const [companyLifecycle, setCompanyLifecycle] = useState('');
  const params = new URLSearchParams();
  if (section === 'companies') {
    if (cursor) params.set('cursor', cursor);
    if (companyQuery) params.set('q', companyQuery);
    if (companyLifecycle) params.set('lifecycle', companyLifecycle);
  }
  const overview = useLoad<{ items: PlatformCompany[]; nextCursor?: string; erpRegistrationEnabled?: boolean }>(session.signedIn
    ? platformApi + '/overview' + (params.size ? '?' + params : '') : undefined, reload);
  const audit = useLoad<{ items: PlatformAuditEntry[]; next?: { id: string; before: string } }>(overview.data && section === 'audit'
    ? platformApi + '/audit' + (auditCursor ? '?' + new URLSearchParams({ cursor: auditCursor.id, before: auditCursor.before }) : '') : undefined, reload);
  const refresh = () => { setCursor(''); setAuditCursor(undefined); setReload(x => x + 1); };
  return <>
    <div className="workspace-heading"><p className="eyebrow">{t("TaskService / Plattform")}</p>
      <h1>{section === 'companies' ? t("Unternehmen") : section === 'features' ? t("Funktionsverwaltung") : section === 'audit' ? t("Änderungsprotokoll") : t("Plattformübersicht")}</h1>
      <p>{section === 'companies' ? t("Servicebetriebe, Zugänge und Marken an einem Ort verwalten.")
        : section === 'features' ? t("Plattformweite Sperren und den Leistungsumfang der Tarife verwalten.")
        : section === 'audit' ? t("Sicher nachvollziehen, was auf der Plattform geändert wurde.")
        : t("Alle Servicebetriebe und ihre Aktivität im Blick behalten.")}</p>
    </div>
    {!session.signedIn && <Panel><h2>{t("Anmelden")}</h2><p>{t("Für die Verwaltung benötigen Sie ein berechtigtes Verwaltungskonto.")}</p>
      <a className="primary" href={login + '&mode=workforce'}>{t("Zur Anmeldung")}</a></Panel>}
    <Notice text={overview.error}/>
    {section === 'companies' && companyFeedback && <p role="status">{companyFeedback}</p>}
    {session.signedIn && !overview.data && !overview.error && <p role="status">{t("Unternehmen werden geladen …")}</p>}
    {section === 'companies' && session.signedIn && <Panel>
      <form className="workspace-filters" onSubmit={event => {
        event.preventDefault(); setCursor(''); setExpandedCompany(null); setCompanyQuery(companySearch.trim());
      }}>
        <label>{t('Unternehmen suchen')}<input type="search" maxLength={120} value={companySearch}
          onChange={event => setCompanySearch(event.currentTarget.value)}/></label>
        <label>{t('Portalstatus')}<select value={companyLifecycle} onChange={event => {
          setCursor(''); setExpandedCompany(null); setCompanyLifecycle(event.currentTarget.value);
        }}>
          <option value="">{t('Alle Status')}</option>
          {Object.entries(companyState).map(([state, label]) => <option key={state} value={state}>{t(label)}</option>)}
        </select></label>
        <button type="submit" className="primary">{t('Suchen')}</button>
        {(companyQuery || companyLifecycle) && <button type="button" onClick={() => {
          setCompanySearch(''); setCompanyQuery(''); setCompanyLifecycle(''); setCursor(''); setExpandedCompany(null);
        }}>{t('Suche zurücksetzen')}</button>}
      </form>
    </Panel>}
    {section === 'overview' && session.signedIn && <PlatformSystemStatus api={platformApi}/>}
    {section === 'companies' && session.signedIn && <ErpRegistration api={platformApi}
      enabled={overview.data?.erpRegistrationEnabled} token={session.csrfToken} revision={reload} refresh={refresh}/>}
    {overview.data && <>
      {section === 'overview' && <><div className="workspace-metrics" aria-label={t("Unternehmen in dieser Ansicht")}>
        <div><Building2 aria-hidden/><span>{t("Unternehmen")}</span><strong>{overview.data.items.length}</strong></div>
        <div><Activity aria-hidden/><span>{t("Aktive Unternehmen")}</span><strong>{overview.data.items.filter(x => x.lifecycle === 'active').length}</strong></div>
        <div><ShieldCheck aria-hidden/><span>{t("Gesperrte Unternehmen")}</span><strong>{overview.data.items.filter(x => x.lifecycle === 'suspended').length}</strong></div>
      </div>
      <div className="platform-overview-grid">
        <Panel><div className="section-line"><h2>{t("Aktuelle Unternehmen")}</h2>
          <a className="text-link" href="/plattform#companies">{t("Alle verwalten")}</a></div>
          <div className="platform-quick-list">{overview.data.items.slice(0, 5).map(item =>
            <div key={item.slug} className="platform-quick-row">
              <span className="company-avatar" aria-hidden>{item.name.slice(0,1).toUpperCase()}</span>
              <span className="company-record-info"><strong>{item.name}</strong><small>/unternehmen/{item.slug}</small></span>
              <span className={'company-status company-status-' + item.lifecycle}>{t(companyState[item.lifecycle])}</span>
            </div>)}</div>
          {overview.data.items.length === 0 && <p className="muted">{t("Noch keine Unternehmen angelegt.")}</p>}
        </Panel>
        <Panel><h2>{t("Verwaltungszentrale")}</h2>
          <p className="muted">{t("Unternehmen verwalten, neue Portale anlegen und Änderungen sicher nachverfolgen.")}</p>
          <div className="platform-quick-actions">
            <a href="/plattform#companies"><Building2 size={18} aria-hidden/>{t('Unternehmen verwalten')}<ChevronRight size={16} aria-hidden/></a>
            <a href="/plattform#audit"><ShieldCheck size={18} aria-hidden/>{t('Änderungen prüfen')}<ChevronRight size={16} aria-hidden/></a>
          </div>
        </Panel>
      </div></>}
      {section === 'features' && <PolicyCenter csrfToken={session.csrfToken}/>}
      {section === 'companies' && <div className="platform-company-grid" id="companies">
        <Panel>
          <div className="section-line platform-section-title"><div><h2>{t("Unternehmen")}</h2>
            <p className="muted">{t("Alle Portale, Zugänge und Marken an einem Ort.")}</p></div>
            <span className="company-record-count">{t('{count} erfasst',{count:overview.data.items.length})}</span>
          </div>
          {overview.data.items.length === 0 && <p className="muted">{t(companyQuery || companyLifecycle
            ? 'Keine passenden Unternehmen gefunden.' : 'Es wurden noch keine Unternehmen angelegt.')}</p>}
          <div className="report-history company-directory">{overview.data.items.map(item =>
            <details key={item.slug} className="company-record" open={expandedCompany === item.slug}
              onToggle={event => {
                const opened = event.currentTarget.open;
                setExpandedCompany(current => opened ? item.slug : current === item.slug ? null : current);
              }}>
              <summary><span className="company-avatar" aria-hidden>{item.name.slice(0, 1).toUpperCase()}</span>
                <span className="company-record-info"><strong>{item.name}</strong>
                  <small>/unternehmen/{item.slug}</small></span>
                <span className={'company-status company-status-' + item.lifecycle}>{t(companyState[item.lifecycle])}</span>
              </summary>
              <div className="company-record-body">
                {item.lifecycle === 'active' && item.companyActive !== false && <div className="company-workspace-links"><a className="primary" href={'/unternehmen/'+encodeURIComponent(item.slug)+'/betrieb'}><Building2 size={17}/>{locale === 'en' ? 'Open company workspace' : 'Unternehmenspanel öffnen'}</a><a href={'/unternehmen/'+encodeURIComponent(item.slug)}><UserRound size={17}/>{locale === 'en' ? 'Open customer portal' : 'Kundenportal öffnen'}</a>{item.edition !== 'erp' && <a href={'/unternehmen/'+encodeURIComponent(item.slug)+'/technik'}><UsersRound size={17}/>{locale === 'en' ? 'Open technician workspace' : 'Technikerpanel öffnen'}</a>}</div>}
                {item.lifecycle === 'active' && item.companyActive !== false && <InitialAdminSetup session={session}
                  initiallyOpen={createdCompany === item.slug} companyUrl={platformApi + '/companies/' + encodeURIComponent(item.slug)}/>}
                {expandedCompany === item.slug && item.lifecycle !== 'deactivated' &&
                  <CompanyEdition path={platformApi + '/companies/' + encodeURIComponent(item.slug)}
                    revision={item.revision} editor={{csrfToken:session.csrfToken,refresh}}/>}
                {expandedCompany === item.slug && item.lifecycle !== 'deactivated' &&
                  <CompanyFeatures companyPath={platformApi + '/companies/' + encodeURIComponent(item.slug)}
                    revision={item.revision} csrfToken={session.csrfToken} onChange={refresh}/>}
                {item.lifecycle !== 'deactivated' && <CompanyEditor company={item} session={session} refresh={refresh}/>}
                {expandedCompany === item.slug && item.lifecycle !== 'deactivated' &&
                  <CompanyLogoEditor slug={item.slug} name={item.name} revision={item.revision}
                    version={item.logoVersion} suspended={item.lifecycle === 'suspended'} token={session.csrfToken}
                    onSaved={message => { setCompanyFeedback(message); refresh(); }}/>}
                {expandedCompany === item.slug && <CompanyDomains companyPath={platformApi + '/companies/' + encodeURIComponent(item.slug)}
                  token={session.csrfToken} allowChanges={item.lifecycle === 'active'}/>}
              </div>
            </details>)}</div>
          <div className="platform-pagination">
            {overview.data.nextCursor && <button onClick={() => setCursor(overview.data!.nextCursor!)}>{t("Weitere Unternehmen")}</button>}
            {cursor && <button onClick={() => setCursor('')}>{t("Zur ersten Seite")}</button>}
          </div>
        </Panel>
        <Panel><div className="company-create-heading"><div className="company-create-icon"><Plus size={19} aria-hidden/></div>
          <div><h2>{t("Neues Unternehmen")}</h2><p className="muted">{t("Ein neues Serviceportal einrichten.")}</p></div>
        </div>
          <details className="company-create"><summary>{t('Neues Portal erstellen')} <Plus size={17} aria-hidden/></summary>
            <CompanyEditor session={session} refresh={refresh} onCreated={created => {
              setCreatedCompany(created.slug);
              setCompanySearch(created.slug);
              setCompanyQuery(created.slug);
              setCompanyLifecycle('');
              setExpandedCompany(created.slug);
              setCompanyFeedback(t('Kundenportal für {name} erstellt. Richte als Nächstes den Administrationszugang ein.', {name: created.name}));
            }}/>
          </details>
        </Panel>
      </div>}
      {section === 'audit' && <div id="audit"><Panel><h2>{t("Änderungsprotokoll")}</h2><Notice text={audit.error}/>
        {audit.data?.items.length === 0 && <p className="muted">{t("Es sind noch keine Änderungen erfasst.")}</p>}
        {audit.data && <ul className="rows">{audit.data.items.map(row => <li key={row.id}>
          <span><strong>{t(platformAction[row.action] ?? row.action)}</strong><small>{row.slug}</small>
            {row.reason && <small>{row.reason}</small>}
          </span><small>{new Intl.DateTimeFormat(locale === 'en' ? 'en-GB' : 'de-DE',{dateStyle:'medium',timeStyle:'short',timeZone:'Europe/Berlin'}).format(new Date(row.recordedAt))}</small>
        </li>)}</ul>}
        {audit.data?.next && <button onClick={() => setAuditCursor(audit.data!.next)}>{t("Ältere Änderungen")}</button>}
        {auditCursor && <button onClick={() => setAuditCursor(undefined)}>{t("Neueste Änderungen")}</button>}
      </Panel></div>}
    </>}
  </>;
}

function CompanyEditor({ session, refresh, company, onCreated }: {
  session: Session; refresh: () => void; company?: PlatformCompany; onCreated?: (company: PlatformCompany) => void;
}) {
  const {t,locale} = useOwnerLocale();
  const [action, setAction] = useState(company ? 'brand' : 'provision');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [draft, setDraft] = useState({slug: '', name: '', accent: '#075aca'});
  const commandKey = useRef(crypto.randomUUID());
  const identity = action === 'brand' || action === 'provision';
  async function save(e: FormEvent<HTMLFormElement>) {
    e.preventDefault(); setError(''); setBusy(true);
    const data = Object.fromEntries(new FormData(e.currentTarget));
    if (!data.parentSlug) delete data.parentSlug;
    try {
      const saved = await send<PlatformCompany>(company ? platformApi + '/companies/' + encodeURIComponent(company.slug) + '/commands' : platformApi + '/companies',
        company ? { ...data, action } : data, session.csrfToken, company ? crypto.randomUUID() : commandKey.current, company?.revision ?? 0);
      if (!company) {
        commandKey.current = crypto.randomUUID();
        setDraft({slug: '', name: '', accent: '#075aca'});
        onCreated?.(saved);
      }
      refresh();
    } catch (x) { setError((x as Error).message); }
    finally { setBusy(false); }
  }
  return <form onSubmit={save} onInput={() => { if (!company) commandKey.current = crypto.randomUUID(); }}>
    {company
      ? <label>{t("Unternehmensaktion")}<select value={action} onChange={e => setAction(e.target.value)}>
        {['brand', 'plan', company.lifecycle === 'active' ? 'suspend' : 'activate', 'deactivate'].map(key =>
          <option key={key} value={key}>{t(platformAction[key])}</option>)}
      </select></label>
      : <label>{t('Portaladresse')} <small>{t("Kleinbuchstaben, Ziffern und Bindestriche, zum Beispiel werkstatt-nord.")}</small>
        <input name="slug" value={draft.slug} onChange={event => setDraft({...draft, slug: event.target.value})}
          maxLength={63} pattern="[a-z0-9]+(?:-[a-z0-9]+)*" required/></label>}
    {identity
      ? <div className="columns">
        <label>{t("Unternehmensname")}{company
          ? <input name="name" defaultValue={company.name} maxLength={120} required/>
          : <input name="name" value={draft.name} onChange={event => setDraft({...draft, name: event.target.value})} maxLength={120} required/>}</label>
        <label>{t("Markenfarbe")}{company
          ? <input name="accent" type="color" defaultValue={company.accent} required/>
          : <input name="accent" type="color" value={draft.accent} onChange={event => setDraft({...draft, accent: event.target.value})} required/>}</label>
      </div>
      : action === 'plan' ? <label>{t("Tarif")}<select name="plan" defaultValue={company?.planCode}>
        {Object.entries(plans).map(([code, label]) => <option key={code} value={code}>{t(label)}</option>)}</select></label>
      : <><label>{t("Begründung")}<textarea name="reason" maxLength={500} rows={2} required/></label>
        {action === 'deactivate' && <p>{t("Das Portal wird deaktiviert. Die gespeicherten Vorgänge bleiben erhalten.")}</p>}
      </>}
    {!company && <label>{locale === 'en' ? 'Existing ERP company portal (optional)' : 'Bestehendes ERP-Unternehmensportal (optional)'}
      <input name="parentSlug" maxLength={63} pattern="[a-z0-9]+(?:-[a-z0-9]+)*"/>
    </label>}
    {!company && <section className="company-portal-preview" aria-label={t('Vorschau des Kundenportals')}>
      <p className="muted">{t('Vorschau des Kundenportals')}</p>
      <div><span className="company-avatar" style={{backgroundColor: draft.accent}} aria-hidden/>
        <div><strong>{draft.name.trim() || t('Unternehmensname')}</strong>
          <small>/unternehmen/{draft.slug || '…'}</small></div></div>
    </section>}
    <button className="primary" disabled={busy}>{busy ? t("Wird gespeichert …") : t(platformAction[action])}</button>
    <Notice text={error}/>
  </form>;
}

type RequestPage = { items: RequestRow[]; nextCursor?: string };
const berlinTime = (value: string) => new Intl.DateTimeFormat('de-DE', {
  timeStyle: 'short', timeZone: 'Europe/Berlin',
}).format(new Date(value));

function RequestContactEditor({row, token, saved}: {row: Detail; token: string; saved: () => void}) {
  const {t} = useOwnerLocale();
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const key = useRef(crypto.randomUUID());

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const fields = new FormData(event.currentTarget);
    const name = String(fields.get('name') ?? '').trim();
    const phone = String(fields.get('phone') ?? '').trim();
    if (!name && !phone) { setError(t('Bitte prüfen Sie Name und Telefonnummer.')); return; }
    setError(''); setBusy(true);
    try {
      await send(`${api}/requests/${row.id}/contact-correction`, {name: name || null, phone: phone || null}, token, key.current, row.revision);
      saved();
    } catch (cause) { setError((cause as Error).message); }
    finally { setBusy(false); }
  }

  return <details className="request-contact-editor"><summary>{t('Kontaktdaten korrigieren')}</summary>
    <form onSubmit={save} onInput={() => {key.current = crypto.randomUUID();}}>
      <label>{t('Vor- und Nachname')}<input name="name" autoComplete="name" maxLength={120} defaultValue={row.contactName}/></label>
      <label>{t('Telefonnummer')}<input name="phone" type="tel" autoComplete="tel" maxLength={50} defaultValue={row.contactPhone}/></label>
      <Notice text={error}/>
      <button className="primary" disabled={busy}>{t(busy ? 'Wird gespeichert …' : 'Kontaktdaten speichern')}</button>
    </form>
  </details>;
}

function Account({ company, session, loginLink, logout, intakeAvailable }: { company: Company; intakeAvailable: boolean; session: Session; loginLink: string; logout: () => Promise<void> }) {
  const {t, locale} = useOwnerLocale();
  const [cursor, setCursor] = useState('');
  const requests = useLoad<RequestPage>(session.signedIn
    ? api + '/requests?view=mine' + (cursor ? '&cursor=' + encodeURIComponent(cursor) : '') : undefined);
  return <>
    <div className="account-heading"><div><p className="eyebrow">{t("Kundenkonto")}</p><h1>{t("Meine Anfragen")}</h1>
      <p>{company.edition === 'erp' ? locale === 'en' ? 'Track the status and replies to your requests.' :
        'Hier findest du den Status deiner Anfragen und die Antworten des Serviceteams.' : t("Verfolge den Stand deiner Anfragen, Termine und Dokumente.")}</p></div>
      {session.signedIn && <button className="text-button" onClick={logout}>{t("Abmelden")}</button>}
    </div>
    {!session.signedIn ? <Panel><div className="account-empty"><UserRound aria-hidden/><h2>{t("In dein Kundenkonto einloggen")}</h2>
      <p>{t("Nach der Anmeldung siehst du deine bestätigten Anfragen und Nachrichten.")}</p>
      <a className="primary" href={loginLink}>{t("Anmelden")}</a>
      {company.erpSelfRegistration && <a href={base + '/kundenregistrierung'}>{locale === 'en'
        ? 'Request access as an existing customer' : 'Zugang als Bestandskunde beantragen'}</a>}</div></Panel>
      : <Panel>
        <div className="section-line"><h2>{t("Deine Servicevorgänge")}</h2>{intakeAvailable && <a href={base + '?anfrage=neu'}>{t("Neue Anfrage")}</a>}</div>
        <Notice text={requests.error}/>
        {!requests.data && !requests.error && <p role="status">{t("Anfragen werden geladen …")}</p>}
        {requests.data?.items.length === 0 && <div className="account-empty"><ClipboardList aria-hidden/>
          <h3>{t("Hier erscheinen deine bestätigten Anfragen")}</h3><p>{t("Wähle einen Service, um eine neue Anfrage zu stellen.")}</p>
          <a href={base + '#services'} className="primary">{t("Services entdecken")}</a></div>}
        {requests.data && <ul className="request-cards">{requests.data.items.map(row =>
          <li key={row.id}><a className="request-card" href={base + '/anfragen/' + row.id + '?ansicht=konto'}>
            <div><small>{row.serviceCategory && t(row.serviceLabel ?? row.serviceCategory)}</small><strong>{row.title}</strong>
              <small>{row.appointment ? t('Termin:') + ' ' + date(row.appointment.startsAt) : date(row.createdAt)}</small></div>
            <Badge state={row.state}/>
          </a></li>)}</ul>}
        {requests.data?.nextCursor && <button onClick={() => setCursor(requests.data!.nextCursor!)}>{t("Weitere Anfragen")}</button>}
        {cursor && <button onClick={() => setCursor('')}>{t("Zur ersten Seite")}</button>}
      </Panel>}
    {session.signedIn && <>
      {company.erpDocuments && <ErpDocuments api={api}/>}
      {company.erpTenantSwitching && <ErpTenantSwitcher api={api} slug={company.slug}/>}
      {company.erpManageCustomers && <ErpCustomerManagement api={api} session={session}/>}
      {session.customerLinks && <CustomerSessions session={session}/>}
      <NotificationPreferences api={api} token={session.csrfToken} push={session.native === true && !session.demo}/>
      <Panel><h2>{t('Deine Anfragedaten')}</h2>
        <p>{t('Lade die Anfragedaten herunter, die mit deinem Kundenkonto bei diesem Betrieb verknüpft sind.')}</p>
        <a className="text-link" href={api + '/privacy/request-export'} download>{t('Anfragedaten herunterladen')}</a>
      </Panel>
    </>}
  </>;
}

const documentQueueLinks = {
  'inspection-review': { label: 'Elektroprüfungen prüfen', tab: 'inspection' },
  'inspection-publication': { label: 'Kundenprotokolle veröffentlichen', tab: 'inspection-publication' },
  'report-publication': { label: 'Arbeitsberichte veröffentlichen', tab: 'report' },
  'invoice-publication': { label: 'Rechnungen veröffentlichen', tab: 'invoices' },
} as const;
type DocumentQueue = keyof typeof documentQueueLinks;

function requestedDocumentQueue(): DocumentQueue | undefined {
  const queue = new URLSearchParams(location.search).get('queue');
  return queue && Object.hasOwn(documentQueueLinks, queue) ? queue as DocumentQueue : undefined;
}

function Dashboard({ company, session, portal }: { company: Company; session: Session; portal: 'company' | 'technician' }) {
  const {t} = useOwnerLocale();
  const lang = useLocale();
  const section = useContext(WorkspaceSectionContext);
  const isCompany = portal === 'company';
  const erp = isCompany && company.edition === 'erp';
  const tr = (de: string, en: string) => lang === 'en' ? en : de;
  const erpSection = erpMenu.find(item => item.id === section);
  const showRequests = section === 'requests' || (isCompany && section === 'overview');
  const showSchedule = company.dispatchAvailable && (section === 'schedule' || section === 'dispatch');
  const companyOverview = isCompany && section === 'overview';
  const availableQueues = (Object.keys(documentQueueLinks) as DocumentQueue[])
    .filter(key => company.documentQueues?.includes(key));
  const [queue, setQueue] = useState<string>(() =>
    new URLSearchParams(location.search).get('queue') === 'priority' ? 'priority' : requestedDocumentQueue() ?? '');
  const activeQueue = companyOverview && (queue === 'triage' || queue === 'dispatch' && company.dispatchAvailable ||
    queue === 'priority' && company.dispatchAvailable || availableQueues.includes(queue as DocumentQueue)) ? queue : '';
  const showToday = !isCompany && section === 'requests' && company.dispatchAvailable;
  const allowed = isCompany ? company.role === 'admin' || company.role === 'dispatcher' : company.role === 'technician';
  const [cursor, setCursor] = useState('');
  const [search, setSearch] = useState('');
  const [query, setQuery] = useState('');
  const [filter, setFilter] = useState('');
  const [origin, setOrigin] = useState('');
  const [prospectState, setProspectState] = useState<ProspectState | ''>('');
  const [priority, setPriority] = useState<RequestPriority | ''>('');
  const [sort, setSort] = useState(isCompany ? 'recent' : 'appointment');
  const list = useLoad<RequestPage>(session.signedIn && allowed && showRequests ? api + '/requests?view=staff'
    + (cursor ? '&cursor=' + encodeURIComponent(cursor) : '') + (query ? '&q=' + encodeURIComponent(query) : '')
    + (activeQueue ? '&queue=' + activeQueue : '')
    + (erp && origin ? '&origin=' + origin : '') + (erp && prospectState ? '&prospectState=' + prospectState : '')
    + (isCompany && company.dispatchAvailable && priority ? '&priority=' + priority : '') : undefined);
  const technicians = useLoad<{ id: string; name: string }[]>(session.signedIn && allowed && isCompany && section === 'technicians' ? api + '/technicians' : undefined);
  const selectedTech = new URLSearchParams(location.search).get('fachkraft');
  const directory = technicians.data?.filter(t => !selectedTech || t.id === selectedTech);
  const result = list.data?.items ?? [];
  const visible = result.filter(row => !filter || row.state === filter).sort((a, b) =>
    sort === 'title' ? a.title.localeCompare(b.title, 'de')
      : sort === 'appointment' ? (Date.parse(a.appointment?.startsAt ?? '') || Infinity) -
        (Date.parse(b.appointment?.startsAt ?? '') || Infinity) : Date.parse(b.createdAt) - Date.parse(a.createdAt));
  const filters = [...new Set(result.map(row => row.state))];
  const detailPath = (row: RequestRow) => base + (isCompany ? '/betrieb' : '/technik') + '/anfragen/' + row.id
    + (activeQueue === 'priority' || availableQueues.includes(activeQueue as DocumentQueue) ? '?queue=' + activeQueue : '');
  if (!session.signedIn) return <Panel><h1>{isCompany ? t("Servicebetrieb") : t("Technik")}</h1><p>{t("Melden Sie sich mit Ihrem Arbeitskonto an.")}</p>
    <a href={login + '&mode=workforce'} className="primary">{t("Anmelden")}</a></Panel>;
  if (!allowed) return <Panel><h1>{t("Zugang zum Arbeitsbereich")}</h1><Notice text={t("Ihr Konto hat keinen Zugriff auf diesen Bereich.")}/></Panel>;
  return <>
    <div className="workspace-heading"><p className="eyebrow">{company.portalAppearance?.name ?? company.name}</p>
      <h1>{erp && erpSection ? tr(erpSection.name, erpSection.english) : textFor(lang, isCompany ? ({
        overview: 'Serviceübersicht', dispatch: 'Disposition', requests: 'Servicevorgänge', technicians: 'Techniker',
        register: 'Kunden und Anlagen', team: 'Team und Rechte', integrations: 'Integrationen', conversations: 'Unternehmenschat',
      } as Record<string,string>)[section] || t("Servicebetrieb")
        : ({ requests: 'Meine Einsätze', schedule: 'Tagesplan', conversations: 'Teamchat' } as Record<string,string>)[section] || t("Technik"))}</h1>

    </div>
    {erp && companyOverview && <section className="panel erp-overview" aria-label={tr('Kundenportal', 'Customer portal')}>
      <div><h2>{tr('Kundenportal', 'Customer portal')}</h2>
        <p>{tr('Anfragen entgegennehmen, Kontakte verwalten und den ERP-Abgleich prüfen.',
          'Receive requests, manage contacts and review ERP synchronization.')}</p></div>
      <div className="company-workspace-links">
        <a className="primary" href={base}>{tr('Kundenportal öffnen', 'Open customer portal')}</a>
        {company.erpPortalEditing && <a href={base + '/betrieb#portal'}>{tr('Portal gestalten', 'Edit portal appearance')}</a>}
        {company.erpManageCustomers && <a href={base + '/betrieb#customers'}>{tr('Kontakte verwalten', 'Manage contacts')}</a>}
        {company.integrationsAvailable && <a href={base + '/betrieb#integrations'}>{tr('ERP-Status prüfen', 'Review ERP status')}</a>}
      </div>
    </section>}
    {erp && section === 'portal' && company.erpPortalEditing && <ErpPortalEditor api={api} token={session.csrfToken} slug={company.slug}/>}
    {erp && section === 'customers' && company.erpManageCustomers && <ErpCustomerManagement api={api} session={session}/>}
    {showToday && <DispatchCalendar api={api} csrfToken={session.csrfToken} technician todayOnly
      detailBase={base + '/technik/anfragen/'}/>}
    {showSchedule && <DispatchCalendar api={api} csrfToken={session.csrfToken} technician={!isCompany}
      detailBase={base + (isCompany ? '/betrieb' : '/technik') + '/anfragen/'}/>}
    {showRequests && <section id="requests" className="panel operations-list">
      <div className="section-line"><h2>{erp ? tr("Anfrageeingang", "Request inbox") : isCompany ? t("Servicevorgänge") : t("Zugewiesene Aufträge")}</h2></div>
      {companyOverview && !erp && <div className="overview-queue-actions" aria-label={t('Vorgangsliste')}>
        {([{key:'', label:'Alle Vorgänge', icon:ClipboardList}, {key:'triage', label:'Eingang prüfen', icon:Activity}, ...(company.dispatchAvailable ? [{key:'dispatch', label:'Zuweisen oder terminieren', icon:CalendarDays}, {key:'priority', label:'Priorisierte offene Vorgänge', icon:ShieldCheck}] : [])]).map(item =>
          <button type="button" key={item.key} aria-pressed={activeQueue === item.key} onClick={() => {setQueue(item.key);setCursor('');setFilter('');setPriority('');}}><item.icon size={19} aria-hidden/><span>{t(item.label)}</span></button>)}
      </div>}
      {companyOverview && !erp && <label className="work-queue-picker">{t('Vorgangsliste')}
        <select value={activeQueue} onChange={event => {
          setQueue(event.currentTarget.value); setCursor(''); setFilter(''); setPriority('');
        }}>
          <option value="">{t('Alle Vorgänge')}</option>
          <option value="triage">{t('Eingang prüfen')}</option>
          {company.dispatchAvailable && <option value="dispatch">{t('Zuweisen oder terminieren')}</option>}
          {company.dispatchAvailable && <option value="priority">{t('Priorisierte offene Vorgänge')}</option>}
          {availableQueues.map(key => <option key={key} value={key}>{t(documentQueueLinks[key].label)}</option>)}
        </select>
      </label>}
      <form className={'workspace-filters' + (isCompany && company.dispatchAvailable ? ' with-priority' : '')}
        onSubmit={e => {e.preventDefault(); setCursor(''); setFilter(''); setQuery(search.trim());}}>
        <label>{t("Vorgang suchen")}<input type="search" value={search} maxLength={160} placeholder={t("Titel eingeben")} onChange={e => {
          setSearch(e.target.value); if (!e.target.value) {setCursor(''); setQuery('');}
        }}/></label>
        <button type="submit" className="primary">{t("Suchen")}</button>
        <label>{t("Status")}<select value={filter} onChange={e => setFilter(e.target.value)}>
          <option value="">{t('Alle Status')}</option>{filters.map(value => <option key={value} value={value}>{t(states[value])}</option>)}
        </select></label>
        {isCompany && company.dispatchAvailable && <label>{t('Priorität')}
          <select aria-label={t('Priorität')} value={priority} onChange={event => {
            setPriority(event.currentTarget.value as RequestPriority | '');
            setCursor(''); setFilter('');
          }}>
            <option value="">{t('Alle Prioritäten')}</option>
            {Object.entries(priorityLabels).filter(([value]) => activeQueue !== 'priority' || value !== 'normal')
              .map(([value, name]) => <option key={value} value={value}>{t(name)}</option>)}
          </select>
        </label>}
        {erp && <label>{tr('Herkunft', 'Origin')}<select value={origin} onChange={event => {
          setOrigin(event.currentTarget.value); setProspectState(''); setCursor('');
        }}>
          <option value="">{tr('Alle Anfragen', 'All requests')}</option>
          <option value="prospect">{tr('Interessenten', 'Prospects')}</option>
          <option value="customer">{tr('Kunden', 'Customers')}</option>
        </select></label>}
        {erp && origin === 'prospect' && <label>{tr('Interessentenstatus', 'Prospect status')}
          <select value={prospectState} onChange={event => {setProspectState(event.currentTarget.value as ProspectState | ''); setCursor('');}}>
            <option value="">{tr('Alle Interessentenstatus', 'All prospect statuses')}</option>
            {prospectStates.map(state => <option key={state} value={state}>{prospectLabel(state, lang === 'en')}</option>)}
          </select></label>}
        <label>{t("Sortierung")}<select value={sort} onChange={e => setSort(e.target.value)}>
          <option value="recent">{t("Neueste zuerst")}</option>{!erp && <option value="appointment">{t("Termin")}</option>}<option value="title">{t("Titel A–Z")}</option>
        </select></label>
      </form>
      <Notice text={list.error}/>
      {!list.data && !list.error && <p role="status">{t("Vorgänge werden geladen …")}</p>}
      {list.data && visible.length === 0 && <p className="muted">{query || filter ? t("Keine passenden Vorgänge gefunden.") : t("Hier gibt es noch keine Vorgänge.")}</p>}
      {isCompany ? visible.length > 0 && <div className="request-table-wrap" role="region" aria-label={t('Servicevorgänge')} tabIndex={0}>
        <table className="request-table">
        <thead><tr><th scope="col">{t("Anfrage")}</th><th scope="col">{t("Status")}</th><th scope="col">{erp ? tr("Eingegangen", "Received") : t("Termin")}</th></tr></thead>
        <tbody>{visible.map(row => <tr key={row.id} data-priority={row.priority || 'normal'}><th scope="row"><a href={detailPath(row)}>{row.title}</a>
          <small>{row.serviceCategory ? t(row.serviceLabel ?? row.serviceCategory) : date(row.createdAt)}</small>
          {row.prospectState && <small>{tr('Interessent', 'Prospect')} · {prospectLabel(row.prospectState, lang === 'en')}</small>}</th>
          <td><Badge state={row.state}/>{row.priority && row.priority !== 'normal' &&
            <small className={'request-priority priority-' + row.priority}>{t('Priorität')} · {t(priorityLabels[row.priority])}</small>}</td>
          <td>{erp ? date(row.createdAt) : row.appointment ? date(row.appointment.startsAt) : t("Offen")}</td></tr>)}</tbody>
      </table></div> : <ul className="request-cards technician-cards">{visible.map(row => <li key={row.id}>
        <a className="request-card" href={detailPath(row)}><div><strong>{row.title}</strong>
          <small>{row.appointment ? date(row.appointment.startsAt) : t("Noch kein Termin")}</small></div><Badge state={row.state}/></a>
      </li>)}</ul>}
      {list.data?.nextCursor && <button onClick={() => setCursor(list.data!.nextCursor!)}>{t("Weitere Vorgänge")}</button>}
      {cursor && <button onClick={() => setCursor('')}>{t("Zur ersten Seite")}</button>}
    </section>}
    {isCompany && section === 'technicians' && <section id="technicians" className="panel"><h2>{t("Techniker")}</h2><Notice text={technicians.error}/>
      {!technicians.data && !technicians.error && <p role="status">{t("Techniker werden geladen …")}</p>}
      {selectedTech && <a href={base + '/betrieb#technicians'}>{t("Alle Fachkräfte anzeigen")}</a>}
      {directory?.length === 0 && <p className="muted">{t("Aktuell sind keine Techniker zuweisbar.")}</p>}
      {directory && <ul className="staff-directory">{directory.map(tech => <li key={tech.id}><UserRound aria-hidden/>{tech.name}</li>)}</ul>}
    </section>}
    {isCompany && company.inspectionSchedulesAvailable && section === 'inspection-schedules' && <InspectionSchedules api={api} token={session.csrfToken} base={base}/>}
    {isCompany && company.qualificationsAvailable && section === 'qualifications' && <QualificationRegister api={api} token={session.csrfToken}/>}
    {isCompany && company.instrumentsAvailable && section === 'instruments' && <InstrumentRegister api={api} token={session.csrfToken}/>}
    {isCompany && company.registerAvailable && section === 'register' && <AssetRegister api={api} base={base} token={session.csrfToken}/>}
    {isCompany && company.role === 'admin' && section === 'team' && <>
      <Team api={api} session={session}/><MailRecovery api={api} token={session.csrfToken}/>
      {company.handoverAvailable && <Panel><h2>{t('Übergabeverzeichnis')}</h2>
        <a className="text-link" href={sessionUrl(api + '/handover/inventory')} download>{t('Übergabeverzeichnis herunterladen')}</a>
      </Panel>}
      <CompanyPrivacyCases endpoint={api+'/privacy/cases'} token={session.csrfToken} requestPath={base+'/betrieb/anfragen'}/>
    </>}
    {isCompany && company.integrationsAvailable && company.edition === 'erp' && company.role === 'admin' &&
      section === 'integrations' && <ErpSyncStatus/>}
    {isCompany && company.integrationsAvailable && section === 'integrations' && <IntegrationInbox/>}
    {isCompany && company.integrationsAvailable && company.role === 'admin' && section === 'integrations' && <IntegrationMappings api={api} token={session.csrfToken} requestPath={base + '/betrieb/anfragen'}/>}
    {isCompany && company.outboundIntegrationsAvailable && section === 'integrations' && <OutboundIntegrationStatus token={session.csrfToken}/>}
    {isCompany && company.role === 'admin' && section === 'edition' && <>
      <CompanyEdition path={api}/>
      {erp && <ErpPortalPolicies company={company}/>}
      {erp && company.erpPortalEditing && <>
        <ErpVisibilitySettings api={api} token={session.csrfToken}/>
        <ErpProspectSettings api={api} token={session.csrfToken}/>
      </>}
    </>}
    {section === 'conversations' && company.companyRoomAvailable && <div id="conversations"><Chat session={session} channel="company" title="Unternehmenschat"/></div>}
  </>;
}

function ErpPortalPolicies({ company }: { company: Company }) {
  const { locale } = useOwnerLocale();
  const en = locale === 'en';
  const features: [string, boolean | undefined][] = [
    [en ? 'Customer request intake' : 'Kundenanfragen', company.intakeAvailable],
    [en ? 'Customer onboarding' : 'Kundeneinladungen', company.erpOnboarding],
    [en ? 'Portal appearance editing' : 'Portalgestaltung', company.erpPortalEditing],
    [en ? 'ERP synchronization' : 'ERP-Synchronisierung', company.integrationsAvailable],
    [en ? 'Company chat' : 'Unternehmenschat', company.companyRoomAvailable],
  ];
  return <section className="panel"><h2>{en ? 'Available portal features' : 'Verfügbare Portalfunktionen'}</h2>
    <dl className="erp-policy-list">{features.map(([label, enabled]) =>
      <div key={label}><dt>{label}</dt><dd>{enabled ? en ? 'Enabled' : 'Aktiv' : en ? 'Disabled' : 'Inaktiv'}</dd></div>)}</dl>
  </section>;
}

function ErpSyncStatus() {
  const {t, locale} = useOwnerLocale();
  const en = locale === 'en';
  const [revision, refresh] = useState(0);
  const result = useLoad<{ mapped: boolean; customers: number; contacts: number; pending: number; acknowledged: number;
    failedDeliveries: number; failedOperations: number; lastSuccessAt?: string; lastFailureCode?: string; lastFailureAt?: string }>(
    api + '/integrations/erp', revision);
  if (result.status === 404) return null;
  const data = result.data;
  return <section className="panel" aria-labelledby="erp-sync-title">
    <div className="section-line"><h2 id="erp-sync-title">{en ? 'ERP synchronization' : 'ERP-Synchronisierung'}</h2>
      <button className="text-button" onClick={() => refresh(value => value + 1)}>{t('Aktualisieren')}</button></div>
    <Notice text={result.error}/>
    {data && <>
      {!data.mapped && <p className="muted">{en ? 'This portal has no ERP tenant mapping.' : 'Dieses Portal hat keine ERP-Mandantenzuordnung.'}</p>}
      <p>{en ? 'Last successful synchronization' : 'Letzte erfolgreiche Synchronisierung'}{' · '}
        <strong>{data.lastSuccessAt ? date(data.lastSuccessAt) : en ? 'None yet' : 'Noch keine'}</strong></p>
      <dl className="workspace-metrics outbound-delivery-metrics">
        <div><dt>{en ? 'Customers' : 'Kunden'}</dt><dd>{data.customers}</dd></div>
        <div><dt>{en ? 'Contacts' : 'Kontakte'}</dt><dd>{data.contacts}</dd></div>
        <div><dt>{en ? 'Pending requests' : 'Offene Übertragungen'}</dt><dd>{data.pending}</dd></div>
        <div><dt>{en ? 'Acknowledged requests' : 'Bestätigte Übertragungen'}</dt><dd>{data.acknowledged}</dd></div>
        <div><dt>{en ? 'Failed deliveries' : 'Fehlgeschlagene Übertragungen'}</dt><dd>{data.failedDeliveries}</dd></div>
        <div><dt>{en ? 'Failed operations' : 'Fehlgeschlagene Vorgänge'}</dt><dd>{data.failedOperations}</dd></div>
      </dl>
      {data.lastFailureCode && data.lastFailureAt && <p className="muted">{en ? 'Last failure' : 'Letzter Fehler'}{' · '}
        {data.lastFailureCode}{' · '}{date(data.lastFailureAt)}</p>}
    </>}
  </section>;
}

function IntegrationInbox() {
  const {t} = useOwnerLocale();
  const [refresh, setRefresh] = useState(0);
  const inbox = useLoad<{ eventId: string; eventType: string; revision: number; receivedAt: string }[]>(
    api + '/integrations/inbox', refresh);
  return <section className="panel" id="integrations">
    <div className="section-line"><h2>{t("Eingegangene Integrationsereignisse")}</h2>
      <button className="text-button" onClick={() => setRefresh(x => x + 1)}>{t("Aktualisieren")}</button></div>
    <Notice text={inbox.error}/>
    {!inbox.data && !inbox.error && <p role="status">{t("Ereignisse werden geladen …")}</p>}
    {inbox.data?.length === 0 && <p className="muted">{t("Es sind noch keine signierten Ereignisse eingegangen.")}</p>}
    {inbox.data && inbox.data.length > 0 && <ul className="rows">
      {inbox.data.map(event => <li key={event.eventId}><span><strong>{event.eventType}</strong>
        <small>Revision {event.revision}</small></span><small>{date(event.receivedAt)}</small></li>)}
    </ul>}
  </section>;
}

function OutboundIntegrationStatus({token}: {token: string}) {
  const {t} = useOwnerLocale();
  const [revision, refresh] = useState(0);
  const result = useLoad<{ held: boolean; pending: number; failed: number; lastDelivered?: string }>(api + '/integrations/outbound', revision);
  return <section className="panel" aria-labelledby="outbound-delivery-title">
    <div className="section-line"><h2 id="outbound-delivery-title">{t('Ausgehende Serviceereignisse')}</h2>
      <button className="text-button" onClick={() => refresh(value => value + 1)}>{t('Aktualisieren')}</button></div>
    <Notice text={result.error}/>
    {!result.data && !result.error && <p role="status">{t('Zustellstatus wird geladen …')}</p>}
    {result.data && <>
      {result.data.held && <p className="muted">{t('Externe Webhook-Zustellung ist in dieser Umgebung gesperrt.')}</p>}
      <dl className="workspace-metrics outbound-delivery-metrics">
        <div><dt>{t('Ausstehend')}</dt><dd>{result.data.pending}</dd></div>
        <div><dt>{t('Fehlgeschlagen')}</dt><dd>{result.data.failed}</dd></div>
        <div><dt>{t('Zuletzt zugestellt')}</dt><dd>{result.data.lastDelivered ? date(result.data.lastDelivered) : t('Noch keine Zustellung')}</dd></div>
      </dl>
    </>}
    <OutboundRecovery endpoint={api + '/integrations/outbound/failures'} token={token}
      deliveryHeld={result.data?.held !== false} onResolved={() => refresh(value => value + 1)}/>
  </section>;
}

function ClaimRequest({ session, id }: { session: Session; id: string }) {
  const {t, locale} = useOwnerLocale();
  const en = locale === 'en';
  const prospect = session.native && new URLSearchParams(location.search).get('interessent') === '1';
  const cacheKey = 'claim:' + slug + ':' + id;
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  useEffect(() => {
    if (/^#[0-9a-f]{64}$/i.test(location.hash)) {
      sessionStorage.setItem(cacheKey, location.hash.slice(1));
      history.replaceState(null, '', location.pathname + location.search);
    }
  }, [cacheKey]);
  async function confirm(password?: FormDataEntryValue | null) {
    setBusy(true); setError('');
    try {
      await send(api + '/requests/' + id + (prospect ? '/prospect-claim' : '/claim'), { token: sessionStorage.getItem(cacheKey) || '', password }, session.csrfToken);
      sessionStorage.removeItem(cacheKey);
      location.replace(base + '/anfragen/' + id);
    } catch (x) { setError((x as Error).message); }
    finally { setBusy(false); }
  }
  return <Panel><h1>{prospect ? en ? 'Verify your prospect request' : 'Interessentenanfrage bestätigen'
    : t("Anfrage bestätigen")}</h1>
    <p>{prospect ? en ? 'Confirm your email to track the request and view replies.'
      : 'Bestätige deine E-Mail-Adresse, um die Anfrage und Antworten zu sehen.' : t("Verknüpfen Sie diese Anfrage mit Ihrem Konto.")}</p>
    {session.signedIn ? <button className="primary" onClick={() => void confirm()} disabled={busy}>{t("Anfrage bestätigen")}</button>
      : prospect ? <form className="stack" onSubmit={event => {
        event.preventDefault();
        void confirm(new FormData(event.currentTarget).get('password'));
      }}>
        <label>{en ? 'Password for a new account' : 'Passwort für ein neues Konto'}
          <input type="password" name="password" minLength={12} maxLength={128} autoComplete="new-password" required/>
        </label>
        <div className="company-workspace-links">
          <button className="primary" disabled={busy}>{t("Anfrage bestätigen")}</button>
          <a href={'/api/v1/login?returnTo=' + encodeURIComponent(location.pathname + location.search)}>
            {en ? 'Sign in with an existing account' : 'Mit bestehendem Konto anmelden'}</a>
        </div>
      </form> : <a className="primary" href={login}>{t("Anmelden und bestätigen")}</a>}
    <Notice text={error}/>
  </Panel>;
}
type RequestDetailTab = 'overview' | 'actions' | 'inspection' | 'inspection-publication' | 'report' | 'invoices' | 'messages' | 'internal' | 'timeline';

function RequestPriorityEditor({ row, token, refresh, saved, onSaved }: {
  row: Detail; token: string; refresh: () => void; saved: boolean; onSaved: (value: boolean) => void;
}) {
  const {t} = useOwnerLocale();
  const [value, setValue] = useState<RequestPriority>(row.priority ?? 'normal');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const retryKey = useRef(crypto.randomUUID());
  useEffect(() => {
    setValue(row.priority ?? 'normal');
    retryKey.current = crypto.randomUUID();
  }, [row.revision, row.priority]);
  return <section className="ticket-surface">
    <h2>{t('Disposition')}</h2>
    <form onSubmit={async event => {
      event.preventDefault();
      setBusy(true); setError(''); onSaved(false);
      try {
        await send(api + '/requests/' + row.id + '/commands', {action: 'set_priority', priority: value},
          token, retryKey.current, row.revision);
        onSaved(true);
        refresh();
      } catch (cause) {
        setError((cause as Error).message);
        if (cause instanceof ApiError && cause.status === 412) refresh();
      } finally {setBusy(false);}
    }}>
      <label>{t('Priorität')}<select aria-label={t('Priorität')} value={value} disabled={busy} onChange={event => {
        setValue(event.currentTarget.value as RequestPriority);
        retryKey.current = crypto.randomUUID();
        onSaved(false); setError('');
      }}>
        {Object.entries(priorityLabels).map(([key, name]) => <option value={key} key={key}>{t(name)}</option>)}
      </select></label>
      <button type="submit" disabled={busy || value === row.priority}>{t('Priorität speichern')}</button>
      <Notice text={error}/>
      {saved && <p role="status">{t('Priorität gespeichert.')}</p>}
    </form>
  </section>;
}

function RequestDetail({ session, id, portal, company, canCheckAvailability }: {
  session: Session; id: string; portal: Portal; company?: Company; canCheckAvailability: boolean;
}) {
  const {t} = useOwnerLocale();
  const [revision, setRevision] = useState(0);
  const [prioritySaved, setPrioritySaved] = useState(false);
  const [contactSaved, setContactSaved] = useState(false);
  const queue = portal === 'company' ? requestedDocumentQueue() : undefined;
  const [tab, setTab] = useState<RequestDetailTab>(() => queue ? documentQueueLinks[queue].tab : 'overview');
  const detail = useLoad<Detail>(session.signedIn ? api + '/requests/' + id : undefined, revision);
  const row = detail.data;
  if (!session.signedIn) return <Panel><h1>{t("Servicevorgang")}</h1>
    <a href={portal === 'customer' ? login : login + '&mode=workforce'}>{t("Anmelden")}</a></Panel>;
  if (!row) return <Panel>{detail.error ? <Notice text={detail.error}/> : <p role="status">{t("Vorgang wird geladen …")}</p>}</Panel>;

  // Permissions are provided by the request API; never synthesize missing actions in the UI.
  const options: { id: RequestDetailTab; label: string; icon: typeof ClipboardList }[] = [
    { id: 'overview', label: 'Überblick', icon: ClipboardList },
    ...(row.actions.length > 0 ? [{ id: 'actions' as const, label: 'Bearbeiten', icon: Activity }] : []),
    ...(row.inspectionAvailable ? [{ id: 'inspection' as const, label: 'Elektroprüfung', icon: ClipboardList }] : []),
    ...(row.inspectionPublicationAvailable ? [{ id: 'inspection-publication' as const, label: 'Kundenprotokoll', icon: FileText }] : []),
    ...(company?.reportsAvailable !== false ? [{ id: 'report' as const, label: 'Arbeitsbericht', icon: FileText }] : []),
    ...(portal !== 'technician' && company?.invoicesAvailable !== false ? [{ id: 'invoices' as const, label: 'Rechnungen', icon: Receipt }] : []),
    { id: 'messages', label: 'Nachrichten', icon: MessagesSquare },
    ...(row.canReadInternal ? [{ id: 'internal' as const, label: 'Interne Notizen', icon: ShieldCheck }] : []),
    { id: 'timeline', label: 'Verlauf', icon: History },
  ];
  const selected = options.some(item => item.id === tab) ? tab : 'overview';
  const overviewQueue = queue ?? (new URLSearchParams(location.search).get('queue') === 'priority' ? 'priority' : undefined);
  const back = base + (portal === 'company' ? overviewQueue ? '/betrieb?queue=' + overviewQueue + '#overview' : '/betrieb#requests'
    : portal === 'technician' ? '/technik#requests' : '/konto');
  const recentHistory = row.history.slice(-4).reverse();
  return <div className="request-workspace">
    <header className="request-workspace-header">
      <a className="request-workspace-back" href={back}><ArrowLeft size={17} aria-hidden/>{t("Zurück zu den Vorgängen")}</a>
      <div className="request-workspace-title-line">
        <div className="request-workspace-title">
          <p className="request-workspace-kicker">{t("Servicevorgang")} <span aria-hidden>·</span> {id.slice(0, 8)}</p>
          <h1>{row.title}</h1>
          <p>{t('Erstellt am')} {date(row.createdAt)} <span aria-hidden>·</span> {row.serviceCategory ? t(row.serviceLabel || row.serviceCategory) : t("Serviceanfrage")}</p>
        </div>
        <div><Badge state={row.state}/>{row.priority && row.priority !== 'normal' &&
          <small className="request-priority">{t('Priorität')} · {t(priorityLabels[row.priority])}</small>}</div>
      </div>
    </header>

    <div className="request-workspace-tabs" role="tablist" aria-label={t("Bereiche des Servicevorgangs")}>
      {options.map(item => <button key={item.id} type="button" role="tab"
        id={'ticket-tab-' + item.id} aria-controls="ticket-panel" aria-selected={selected === item.id}
        tabIndex={selected === item.id ? 0 : -1}
        onKeyDown={event => {
          if (event.key !== 'ArrowRight' && event.key !== 'ArrowLeft' && event.key !== 'Home' && event.key !== 'End') return;
          event.preventDefault();
          const current = options.findIndex(option => option.id === selected);
          const nextIndex = event.key === 'Home' ? 0 : event.key === 'End' ? options.length - 1 :
            (current + (event.key === 'ArrowRight' ? 1 : -1) + options.length) % options.length;
          setTab(options[nextIndex].id);
          const nextId = options[nextIndex].id;
          requestAnimationFrame(() => document.getElementById('ticket-tab-' + nextId)?.focus());
        }}
        onClick={() => setTab(item.id)}>
        <item.icon size={17} strokeWidth={1.9} aria-hidden/><span>{t(item.label)}</span>
      </button>)}
    </div>
    <label className="request-workspace-mobile-tab">{t('Bereich auswählen')}
      <select aria-label={t("Bereich des Servicevorgangs")} value={selected} onChange={event => setTab(event.target.value as RequestDetailTab)}>
        {options.map(item => <option key={item.id} value={item.id}>{t(item.label)}</option>)}
      </select>
    </label>

    <div className="request-workspace-content" role="tabpanel" id="ticket-panel" aria-labelledby={'ticket-tab-' + selected} tabIndex={0}>
      {selected === 'overview' && <div className="request-workspace-overview">
        <div className="request-workspace-primary">
          {row.prospect && <ErpProspectPanel api={api} token={session.csrfToken} request={row} refresh={() => setRevision(value => value + 1)}/>}
          <section className="ticket-surface" aria-labelledby="ticket-description">
            <div className="ticket-surface-heading"><div className="ticket-heading-icon"><ClipboardList size={18} aria-hidden/></div>
              <div><h2 id="ticket-description">{t("Anfrage im Überblick")}</h2><p>{t("Beschreibung und wichtige Angaben")}</p></div></div>
            <p className="ticket-description preserve">{row.description}</p>
            {!!row.intakeAnswers?.length && <dl>{row.intakeAnswers.map((answer, index) =>
              <div key={index}><dt>{answer.label}</dt><dd>{answer.value}</dd></div>)}</dl>}
            {row.photos?.length > 0 && <div className="ticket-attachments">
              <h3><FileText size={16} aria-hidden/> {t('Anhänge')} <span>{row.photos.length}</span></h3>
              <div className="ticket-attachment-list">{row.photos.map(photo => photo.scanStatus === 'clean'
                ? <a key={photo.id} className="ticket-attachment" href={sessionUrl(api + '/requests/' + id + '/photos/' + photo.id)}>
                  <FileText size={17} aria-hidden/>{t('Foto {count} herunterladen',{count:photo.ordinal})}
                </a>
                : <span key={photo.id} className="ticket-attachment unavailable">{t('Foto')} {photo.ordinal} · {photo.scanStatus === 'pending' ? t("Wird geprüft") : t("Nicht verfügbar")}</span>)}</div>
            </div>}
          </section>
          {portal !== 'customer' && row.canReadInternal && company?.reportsAvailable !== false &&
            <WorkPhotos requestUrl={api + '/requests/' + id} token={session.csrfToken}/>}
          {company?.technicianAvailable !== false && <section className="ticket-surface ticket-appointment" aria-labelledby="ticket-appointment-heading">
            <div className="ticket-surface-heading"><div className="ticket-heading-icon"><CalendarDays size={18} aria-hidden/></div>
              <div><h2 id="ticket-appointment-heading">{t("Einsatztermin")}</h2><p>{t("Zeitpunkt und Anfahrtsstatus")}</p></div></div>
            {row.appointment ? <div className="ticket-appointment-body">
              <div className="ticket-datetime"><strong>{date(row.appointment.startsAt)}</strong>
                <span>{t('bis')} {date(row.appointment.endsAt)} {t('Uhr')} · Europe/Berlin</span></div>
              <Badge state={row.appointment.arrivalStatus}/>
              {row.appointment.customerConfirmedAt && <small>{t('Bestätigt am')} {date(row.appointment.customerConfirmedAt)}</small>}
              {row.appointment.updatedAt && <small>{t('Aktualisiert am')} {date(row.appointment.updatedAt)}</small>}
              {row.appointment.customerNote && <p className="preserve ticket-appointment-note">{row.appointment.customerNote}</p>}
            </div> : <div className="ticket-empty"><CalendarDays size={22} aria-hidden/><p>{t("Es ist noch kein Einsatztermin vereinbart.")}</p></div>}
          </section>}
        </div>
        <aside className="request-workspace-aside" aria-label={t("Weitere Vorgangsdetails")}>
          {portal === 'company' && row.canChangePriority &&
            <RequestPriorityEditor row={row} token={session.csrfToken} saved={prioritySaved} onSaved={setPrioritySaved}
              refresh={() => setRevision(value => value + 1)}/>}
          <section className="ticket-surface ticket-contact">
            <h2>{t("Kontakt")}</h2>
            {row.contactName ? <><div className="ticket-contact-avatar"><UserRound size={20} aria-hidden/></div>
              <strong>{row.contactName}</strong>
              {row.contactPhone && <a href={'tel:' + row.contactPhone}>{row.contactPhone}</a>}</>
              : <p className="muted">{t("Keine Kontaktdaten in dieser Ansicht.")}</p>}
            {contactSaved && <p role="status">{t('Kontaktdaten gespeichert.')}</p>}
            {portal === 'customer' && row.canCorrectContact && <RequestContactEditor row={row} token={session.csrfToken}
              saved={() => {setContactSaved(true); setRevision(value => value + 1);}}/>}
          </section>
          {portal === 'customer' && <CustomerPrivacyCases endpoint={api+'/requests/'+id+'/privacy/cases'} token={session.csrfToken}/>}
          <section className="ticket-surface ticket-recent-history">
            <div className="ticket-surface-heading ticket-surface-heading-inline"><h2>{t("Letzte Aktivitäten")}</h2>
              <button type="button" onClick={() => setTab('timeline')}>{t("Alle ansehen")}</button></div>
            {recentHistory.length === 0
              ? <p className="ticket-timeline-empty">{t("Noch keine Statusänderungen erfasst.")}</p>
              : <ol className="ticket-timeline-mini">{recentHistory.map((entry, index) =>
                  <li key={index}><strong>{t(states[entry.state] || entry.state)}</strong><time dateTime={entry.at}>{date(entry.at)}</time></li>)}</ol>}
          </section>
          {row.actions.length > 0 && <button className="ticket-quick-action" onClick={() => setTab('actions')}>
            {t('Vorgang bearbeiten')}<ChevronRight size={17} aria-hidden/>
          </button>}
        </aside>
      </div>}

      {selected === 'actions' && row.actions.length > 0 && <div className="ticket-focus-view ticket-actions-view">
        <Commands key={row.revision} row={row} session={session} canCheckAvailability={canCheckAvailability}
          refresh={() => setRevision(value => value + 1)}/>
      </div>}
      {selected === 'inspection' && row.inspectionAvailable && <div className="ticket-focus-view"><InspectionPanel api={api} base={base} id={id} token={session.csrfToken}/></div>}
      {selected === 'inspection-publication' && row.inspectionPublicationAvailable && <div className="ticket-focus-view"><InspectionPublicationPanel api={api} id={id} token={session.csrfToken}/></div>}
      {selected === 'report' && <div className="ticket-focus-view">
        <ReportPanel id={id} session={session}/></div>}
      {selected === 'invoices' && <div className="ticket-focus-view">
        <InvoicesPanel id={id} session={session}/></div>}
      {selected === 'messages' && <div className="ticket-focus-view"><Chat session={session} id={id} channel="customer" title="Nachrichten zur Anfrage"/></div>}
      {selected === 'internal' && row.canReadInternal && <div className="ticket-focus-view">
        <Chat session={session} id={id} channel="internal" title="Interne Notizen"/></div>}
      {selected === 'timeline' && <section className="ticket-surface ticket-full-history">
        <div className="ticket-surface-heading"><div className="ticket-heading-icon"><History size={18} aria-hidden/></div>
          <div><h2>{t("Vorgangsverlauf")}</h2><p>{t("Chronologie aller Statusänderungen")}</p></div></div>
        <ol className="ticket-timeline-full">{[...row.history].reverse().map((entry, index) => <li key={index}>
          <strong>{t(states[entry.state] || entry.state)}</strong><time dateTime={entry.at}>{date(entry.at)}</time>
          {entry.privateNote && <p className="preserve">{entry.privateNote}</p>}</li>)}</ol>
      </section>}
    </div>
  </div>;
}

const reportStates: Record<string, string> = {
  submitted: 'Zur Prüfung eingereicht', rejected: 'Zur Überarbeitung zurückgegeben',
  approved: 'Geprüft', published: 'Veröffentlicht', superseded: 'Durch neue Version ersetzt', revoked: 'Veröffentlichung widerrufen',
};
const reportActions: Record<string, string> = {
  submit: 'Bericht einreichen', approve: 'Bericht genehmigen', reject: 'Zur Überarbeitung zurückgeben',
  publish: 'Für den Kunden veröffentlichen', revoke: 'Veröffentlichung widerrufen',
};

function ReportPanel({ id, session }: { id: string; session: Session }) {
  const {t} = useOwnerLocale();
  const url = api + '/requests/' + id + '/report';
  const [reload, setReload] = useState(0);
  const report = useLoad<ReportView>(url, reload);
  const data = report.data;
  const current = data?.versions?.[0];
  const download = (version: number) => sessionUrl(url + '/versions/' + version + '/pdf');

  return <Panel>
    <div className="panel-heading"><h2>{t("Arbeitsbericht")}</h2>
      {data?.versions && <button className="link" onClick={() => setReload(x => x + 1)}>{t("Bericht aktualisieren")}</button>}
    </div>
    <Notice text={report.error}/>
    {!data && !report.error && <p role="status">{t("Arbeitsbericht wird geladen …")}</p>}
    {data?.processingAvailable === false && <p className="notice">{t("Die Bearbeitung von Arbeitsberichten ist deaktiviert. Vorhandene Berichte bleiben verfügbar.")}</p>}
    {data && (data.versions ? <>
      {current ? <p><strong>{t('Version')} {current.version}</strong> · {t(reportStates[current.status])}</p> :
        <p className="muted">{t("Für diesen Vorgang liegt noch kein Arbeitsbericht vor.")}</p>}
      {current?.status === 'approved' && !data.pdfReady &&
        <p role="status">{t("Das PDF wird erstellt. Aktualisieren Sie den Bericht, um den Stand zu prüfen.")}</p>}
      {current && data.pdfReady && <p><a href={download(current.version)}>{t('PDF zu Version {count} herunterladen',{count:current.version})}</a></p>}
      {data.versions.length > 0 && <div className="report-history">{data.versions.map(version =>
        <details key={version.version}><summary>{t('Version')} {version.version} · {t(reportStates[version.status])}</summary>
          <small>{t('Eingereicht am')} {date(version.submittedAt)}</small>
          {version.reviewReason && <p className="notice">{t('Rückmeldung zur Überarbeitung:')} {version.reviewReason}</p>}
          <ul>{version.activities.map((item, index) => <li key={index}>{item.description} · {item.minutes} Min.</li>)}</ul>
          <p className="preserve"><strong>{t("Ergebnis")}</strong><br/>{version.result}</p>
          {version.materials && <p className="preserve"><strong>{t("Material")}</strong><br/>{version.materials}</p>}
        </details>)}</div>}
      {!!data.actions?.length && <ReportForm url={url} data={data} session={session} refresh={() => setReload(x => x + 1)}/>}
    </> : data.published ?
      <p><a href={download(data.published.version)}>{t("Arbeitsbericht als PDF herunterladen")}</a><small>
        {t('Version')} {data.published.version} · {t('Veröffentlicht am')} {date(data.published.publishedAt)}
      </small></p> : <p className="muted">{t("Hier erscheint Ihr Arbeitsbericht, sobald er veröffentlicht wurde.")}</p>)}
  </Panel>;
}

function ReportForm({ url, data, session, refresh }: { url: string; data: ReportView; session: Session; refresh: () => void }) {
  const {t} = useOwnerLocale();
  const current = data.versions?.[0];
  const template = current?.status === 'rejected' ? current : undefined;
  const [rows, setRows] = useState(() => (template?.activities || [{ description: '', minutes: undefined }])
    .map(item => ({ ...item, id: crypto.randomUUID() })));
  const [action, setAction] = useState(data.actions![0]);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  async function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault(); setError(''); setBusy(true);
    const form = new FormData(e.currentTarget);
    const body = action === 'submit' ? {
      action, result: form.get('result'), materials: form.get('materials'),
      activities: rows.map(row => ({ description: form.get(row.id), minutes: Number(form.get(row.id + '-minutes')) })),
    } : { action, version: action === 'revoke' ? data.publishedVersion : current?.version, reason: form.get('reason') };
    try {
      await send(url + '/commands', body, session.csrfToken, crypto.randomUUID(), data.revision);
      refresh();
    } catch (x) { setError((x as Error).message); }
    finally { setBusy(false); }
  }
  return <form onSubmit={submit}>
    <label>{t("Aktion für den Arbeitsbericht")}<select value={action} onChange={e => setAction(e.target.value)}>
      {data.actions!.map(key => <option key={key} value={key}>{t(reportActions[key])}</option>)}
    </select></label>
    {action === 'submit' && <>
      {rows.map((item, index) => <div className="report-activity" key={item.id}>
        <label>{t('Tätigkeit {count}',{count:index+1})}<input name={item.id} defaultValue={item.description} maxLength={240} required/></label>
        <label>{t("Dauer in Minuten")}<input name={item.id + '-minutes'} defaultValue={item.minutes} type="number" min={1} max={1440} required/></label>
        {rows.length > 1 && <button type="button" onClick={() => setRows(rows.filter(x => x.id !== item.id))}>{t("Entfernen")}<span className="sr-only"> · Tätigkeit {index + 1}</span></button>}
      </div>)}
      {rows.length < 12 && <button type="button" onClick={() => setRows([...rows, { id: crypto.randomUUID(), description: '', minutes: undefined }])}>{t("Tätigkeit hinzufügen")}</button>}
      <label>{t("Ergebnis")}<textarea name="result" rows={3} defaultValue={template?.result} maxLength={3000} required/></label>
      <label>{t("Material")} <small>{t("Falls Material verwendet wurde.")}</small><textarea name="materials" rows={2} defaultValue={template?.materials} maxLength={2000}/></label>
    </>}
    {action === 'reject' && <label>{t("Begründung")}<textarea name="reason" maxLength={500} rows={2} required/></label>}
    <button className={['revoke','reject'].includes(action) ? 'primary ts-danger-action' : 'primary'} disabled={busy}>{busy ? t("Wird gespeichert …") : t(reportActions[action])}</button>
    <Notice text={error}/>
  </form>;
}

const invoiceStatus: Record<string, string> = {
  uploaded: 'In Prüfung', approved: 'Genehmigt', rejected: 'Zurückgegeben',
  published: 'Veröffentlicht', superseded: 'Durch neue Version ersetzt', revoked: 'Veröffentlichung widerrufen',
};
const invoiceScan: Record<string, string> = {
  pending: 'Sicherheitsprüfung läuft', clean: 'Sicherheitsprüfung bestanden',
  quarantined: 'In Quarantäne', failed: 'Sicherheitsprüfung fehlgeschlagen',
};
const invoiceActions: Record<string, string> = {
  upload: 'Neue Version hochladen', approve: 'Rechnung genehmigen', reject: 'Zurückgeben',
  publish: 'Für den Kunden veröffentlichen', revoke: 'Veröffentlichung widerrufen',
};

function InvoicesPanel({ id, session }: { id: string; session: Session }) {
  const {t} = useOwnerLocale();
  const [reload, setReload] = useState(0);
  const [cursor, setCursor] = useState('');
  const url = api + '/requests/' + id + '/invoices';
  const invoices = useLoad<{ processingAvailable?: boolean; canUpload: boolean; items: InvoiceItem[]; nextCursor?: string }>(
    url + (cursor ? '?cursor=' + encodeURIComponent(cursor) : ''), reload);
  const refresh = () => setReload(x => x + 1);
  return <Panel>
    <div className="panel-heading"><h2>{t("Rechnungen")}</h2>
      {invoices.data && (invoices.data.canUpload || invoices.data.items.some(x => x.revision !== null)) &&
        <button className="link" onClick={refresh}>{t("Rechnungen aktualisieren")}</button>}
    </div>
    <Notice text={invoices.error}/>
    {!invoices.data && !invoices.error && <p role="status">{t("Rechnungen werden geladen …")}</p>}
    {invoices.data?.processingAvailable === false && <p className="notice">{t("Die Rechnungsbearbeitung ist deaktiviert. Vorhandene Rechnungen bleiben verfügbar.")}</p>}
    {invoices.data?.items.length === 0 && <p className="muted">{t("Für diesen Vorgang sind noch keine Rechnungen verfügbar.")}</p>}
    {invoices.data?.items.map(invoice => <InvoiceRow key={invoice.id} invoice={invoice} url={url} session={session} refresh={refresh}/>)}
    {invoices.data?.nextCursor && <button onClick={() => setCursor(invoices.data!.nextCursor!)}>{t("Weitere Rechnungen")}</button>}
    {cursor && <button onClick={() => setCursor('')}>{t("Zur ersten Seite")}</button>}
    {invoices.data?.canUpload && <InvoiceUploadForm url={url} session={session} refresh={refresh}/>}
  </Panel>;
}

function InvoiceRow({ invoice, url, session, refresh }: { invoice: InvoiceItem; url: string; session: Session; refresh: () => void }) {
  const {t} = useOwnerLocale();
  const [showHistory, setShowHistory] = useState(false);
  const [cursor, setCursor] = useState<number>();
  const [action, setAction] = useState(invoice.actions[0]);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const itemUrl = url + '/' + invoice.id;
  const history = useLoad<{ items: InvoiceVersion[]; nextCursor?: number }>(
    showHistory ? itemUrl + (cursor ? '?before=' + cursor : '') : undefined);
  const internal = invoice.revision != null;
  async function change(e: FormEvent<HTMLFormElement>) {
    e.preventDefault(); setError(''); setBusy(true);
    const reason = new FormData(e.currentTarget).get('reason');
    try {
      await send(itemUrl + '/commands', { action, reason, version: action === 'revoke' ? invoice.publishedVersion : invoice.version },
        session.csrfToken, crypto.randomUUID(), invoice.revision ?? undefined);
      refresh();
    } catch (x) { setError((x as Error).message); }
    finally { setBusy(false); }
  }
  return <div className="invoice-item">
    <p><strong>{invoice.originalName}</strong>
      <small>{internal
        ? `Version ${invoice.version} · ${t(invoiceStatus[invoice.status])} · ${t(invoiceScan[invoice.scanStatus])}`
        : invoice.publishedAt && t('Veröffentlicht am') + ' ' + date(invoice.publishedAt)}</small>
    </p>
    {invoice.canDownload && <p><a href={sessionUrl(itemUrl + '/versions/' + invoice.version + '/download')}>{t("Original herunterladen")}</a></p>}
    {internal && <button className="link" aria-expanded={showHistory} onClick={() => { setShowHistory(!showHistory); setCursor(undefined); }}>
      {t(showHistory ? 'Versionsverlauf ausblenden' : 'Versionsverlauf anzeigen')}
    </button>}
    {history.data && <ul className="rows">{history.data.items.map(version => <li key={version.version}>
      <span><strong>{t('Version')} {version.version} · {version.originalName}</strong>
        <small>{t(invoiceStatus[version.status])} · {t(invoiceScan[version.scanStatus])}</small>
        {version.reviewReason && <small>{version.reviewReason}</small>}
      </span><small>{date(version.uploadedAt)}</small>
    </li>)}</ul>}
    {history.data?.nextCursor && <button onClick={() => setCursor(history.data!.nextCursor)}>{t("Ältere Versionen")}</button>}
    {cursor && <button onClick={() => setCursor(undefined)}>{t("Neueste Versionen")}</button>}
    <Notice text={history.error || error}/>
    {!!invoice.actions.length && <>
      <label>{t("Aktion für die Rechnung")}<select value={action} onChange={e => setAction(e.target.value)}>
        {invoice.actions.map(a => <option key={a} value={a}>{t(invoiceActions[a])}</option>)}
      </select></label>
      {action === 'upload' ? <InvoiceUploadForm url={url} invoice={invoice} session={session} refresh={refresh}/> :
        <form onSubmit={change}>
          {action === 'reject' && <label>{t("Begründung")}<textarea name="reason" maxLength={500} rows={2} required/></label>}
          <button className={['revoke','reject'].includes(action) ? 'primary ts-danger-action' : 'primary'} disabled={busy}>{t(invoiceActions[action])}</button>
        </form>}
    </>}
  </div>;
}

function InvoiceUploadForm({ url, invoice, session, refresh }: { url: string; invoice?: InvoiceItem; session: Session; refresh: () => void }) {
  const {t} = useOwnerLocale();
  const [fileName, setFileName] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  async function upload(e: FormEvent<HTMLFormElement>) {
    e.preventDefault(); setError(''); setBusy(true);
    const file = new FormData(e.currentTarget).get('invoice');
    try {
      if (!(file instanceof File) || file.size < 1 || file.size > 10 * 1024 * 1024)
        throw new Error(t('Bitte wählen Sie eine Datei mit höchstens 10 MB.'));
      await uploadInvoice(url, file, session.csrfToken, invoice);
      refresh();
    } catch (x) { setError((x as Error).message); }
    finally { setBusy(false); }
  }
  return <form onSubmit={upload} className="ts-document-upload-form">
    <label className="ts-upload-field">
      <span className="ts-upload-caption">{invoice ? t("Korrigiertes Original") : t("Rechnungsoriginal")}
        <small>{t("PDF oder XML · Maximal 10 MB")}</small>
      </span>
      <span className="ts-upload-visual">
        <span className="ts-upload-icon"><UploadCloud size={22} aria-hidden/></span>
        <span className="ts-upload-copy"><strong>{fileName || t("Datei auswählen")}</strong>
          <small>{fileName ? t("Andere Datei auswählen") : t("Zum Hochladen klicken oder Datei auswählen")}</small>
        </span>
        <span className="ts-upload-pill">{t("Durchsuchen")}</span>
      </span>
      <input type="file" className="ts-upload-native" name="invoice" accept=".pdf,.xml" required
        onChange={event => setFileName(event.target.files?.[0]?.name || '')}/>
    </label>
    <button className="primary" disabled={busy || !fileName}>{busy ? t("Wird hochgeladen …") : t("Datei hochladen")}</button>
    <Notice text={error}/>
  </form>;
}

function Commands({ row, session, refresh, canCheckAvailability }: {
  row: Detail; session: Session; refresh: () => void; canCheckAvailability: boolean;
}) {
  const {t} = useOwnerLocale();
  const [action, setAction] = useState(row.actions[0]);
  const [bookWithAssignment, setBookWithAssignment] = useState(false);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const technicians = useLoad<{ id: string; name: string }[]>(action === 'assign' ? api + '/technicians' : undefined);
  const [slotQuery, setSlotQuery] = useState('');
  const [slotCheck, setSlotCheck] = useState(0);
  const bookSlot = action === 'schedule' || action === 'assign' && bookWithAssignment && canCheckAvailability;
  const availability = useLoad<{ items: {name: string; booked: boolean; unavailable?: 'absence' | 'outside_hours'}[] }>(
    bookSlot && slotQuery ? api + '/dispatch/availability?' + slotQuery : undefined, slotCheck);
  const assigned = availability.data?.items[0];
  function checkSlot(form: HTMLFormElement) {
    if (!form.reportValidity()) return;
    const data = new FormData(form);
    const query = new URLSearchParams({
      requestId: row.id, start: String(data.get('startsAt')), end: String(data.get('endsAt')),
      startFold: String(data.get('startsAtFold')), endFold: String(data.get('endsAtFold')),
    });
    if (action === 'assign') query.set('technicianId', String(data.get('technicianId')));
    setSlotQuery(query.toString());
    setSlotCheck(value => value + 1);
  }
  async function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault(); setError(''); setBusy(true);
    const data = new FormData(e.currentTarget);
    const body: Record<string, string> = { action };
    if (action === 'assign') body.technicianId = String(data.get('technicianId'));
    if (action === 'arrival') body.arrivalStatus = String(data.get('arrivalStatus'));
    try {
      if (bookSlot) {
        body.startsAtLocal = String(data.get('startsAt'));
        body.endsAtLocal = String(data.get('endsAt'));
        body.startsAtFold = String(data.get('startsAtFold'));
        body.endsAtFold = String(data.get('endsAtFold'));
      }
      if (data.has('note')) body.note = String(data.get('note'));
      await send(api + '/requests/' + row.id + '/commands', body, session.csrfToken, crypto.randomUUID(), row.revision); refresh(); }
    catch (x) { setError((x as Error).message); }
    finally { setBusy(false); }
  }
  return <Panel><h2>{t("Vorgang bearbeiten")}</h2><form onSubmit={submit} onChange={() => setSlotQuery('')}>
    <label>{t("Aktion")}<select aria-label={t("Aktion")} value={action} onChange={e => setAction(e.target.value)}>
      {row.actions.map(key => <option key={key} value={key}>{t(actions[key])}</option>)}
    </select></label>
    {action === 'assign' && <><SearchableSelect label={t("Fachkraft")} name="technicianId" required options={technicians.data ?? []}
      onSelection={() => setSlotQuery('')}/>
      {canCheckAvailability && <label className="working-restriction"><input type="checkbox" checked={bookWithAssignment}
        onChange={event => setBookWithAssignment(event.currentTarget.checked)}/>{t('Gleichzeitig einen Termin vereinbaren')}</label>}
      <Notice text={technicians.error}/></>}
    {bookSlot && <>
      <div className="appointment-slot-fields">
        <label>{t("Beginn (Berliner Zeit)")}<input name="startsAt" type="datetime-local" required/></label>
        <label>{t("Ende (Berliner Zeit)")}<input name="endsAt" type="datetime-local" required/></label>
      </div>
      <details><summary>{t("Falls eine Uhrzeit durch die Zeitumstellung doppelt vorkommt")}</summary>
        <div className="columns">
          <label>{t("Beginn")}<select name="startsAtFold"><option value="">{t("Keine Auswahl")}</option>
            <option value="earlier">{t("Erste Stunde")}</option><option value="later">{t("Zweite Stunde")}</option>
          </select></label>
          <label>{t("Ende")}<select name="endsAtFold"><option value="">{t("Keine Auswahl")}</option>
            <option value="earlier">{t("Erste Stunde")}</option><option value="later">{t("Zweite Stunde")}</option>
          </select></label>
        </div>
      </details>
      {canCheckAvailability && <>
        <button type="button" disabled={busy} onClick={event => {
          if (event.currentTarget.form) checkSlot(event.currentTarget.form);
        }}>{t(action === 'assign' ? 'Belegung der ausgewählten Fachkraft prüfen' : 'Belegung der zugewiesenen Fachkraft prüfen')}</button>
        {slotQuery && <div role="status">
          {availability.error || (availability.data
            ? assigned ? assigned.name + ' · ' + t(slotAvailabilityLabel(assigned))
              : t('Die zugewiesene Fachkraft ist nicht aktiv.')
            : t('Belegung wird geprüft …'))}
        </div>}
      </>}
    </>}
    {(bookSlot || action === 'appointment_note') && <label>{t("Hinweis für den Kunden")}<textarea name="note"
      maxLength={500} rows={2} defaultValue={row.appointment?.customerNote}/></label>}
    {action === 'reopen' && <label>{t("Interner Grund für die Wiedereröffnung")}<textarea name="note" required maxLength={500} rows={2}/></label>}
    {action === 'arrival' && <label>{t("Anfahrt")}<select aria-label={t("Anfahrt")} name="arrivalStatus">
      <option value="departed">{t("Unterwegs")}</option><option value="delayed">{t("Verspätet")}</option><option value="arrived">{t("Vor Ort")}</option>
    </select></label>}
    <button className={['cancel','reopen'].includes(action) ? 'primary ts-danger-action' : 'primary'} disabled={busy}>{action === 'confirm_appointment' ? t("Termin bestätigen") : t("Änderung speichern")}</button><Notice text={error || technicians.error}/>
  </form></Panel>;
}

function Chat({ session, id, channel, title }: { session: Session; id?: string; channel: string; title: string }) {
  const {t} = useOwnerLocale();
  const baseUrl = api + '/rooms/' + channel + (id ? '?requestId=' + id : '');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const {items, error: roomError, older, loadingOlder, live, actions} = useConversation(slug, channel, id, baseUrl);
  const retry = useRef<{ url: string; body: string; key: ReturnType<typeof crypto.randomUUID> } | undefined>(undefined);
  async function sendMessage(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (busy) return;
    setError(''); setBusy(true);
    const form = e.currentTarget;
    const body = String(new FormData(form).get('body') ?? '');
    if (retry.current?.url !== baseUrl || retry.current.body !== body)
      retry.current = { url: baseUrl, body, key: crypto.randomUUID() };
    try {
      await send(baseUrl, { body }, session.csrfToken, retry.current.key);
      retry.current = undefined;
      form.reset();
      actions.current.refresh();
    } catch (x) { setError((x as Error).message); }
    finally { setBusy(false); }
  }
  return <Panel><div className="panel-heading"><h2>{t(title)}</h2><button className="link" onClick={() => actions.current.refresh()}>{t("Aktualisieren")}</button></div>
    <Notice text={roomError ? t(roomError) : error}/>
    {!items && !roomError && <p role="status">{t("Nachrichten werden geladen …")}</p>}
    {items && <>
      {!live && <p className="muted" role="status">{t("Live-Verbindung wird wiederhergestellt.")}</p>}
      {older && <button disabled={loadingOlder} onClick={() => actions.current.loadOlder()}>{t("Ältere Nachrichten")}</button>}
      {items.length === 0 && <p className="muted">{t("Noch keine Nachrichten.")}</p>}
      <ul className="messages">{items.map(m => <li key={m.sequence}>
        <strong>{m.author}</strong><small>{date(m.sentAt)}</small><p className="preserve">{m.body}</p>
      </li>)}</ul>
      <form onSubmit={sendMessage}>
        <label>{t("Nachricht")}<textarea name="body" rows={2} maxLength={2000} required/></label>
        <button className="primary" disabled={busy}>{t("Nachricht senden")}</button>
      </form>
    </>}
  </Panel>;
}

