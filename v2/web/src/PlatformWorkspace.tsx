import { useRef, useState } from 'react';
import type { FormEvent, ReactNode } from 'react';
import {
  Activity, ArrowLeft, ArrowUpRight, Building2, ChevronRight, ClipboardList, FileLock2,
  History, LayoutDashboard, MapPin, Palette, Plug, Plus, Search, Settings, ShieldCheck, UsersRound,
} from 'lucide-react';
import { send, type Session } from './api';
import { LoadingState, MetricStrip, PageHeading } from './ProductUI';
import { Branches } from './Branches';
import { CompanyDomains } from './CompanyDomains';
import { CompanyEdition } from './CompanyEdition';
import { CompanyFeatures } from './CompanyFeatures';
import { CompanyLogoEditor } from './CompanyLogoEditor';
import { ErpRegistration } from './ErpRegistration';
import { useOwnerLocale } from './ownerLocale';
import { PlatformSystemStatus } from './PlatformSystemStatus';
import { plans, PolicyCenter } from './PolicyCenter';
import { ScopedFeatures } from './ScopedFeatures';
import { InitialAdminSetup } from './Team';
import { useLoad } from './useLoad';

export type PlatformCompany = {
  slug: string; name: string; accent: string; edition?: 'standalone' | 'erp'; companyActive?: boolean;
  logoVersion?: number | null; planCode: string; lifecycle: 'active' | 'suspended' | 'deactivated'; revision: number;
};
type Overview = {
  items: PlatformCompany[]; nextCursor?: string; erpRegistrationEnabled?: boolean;
  totals?: { portals: number; active: number; suspended: number; erp: number } | null;
};
type AuditEntry = { id: string; slug: string; action: string; reason?: string; recordedAt: string };
const platformApi = '/api/v1/platform';
const directory = '/plattform#companies';
const companyState = { active: 'Aktiv', suspended: 'Gesperrt', deactivated: 'Deaktiviert' };
const platformAction: Record<string, string> = {
  provision: 'Unternehmen anlegen', brand: 'Marke ändern', plan: 'Tarif ändern', edition: 'Edition ändern',
  branch: 'Standort ändern', branch_assignment: 'Standortzuordnung ändern', scoped_feature: 'Funktionssperre ändern',
  feature: 'Funktion konfigurieren', features: 'Mehrere Funktionen konfigurieren', form: 'Anfrageformular ändern',
  logo_publish: 'Firmenlogo veröffentlicht', logo_remove: 'Firmenlogo entfernt', suspend: 'Portal sperren',
  activate: 'Portal aktivieren', deactivate: 'Unternehmen deaktivieren',
  initial_admin_invited: 'Erste Administration eingeladen', initial_admin_revoked: 'Erste Einladung widerrufen',
};

function Notice({ text }: { text: string }) {
  return text ? <p className="notice" role="alert">{text}</p> : null;
}

function Panel({ children }: { children: ReactNode }) {
  return <section className="panel">{children}</section>;
}

function CompanyStatus({ company }: { company: PlatformCompany }) {
  const { t } = useOwnerLocale();
  const status = company.lifecycle === 'active' && company.companyActive === false ? 'suspended' : company.lifecycle;
  return <span className={'company-status company-status-' + status}>{t(companyState[status])}</span>;
}

const editionLabel = (company: PlatformCompany) => company.edition === 'erp' ? 'ZIEMER ERP Edition' : 'Standalone Edition';

function companyLocation(slug: string, section?: string, created = false) {
  const params = new URLSearchParams({ unternehmen: slug });
  if (section) params.set('bereich', section);
  if (created) params.set('neu', '1');
  return '/plattform?' + params + '#companies';
}

export function Platform({ session, section }: { session: Session; section: string }) {
  const { t, locale } = useOwnerLocale();
  const en = locale === 'en';
  const query = new URLSearchParams(location.search);
  const selected = section === 'companies' ? query.get('unternehmen') : null;
  const [updates, setUpdates] = useState(0);
  const refresh = () => setUpdates(value => value + 1);
  const overview = useLoad<Overview>(section === 'overview' || section === 'erp'
    ? platformApi + '/overview?view=dashboard' : undefined, updates);
  if (selected) return <CompanyDetail key={selected} slug={selected} query={query} session={session}/>;
  const headings: Record<string, [string, string]> = {
    overview: ['Plattformübersicht', 'Alle Servicebetriebe und ihre Aktivität im Blick behalten.'],
    companies: ['Unternehmen', 'Portale, Zugänge und Einstellungen Ihrer Servicebetriebe verwalten.'],
    features: ['Funktionsverwaltung', 'Plattformweite Sperren und den Leistungsumfang der Tarife verwalten.'],
    audit: ['Änderungsprotokoll', 'Sicher nachvollziehen, was auf der Plattform geändert wurde.'],
    erp: [en ? 'ERP connections' : 'ERP-Verbindungen', en ? 'Manage installations and portal mappings.' : 'Installationen registrieren und ihre Portalzuordnungen prüfen.'],
  };
  const [title, description] = headings[section] ?? headings.overview;
  const totals = overview.data?.totals;
  const counts = new Intl.NumberFormat(en ? 'en-GB' : 'de-DE');
  const label = (de: string, english: string) => en ? english : de;
  return <div className="platform-experience">
    <PageHeading title={t(title)} description={t(description)}
      actions={section === 'overview' && <a className="primary" href="/plattform?neu=1#companies">
        <Plus size={19} aria-hidden/>{t('Neues Unternehmen')}</a>}/>
    {section === 'companies' && <CompanyDirectory session={session}/>}
    {section === 'features' && <PolicyCenter csrfToken={session.csrfToken}/>}
    {section === 'audit' && <AuditLog/>}
    {section === 'erp' && <>
      <Notice text={overview.error}/>
      {!overview.data && !overview.error && <p role="status">{t('Wird geladen …')}</p>}
      {overview.data?.erpRegistrationEnabled === false && <Panel><p>{en ? 'ERP registration is disabled in this environment.' : 'Die ERP-Registrierung ist in dieser Umgebung deaktiviert.'}</p></Panel>}
      <ErpRegistration api={platformApi} enabled={overview.data?.erpRegistrationEnabled}
        token={session.csrfToken} revision={updates} refresh={refresh}/>
    </>}
    {section === 'overview' && <>
      <Notice text={overview.error}/>
      {!overview.data && !overview.error && <LoadingState label={t('Unternehmen werden geladen …')}/>}
      {totals && <MetricStrip label={label('Portalbestand', 'Portal totals')} metrics={[
        { label: label('Portale im Verzeichnis', 'Portals in directory'), value: counts.format(totals.portals), icon: Building2, tone: 'neutral' },
        { label: label('Aktive Portale', 'Active portals'), value: counts.format(totals.active), icon: Activity, tone: 'green' },
        { label: label('Gesperrte Portale', 'Suspended portals'), value: counts.format(totals.suspended), icon: ShieldCheck, tone: 'amber' },
        { label: label('ERP-Portale', 'ERP portals'), value: counts.format(totals.erp), icon: Plug },
      ]}/>}
      {overview.data && <>
        <div className="platform-overview-grid">
          <Panel><div className="section-line"><h2>{en ? 'Companies in the directory' : 'Unternehmensportale'}</h2><a href={directory}>{t('Alle verwalten')}</a></div>
            <div className="platform-quick-list">{overview.data.items.map(item => <a className="platform-quick-row" key={item.slug} href={companyLocation(item.slug)}>
              <span className="company-avatar" aria-hidden>{item.name.slice(0, 1).toUpperCase()}</span>
              <span className="company-record-info"><strong>{item.name}</strong><small>{editionLabel(item)}</small></span>
              <CompanyStatus company={item}/>
            </a>)}</div>
            {overview.data.items.length === 0 && <p>{t('Noch keine Unternehmen angelegt.')}</p>}
          </Panel>
          <div className="platform-side">
          {totals && <section className="panel platform-edition-summary">
            <h2>{label('Editionen im Verzeichnis', 'Editions in the directory')}</h2>
            <meter min={0} max={totals.portals} value={totals.erp} aria-label={label('Anteil der ERP-Portale', 'ERP share of portals')}/>
            <dl><div><dt>Standalone</dt><dd>{counts.format(totals.portals - totals.erp)}</dd></div>
              <div><dt>ZIEMER ERP</dt><dd>{counts.format(totals.erp)}</dd></div></dl>
          </section>}
          <Panel><h2>{en ? 'Platform settings' : 'Plattform verwalten'}</h2>
            <div className="platform-quick-actions">
              <a href={directory}><Building2 size={18} aria-hidden/>{t('Unternehmen verwalten')}<ChevronRight size={16} aria-hidden/></a>
              <a href="/plattform#features"><Settings size={18} aria-hidden/>{en ? 'Plans and features' : 'Tarife und Funktionen'}<ChevronRight size={16} aria-hidden/></a>
              {overview.data.erpRegistrationEnabled && <a href="/plattform#erp"><Plug size={18} aria-hidden/>{en ? 'ERP connections' : 'ERP-Verbindungen'}<ChevronRight size={16} aria-hidden/></a>}
              <a href="/plattform#audit"><History size={18} aria-hidden/>{t('Änderungen prüfen')}<ChevronRight size={16} aria-hidden/></a>
            </div>
          </Panel>
          </div>
        </div>
        {!!overview.data.items.length && <AuditLog previewSlugs={overview.data.items.map(item => item.slug)}/>}
      </>}
      <PlatformSystemStatus api={platformApi}/>
    </>}
  </div>;
}

function CompanyDirectory({ session }: { session: Session }) {
  const { t, locale } = useOwnerLocale();
  const en = locale === 'en';
  const [draft, setDraft] = useState('');
  const [search, setSearch] = useState('');
  const [lifecycle, setLifecycle] = useState('');
  const [edition, setEdition] = useState('');
  const [internal, setInternal] = useState(false);
  const [archived, setArchived] = useState(false);
  const [pages, setPages] = useState<string[]>(['']);
  const params = new URLSearchParams({ view: 'directory' });
  if (search) params.set('q', search);
  if (lifecycle) params.set('lifecycle', lifecycle);
  if (edition) params.set('edition', edition);
  if (internal) params.set('includeInternal', 'true');
  if (archived) params.set('includeArchived', 'true');
  if (pages.at(-1)) params.set('cursor', pages.at(-1)!);
  const results = useLoad<Overview>(platformApi + '/overview?' + params);
  const resetPage = () => setPages(['']);
  const filtered = search || lifecycle || edition || internal || archived;
  return <>
    <details className="panel platform-create" open={new URLSearchParams(location.search).has('neu') || undefined}>
      <summary><span><Plus size={20} aria-hidden/><span role="heading" aria-level={2}>{t('Neues Unternehmen')}</span></span><ChevronRight size={18} aria-hidden/></summary>
      <CompanyEditor session={session} refresh={() => {}} onCreated={company => location.assign(companyLocation(company.slug, 'zugang', true))}/>
    </details>
    <Panel>
      <form className="platform-filters" role="search" aria-label={t('Unternehmen suchen')} onSubmit={event => {
        event.preventDefault();
        resetPage();
        setSearch(draft.trim());
      }}>
        <label className="platform-search">{t('Unternehmen suchen')}<span><Search size={17} aria-hidden/>
          <input type="search" maxLength={120} value={draft} placeholder={en ? 'Name or portal address' : 'Name oder Portaladresse'}
            onChange={event => setDraft(event.currentTarget.value)}/></span></label>
        <label>{t('Portalstatus')}<select value={lifecycle} onChange={event => { resetPage(); setLifecycle(event.currentTarget.value); }}>
          <option value="">{t('Alle Status')}</option>
          {Object.entries(companyState).map(([state, label]) => <option key={state} value={state}>{t(label)}</option>)}
        </select></label>
        <label>Edition<select value={edition} onChange={event => { resetPage(); setEdition(event.currentTarget.value); }}>
          <option value="">{en ? 'All editions' : 'Alle Editionen'}</option><option value="standalone">Standalone</option><option value="erp">ZIEMER ERP</option>
        </select></label>
        <button type="submit" className="primary">{t('Suchen')}</button>
        <div className="platform-filter-options">
          <label><input type="checkbox" checked={internal} onChange={event => { resetPage(); setInternal(event.currentTarget.checked); }}/>
            {en ? 'Include internal test portals' : 'Interne Testportale einblenden'}</label>
          <label><input type="checkbox" checked={archived || lifecycle === 'deactivated'} disabled={lifecycle === 'deactivated'}
            onChange={event => { resetPage(); setArchived(event.currentTarget.checked); }}/>
            {en ? 'Include deactivated portals' : 'Deaktivierte Portale einblenden'}</label>
          {filtered && <button className="text-button" type="button" onClick={() => {
            resetPage(); setDraft(''); setSearch(''); setLifecycle(''); setEdition(''); setInternal(false); setArchived(false);
          }}>{t('Suche zurücksetzen')}</button>}
        </div>
      </form>
      <Notice text={results.error}/>
      {!results.data && !results.error && <p role="status">{t('Unternehmen werden geladen …')}</p>}
      {results.data?.items.length === 0 && <p role="status">{t(filtered ? 'Keine passenden Unternehmen gefunden.' : 'Es wurden noch keine Unternehmen angelegt.')}</p>}
      {!!results.data?.items.length && <div className="platform-directory-wrap">
        <table className="platform-directory" aria-label={t('Unternehmen')} role="table">
          <thead role="rowgroup"><tr role="row">
            <th scope="col" role="columnheader">{t('Unternehmen')}</th>
            <th scope="col" role="columnheader">Edition</th>
            <th scope="col" role="columnheader">{t('Portalstatus')}</th>
          </tr></thead>
          <tbody role="rowgroup">{results.data.items.map(item => <tr key={item.slug} role="row">
            <th scope="row" role="rowheader"><a href={companyLocation(item.slug)}>
              <span className="company-avatar" aria-hidden>{item.name.slice(0, 1).toUpperCase()}</span>
              <span className="company-record-info"><strong>{item.name}</strong><small>{item.slug}</small></span>
            </a></th>
            <td role="cell" className="platform-edition">{editionLabel(item)}</td>
            <td role="cell"><CompanyStatus company={item}/></td>
          </tr>)}</tbody>
        </table>
      </div>}
      <div className="platform-pagination">
        {pages.length > 1 && <button type="button" onClick={() => setPages(previous => previous.slice(0, -1))}>{en ? 'Previous page' : 'Vorherige Seite'}</button>}
        {results.data?.nextCursor && <button type="button" onClick={() => setPages(previous => [...previous, results.data!.nextCursor!])}>{t('Weitere Unternehmen')}</button>}
      </div>
    </Panel>
  </>;
}

const detailSections = [
  ['uebersicht', 'Übersicht', 'Overview', LayoutDashboard],
  ['profil', 'Unternehmensprofil', 'Company profile', Building2],
  ['zugang', 'Benutzer und Berechtigungen', 'Users and permissions', UsersRound],
  ['tarif', 'Tarif und Funktionen', 'Plan and features', Settings],
  ['branding', 'Branding', 'Branding', Palette],
  ['standorte', 'Standorte', 'Locations', MapPin],
  ['servicekatalog', 'Servicekatalog', 'Service catalog', ClipboardList],
  ['erp', 'ERP-Integration', 'ERP integration', Plug],
  ['sicherheit', 'Sicherheit', 'Security', ShieldCheck],
  ['datenschutz', 'Datenschutz', 'Privacy', FileLock2],
  ['aktivitaet', 'Aktivitätsprotokoll', 'Activity log', History],
  ['erweitert', 'Erweiterte Einstellungen', 'Advanced settings', Settings],
] as const;

function CompanyDetail({ slug, query, session }: { slug: string; query: URLSearchParams; session: Session }) {
  const { t, locale } = useOwnerLocale();
  const en = locale === 'en';
  const l = (de: string, english: string) => en ? english : de;
  const companyPath = platformApi + '/companies/' + encodeURIComponent(slug);
  const portalPath = '/unternehmen/' + encodeURIComponent(slug);
  const [updates, setUpdates] = useState(0);
  const [feedback, setFeedback] = useState('');
  const refresh = () => setUpdates(value => value + 1);
  const record = useLoad<PlatformCompany>(companyPath + '/summary', updates, true);
  const company = record.data;
  const [section, de, english] = detailSections.find(([id]) => id === query.get('bereich')) ?? detailSections[0];
  const canEdit = company?.lifecycle !== 'deactivated';
  const available = company?.lifecycle === 'active' && company.companyActive !== false;
  const controls = { companyPath, revision: company?.revision ?? 0, csrfToken: session.csrfToken, onChange: refresh };
  const staffLogin = (area: string) => (session.native ? '/anmelden?mode=workforce&von=plattform&returnTo='
    : '/api/v1/login?mode=workforce&returnTo=') + encodeURIComponent(portalPath + '/' + area);
  return <div className="platform-experience">
    <a className="platform-back" href={directory}><ArrowLeft size={17} aria-hidden/>{l('Alle Unternehmen', 'All companies')}</a>
    <Notice text={record.error}/>
    {!company && !record.error && <p role="status">{t('Unternehmen werden geladen …')}</p>}
    {company && <>
      <div className="platform-company-head">
        <span className="company-avatar" aria-hidden>{company.name.slice(0, 1).toUpperCase()}</span>
        <div><h1>{company.name}</h1><p>{editionLabel(company)}</p></div>
        <CompanyStatus company={company}/>
      </div>
      {query.has('neu') && <p role="status" className="platform-success">{l('Das Portal wurde erstellt. Laden Sie die erste Administration ein.', 'The portal is ready. Invite its first administrator.')}</p>}
      {feedback && <p role="status" className="platform-success">{feedback}</p>}
      <div className="platform-company-workspace">
        <label className="platform-detail-picker">{l('Unternehmenseinstellungen', 'Company settings')}
          <select value={section} onChange={event => location.assign(companyLocation(slug, event.currentTarget.value))}>
            {detailSections.map(([id, name, translation]) => <option key={id} value={id}>{l(name, translation)}</option>)}
          </select>
        </label>
        <nav className="platform-detail-nav" aria-label={l('Unternehmenseinstellungen', 'Company settings')}>
          {detailSections.map(([id, name, translation, Icon]) => <a key={id} href={companyLocation(slug, id)}
            aria-current={section === id ? 'page' : undefined}><Icon size={18} aria-hidden/>{l(name, translation)}</a>)}
        </nav>
        <div className="platform-detail-content">
          {section === 'aktivitaet' ? <AuditLog slug={slug}/> : <Panel>
            <h2>{l(de, english)}</h2>
            {section === 'uebersicht' && <>
              <dl className="platform-facts">
                <div><dt>Edition</dt><dd>{editionLabel(company)}</dd></div>
                <div><dt>{t('Tarif')}</dt><dd>{t(plans[company.planCode] ?? company.planCode)}</dd></div>
                <div><dt>{t('Portaladresse')}</dt><dd>{company.slug}</dd></div>
              </dl>
              {available && <div className="company-workspace-links">
                <a className="primary" href={portalPath}><ArrowUpRight size={17} aria-hidden/>{l('Kundenportal ansehen', 'View customer portal')}</a>
                <a href={staffLogin('betrieb')}>{l('Mit Unternehmenskonto anmelden', 'Sign in with a company account')}</a>
                {company.edition !== 'erp' && <a href={staffLogin('technik')}>{l('Mit Technikkonto anmelden', 'Sign in with a technician account')}</a>}
              </div>}
            </>}
            {section === 'profil' && (canEdit
              ? <CompanyEditor key={'brand' + company.revision} company={company} session={session} refresh={refresh} actions={['brand']} onSaved={setFeedback}/>
              : <p>{company.name} · {company.slug}</p>)}
            {section === 'zugang' && <>
              {available && <InitialAdminSetup session={session} initiallyOpen={query.has('neu')} companyUrl={companyPath}/>}
              {canEdit && <ScopedFeatures {...controls}/>}
              {available && <a className="text-link" href={staffLogin('betrieb')}>{l('Team in der Unternehmensverwaltung öffnen', 'Open team management in the company workspace')}</a>}
            </>}
            {section === 'tarif' && (canEdit ? <>
              <CompanyEditor key={'plan' + company.revision} company={company} session={session} refresh={refresh} actions={['plan']} onSaved={setFeedback}/>
              <CompanyFeatures {...controls}/>
            </> : <p>{t(plans[company.planCode] ?? company.planCode)}</p>)}
            {section === 'branding' && <>
              {canEdit && <CompanyLogoEditor slug={company.slug} name={company.name} revision={company.revision}
                version={company.logoVersion} suspended={company.lifecycle === 'suspended'} token={session.csrfToken}
                onSaved={message => { setFeedback(message); refresh(); }}/>}
              {available && <a className="text-link" href={portalPath}>{l('Vorschau des Kundenportals', 'Preview customer portal')}</a>}
            </>}
            {section === 'standorte' && canEdit && <Branches {...controls}/>}
            {section === 'servicekatalog' && <>
              {canEdit && company.edition !== 'erp' && <CompanyFeatures {...controls} catalog/>}
              {available && company.edition === 'erp' && <>
                <p>{l('Die Anfragethemen werden in der Portalgestaltung gepflegt.', 'Manage request topics in the portal appearance settings.')}</p>
                <a href={staffLogin('betrieb')}>{l('Zur Unternehmensanmeldung', 'Go to company sign-in')}</a>
              </>}
            </>}
            {section === 'erp' && <>
              <CompanyEdition path={companyPath} revision={company.revision} editor={canEdit ? {csrfToken:session.csrfToken,refresh} : undefined}/>
              <a className="text-link" href="/plattform#erp">{l('ERP-Installationen verwalten', 'Manage ERP installations')}</a>
            </>}
            {section === 'sicherheit' && <>
              <p>{l('Für die Plattformverwaltung ist ein persönliches Konto mit Zwei-Faktor-Anmeldung erforderlich.', 'Platform administration requires an individual account with two-factor authentication.')}</p>
              {canEdit && <CompanyEditor key={'state' + company.lifecycle} company={company} session={session} refresh={refresh}
                actions={[company.lifecycle === 'active' ? 'suspend' : 'activate', 'deactivate']} onSaved={setFeedback}/>}
            </>}
            {section === 'datenschutz' && <>
              <p>{l('Datenschutzfälle und Datenexporte werden im jeweiligen Unternehmensarbeitsbereich bearbeitet.', 'Privacy cases and data exports are handled in the company workspace.')}</p>
              {available && <a href={staffLogin('betrieb')}>{l('Mit Unternehmenskonto anmelden', 'Sign in with a company account')}</a>}
            </>}
            {section === 'erweitert' && <CompanyDomains companyPath={companyPath} token={session.csrfToken} allowChanges={available}/>}
            {!canEdit && ['branding', 'standorte', 'servicekatalog', 'sicherheit', 'zugang'].includes(section) &&
              <p className="muted">{l('Dieses Portal ist deaktiviert. Das Aktivitätsprotokoll bleibt einsehbar.', 'This portal is deactivated. Its activity log remains available.')}</p>}
          </Panel>}
        </div>
      </div>
    </>}
  </div>;
}

function AuditLog({ slug, previewSlugs }: { slug?: string; previewSlugs?: string[] }) {
  const { t, locale } = useOwnerLocale();
  const [cursor, setCursor] = useState<{ id: string; before: string }>();
  const params = new URLSearchParams();
  if (slug) params.set('slug', slug);
  if (cursor) { params.set('cursor', cursor.id); params.set('before', cursor.before); }
  const audit = useLoad<{ items: AuditEntry[]; next?: { id: string; before: string } }>(
    platformApi + '/audit' + (params.size ? '?' + params : ''));
  const time = new Intl.DateTimeFormat(locale === 'en' ? 'en-GB' : 'de-DE',
    { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Europe/Berlin' });
  const items = previewSlugs ? audit.data?.items.filter(row => previewSlugs.includes(row.slug)).slice(0, 4) : audit.data?.items;
  return <Panel><div className="section-line">
    <h2>{previewSlugs ? locale === 'en' ? 'Recent changes to listed portals' : 'Letzte Änderungen der angezeigten Portale' : t('Änderungsprotokoll')}</h2>
    {previewSlugs && <a href="/plattform#audit">{t('Änderungsprotokoll')}</a>}
    </div><Notice text={audit.error}/>
    {!audit.data && !audit.error && <LoadingState label={t('Wird geladen …')}/>}
    {items?.length === 0 && <p>{t('Es sind noch keine Änderungen erfasst.')}</p>}
    {!!items?.length && <ul className="rows">{items.map(row => <li key={row.id}>
      <span><strong>{t(platformAction[row.action] ?? row.action)}</strong>{!slug && <small>{row.slug}</small>}
        {!previewSlugs && row.reason && <small>{row.reason}</small>}</span>
      <time dateTime={row.recordedAt}>{time.format(new Date(row.recordedAt))}</time>
    </li>)}</ul>}
    {!previewSlugs && audit.data?.next && <button type="button" onClick={() => setCursor(audit.data!.next)}>{t('Ältere Änderungen')}</button>}
    {cursor && <button type="button" onClick={() => setCursor(undefined)}>{t('Neueste Änderungen')}</button>}
  </Panel>;
}

function CompanyEditor({ session, refresh, company, onCreated, actions, onSaved }: {
  session: Session; refresh: () => void; company?: PlatformCompany; onCreated?: (company: PlatformCompany) => void; actions?: string[]; onSaved?: (message: string) => void;
}) {
  const {t,locale} = useOwnerLocale();
  const [action, setAction] = useState(company ? actions?.[0] ?? 'brand' : 'provision');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [draft, setDraft] = useState({slug: '', name: '', accent: '#075aca'});
  const commandKey = useRef(crypto.randomUUID());
  const identity = action === 'brand' || action === 'provision';
  async function save(e: FormEvent<HTMLFormElement>) {
    e.preventDefault(); setError(''); onSaved?.(''); setBusy(true);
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
      else onSaved?.(t('Änderung gespeichert.'));
      refresh();
    } catch (x) { setError((x as Error).message); }
    finally { setBusy(false); }
  }
  return <form onSubmit={save} onInput={() => { if (!company) commandKey.current = crypto.randomUUID(); }}>
    {company
      ? actions && actions.length > 1 && <label>{t("Unternehmensaktion")}<select value={action} onChange={e => setAction(e.target.value)}>
        {actions.map(key =>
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

