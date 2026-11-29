import { useState } from 'react';
import { Search } from 'lucide-react';
import { ApiError, send } from './api';
import { ServiceFormEditor, emptyForm } from './ServiceFormEditor';
import type { ServiceForm } from './ServiceFormEditor';
import { useLoad } from './useLoad';
import { ScopedFeatures } from './ScopedFeatures';
import { Branches } from './Branches';

type State = 'default' | 'enabled' | 'disabled';
type Feature = { key: string; label: string; english: string; effective: boolean; defaultEnabled: boolean; globallyDisabled: boolean; unlicensed: boolean; parent?: string; state: State };
type Registry = { revision: number; items: Feature[]; forms: Record<string, ServiceForm> };

export function CompanyFeatures({ companyPath, revision, csrfToken, onChange }: {
  companyPath: string; revision: number; csrfToken: string; onChange: () => void;
}) {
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
  const bulkChanges = (items ?? []).filter(item => item.state !== bulkState);
  async function saveBulk() {
    if (!registry.data || saving || !bulkChanges.length) return;
    if (!window.confirm(`${bulkChanges.length} Funktionen für dieses Unternehmen ändern?`)) return;
    setSaving('bulk'); setError(''); setMessage('');
    try {
      await send(companyPath + '/commands', { action: 'features', features: bulkChanges.map(item => ({ key: item.key, state: bulkState })) },
        csrfToken, crypto.randomUUID(), registry.data.revision);
      setMessage(`${bulkChanges.length} Funktionen wurden aktualisiert.`);
      onChange();
    } catch (cause) {
      setError((cause as Error).message);
      if (cause instanceof ApiError && cause.status === 412) onChange();
    } finally { setSaving(''); }
  }
  async function save(feature: Feature, state: State) {
    if (!registry.data || saving) return;
    setSaving(feature.key);
    setError('');
    setMessage('');
    try {
      await send(companyPath + '/commands', { action: 'feature', feature: { key: feature.key, state } },
        csrfToken, crypto.randomUUID(), registry.data.revision);
      setMessage(feature.label + ' wurde aktualisiert.');
      onChange();
    } catch (cause) {
      setError((cause as Error).message);
      if (cause instanceof ApiError && cause.status === 412) onChange();
    } finally { setSaving(''); }
  }

  return <section className="feature-settings">
    <h3>Funktionen und Leistungen</h3>
    <label className="feature-search"><Search size={17} aria-hidden/>
      <input type="search" aria-label="Funktion suchen" placeholder="Funktion suchen" value={query}
        onChange={event => setQuery(event.target.value)}/></label>
    {(registry.error || error) && <p role="alert" className="notice">{error || registry.error}</p>}
    <p role="status">{saving ? 'Wird gespeichert …' : message || (!registry.data && !registry.error ? 'Einstellungen werden geladen …' : '')}</p>
    {registry.data && <div className="company-feature-bulk">
      <p><strong>{items?.length ?? 0} von {registry.data.items.length}</strong> Funktionen · {items?.filter(item => item.effective).length ?? 0} aktiv</p>
      <label>Alle Suchtreffer konfigurieren<select value={bulkState} disabled={!!saving} onChange={event => setBulkState(event.target.value as State)}>
        <option value="enabled">Aktivieren</option><option value="disabled">Deaktivieren</option><option value="default">Auf Standard zurücksetzen</option>
      </select></label>
      <button type="button" disabled={!!saving || !bulkChanges.length} onClick={() => void saveBulk()}>{bulkChanges.length} Änderungen übernehmen</button>
      <small>Plattform- und Tarifsperren sowie erforderliche Berechtigungen gelten weiterhin.</small>
    </div>}
    {items?.length === 0 && <p>Keine passende Funktion gefunden.</p>}
    {items?.map(item => <div className="feature-setting" key={item.key}>
      <div><strong>{item.label}</strong><small>{item.effective ? 'Aktiv' :
        item.globallyDisabled ? 'Plattformweit gesperrt' : item.unlicensed ? 'Im Tarif ausgeschlossen' :
        item.parent && !registry.data?.items.find(other => other.key === item.parent)?.effective
          ? 'Gesperrt durch Kundenanfragen' : 'Inaktiv'}</small></div>
      <select aria-label={item.label + ' konfigurieren'} value={item.state} disabled={!!saving}
        onChange={event => void save(item, event.target.value as State)}>
        <option value="default">Standard ({item.defaultEnabled ? 'aktiv' : 'inaktiv'})</option>
        <option value="enabled">Aktivieren</option><option value="disabled">Deaktivieren</option>
      </select>
      {item.key.startsWith('service.') && <button type="button" aria-expanded={editing === item.key}
        onClick={() => setEditing(editing === item.key ? '' : item.key)}>Formular bearbeiten · {item.label}</button>}
      {editing === item.key && registry.data && <ServiceFormEditor key={item.key + '/' + registry.data.revision}
        companyPath={companyPath} csrfToken={csrfToken} revision={registry.data.revision} refresh={onChange}
        service={item.key.slice(8)} label={item.label} initial={registry.data.forms[item.key.slice(8)] ?? emptyForm}/>}
    </div>)}
    <Branches companyPath={companyPath} revision={revision} csrfToken={csrfToken} onChange={onChange}/>
    <ScopedFeatures companyPath={companyPath} revision={revision} csrfToken={csrfToken} onChange={onChange}/>
  </section>;
}
