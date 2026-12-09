import { useOwnerLocale } from './ownerLocale';
import { useState } from 'react';
import { Search } from 'lucide-react';
import { ApiError, send } from './api';
import { ServiceFormEditor, emptyForm } from './ServiceFormEditor';
import type { ServiceForm } from './ServiceFormEditor';
import { useLoad } from './useLoad';
import { ScopedFeatures } from './ScopedFeatures';
import { Branches } from './Branches';

type State = 'default' | 'enabled' | 'disabled';
type Feature = { key: string; label: string; english: string; effective: boolean; defaultEnabled: boolean; globallyDisabled: boolean; unlicensed: boolean; editionRestricted?: boolean; parent?: string; state: State };
type Registry = { revision: number; items: Feature[]; forms: Record<string, ServiceForm> };

export function CompanyFeatures({ companyPath, revision, csrfToken, onChange }: {
  companyPath: string; revision: number; csrfToken: string; onChange: () => void;
}) {
  const {t, feature, locale} = useOwnerLocale();
  const [editing, setEditing] = useState('');
  const [query, setQuery] = useState('');
  const [saving, setSaving] = useState('');
  const [bulkState, setBulkState] = useState<State>('enabled');
  const [message, setMessage] = useState('');
  const [error, setError] = useState('');
  const registry = useLoad<Registry>(companyPath + '/features', revision);
  const normalize = (value: string) => value.toLocaleLowerCase('de').replaceAll('ä', 'ae').replaceAll('ö', 'oe').replaceAll('ü', 'ue').replaceAll('ß', 'ss');
  const term = normalize(query.trim());
  const items = registry.data?.items.filter(item => normalize(item.label + ' ' + item.english + ' ' + item.key).includes(term));
  const bulkChanges = (items ?? []).filter(item => !item.editionRestricted && item.state !== bulkState);
  async function saveBulk() {
    if (!registry.data || saving || !bulkChanges.length) return;
    if (!window.confirm(t('{count} Funktionen für dieses Unternehmen ändern?',{count:bulkChanges.length}))) return;
    setSaving('bulk'); setError(''); setMessage('');
    try {
      await send(companyPath + '/commands', { action: 'features', features: bulkChanges.map(item => ({ key: item.key, state: bulkState })) },
        csrfToken, crypto.randomUUID(), registry.data.revision);
      setMessage(t('{count} Funktionen wurden aktualisiert.',{count:bulkChanges.length}));
      onChange();
    } catch (cause) {
      setError((cause as Error).message);
      if (cause instanceof ApiError && cause.status === 412) onChange();
    } finally { setSaving(''); }
  }
  async function save(item: Feature, state: State) {
    if (!registry.data || saving) return;
    setSaving(item.key);
    setError('');
    setMessage('');
    try {
      await send(companyPath + '/commands', { action: 'feature', feature: { key: item.key, state } },
        csrfToken, crypto.randomUUID(), registry.data.revision);
      setMessage(t('{feature} wurde aktualisiert.',{feature:feature(item)}));
      onChange();
    } catch (cause) {
      setError((cause as Error).message);
      if (cause instanceof ApiError && cause.status === 412) onChange();
    } finally { setSaving(''); }
  }

  return <section className="feature-settings">
    <h3>{t("Funktionen und Leistungen")}</h3>
    <label className="feature-search"><Search size={17} aria-hidden/>
      <input type="search" aria-label={t("Funktion suchen")} placeholder={t("Funktion suchen")} value={query}
        onChange={event => setQuery(event.target.value)}/></label>
    {(registry.error || error) && <p role="alert" className="notice">{error || registry.error}</p>}
    <p role="status">{saving ? t('Wird gespeichert …') : message || (!registry.data && !registry.error ? t('Einstellungen werden geladen …') : '')}</p>
    {registry.data && <div className="company-feature-bulk">
      <p>{t("{count} von {total} Funktionen · {active} aktiv",{count:items?.length??0,total:registry.data.items.length,active:items?.filter(item=>item.effective).length??0})}</p>
      <label>{t("Alle Suchtreffer konfigurieren")}<select value={bulkState} disabled={!!saving} onChange={event => setBulkState(event.target.value as State)}>
        <option value="enabled">{t("Aktivieren")}</option><option value="disabled">{t("Deaktivieren")}</option><option value="default">{t("Auf Standard zurücksetzen")}</option>
      </select></label>
      <button type="button" disabled={!!saving || !bulkChanges.length} onClick={() => void saveBulk()}>{t("{count} Änderungen übernehmen",{count:bulkChanges.length})}</button>
      <small>{t("Plattform- und Tarifsperren sowie erforderliche Berechtigungen gelten weiterhin.")}</small>
    </div>}
    {items?.length === 0 && <p>{t("Keine passende Funktion gefunden.")}</p>}
    {items?.map(item => <div className="feature-setting" key={item.key}>
      <div><strong>{feature(item)}</strong><small>{item.effective ? t("Aktiv") :
        item.editionRestricted ? (locale === 'en' ? 'Unavailable in this edition' : 'In dieser Edition nicht verfügbar') :
        item.globallyDisabled ? t("Plattformweit gesperrt") : item.unlicensed ? t("Im Tarif ausgeschlossen") :
        item.parent && !registry.data?.items.find(other => other.key === item.parent)?.effective
          ? t("Gesperrt durch Kundenanfragen") : t("Inaktiv")}</small></div>
      <select aria-label={t('{feature} konfigurieren',{feature:feature(item)})} value={item.state} disabled={!!saving || item.editionRestricted}
        onChange={event => void save(item, event.target.value as State)}>
        <option value="default">{t(item.defaultEnabled ? 'Standard (aktiv)' : 'Standard (inaktiv)')}</option>
        <option value="enabled">{t("Aktivieren")}</option><option value="disabled">{t("Deaktivieren")}</option>
      </select>
      {item.key.startsWith('service.') && <button type="button" aria-expanded={editing === item.key}
        onClick={() => setEditing(editing === item.key ? '' : item.key)}>{t("Formular bearbeiten · {feature}",{feature:feature(item)})}</button>}
      {editing === item.key && registry.data && <ServiceFormEditor key={item.key + '/' + registry.data.revision}
        companyPath={companyPath} csrfToken={csrfToken} revision={registry.data.revision} refresh={onChange}
        service={item.key.slice(8)} label={feature(item)} initial={registry.data.forms[item.key.slice(8)] ?? emptyForm}/>}
    </div>)}
    <Branches companyPath={companyPath} revision={revision} csrfToken={csrfToken} onChange={onChange}/>
    <ScopedFeatures companyPath={companyPath} revision={revision} csrfToken={csrfToken} onChange={onChange}/>
  </section>;
}
