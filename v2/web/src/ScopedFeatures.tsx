import { useEffect, useState } from 'react';
import { ApiError, send } from './api';
import { useLoad } from './useLoad';

type Staff = { id: string; name: string; role: string };
type Feature = { key: string; label: string; english: string };
type Snapshot = { revision: number; denials: string[]; staff: Staff[]; features: Feature[]; branches: {id:string;name:string;active:boolean}[] };
const roles: Record<string,string> = { admin: 'Administration', dispatcher: 'Disposition', technician: 'Fachkraft' };

export function ScopedFeatures({ companyPath, revision, csrfToken, onChange }: {
  companyPath: string; revision: number; csrfToken: string; onChange: () => void;
}) {
  const [scope, setScope] = useState<'role' | 'member' | 'branch'>('role');
  const [role, setRole] = useState('technician');
  const [member, setMember] = useState('');
  const [branch, setBranch] = useState('');
  const [query, setQuery] = useState('');
  const [term, setTerm] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  useEffect(() => {
    const timer = window.setTimeout(() => setTerm(query.trim()), 200);
    return () => window.clearTimeout(timer);
  }, [query]);
  const snapshot = useLoad<Snapshot>(companyPath + '/scoped-features?' + new URLSearchParams({q:term}), revision);
  const data = snapshot.data;
  const target = scope === 'role' ? role : scope === 'branch' ? branch : member;
  const prefix = scope + ':' + target + ':';
  const savedMembers = [...new Set((data?.denials ?? []).filter(x => x.startsWith('member:')).map(x => x.split(':')[1]))];
  const options = [...(data?.staff ?? [])];
  for (const id of savedMembers) if (!options.some(x => x.id === id)) options.push({id, name: 'Gespeicherte Einschränkung · ' + id, role: ''});
  async function change(feature: Feature, disabled: boolean) {
    if (!target || !data || busy) return;
    const scopedFeature = { scope, key: feature.key, state: disabled ? 'disabled' : 'default',
      ...(scope === 'role' ? {role} : scope === 'branch' ? {branch} : {member}) };
    setBusy(true); setError(''); setNotice('');
    try {
      await send(companyPath + '/commands', {action:'scoped_feature', scopedFeature}, csrfToken, crypto.randomUUID(), data.revision);
      setNotice('Einschränkung gespeichert.');
      onChange();
    } catch (cause) {
      setError((cause as Error).message);
      if (cause instanceof ApiError && cause.status === 412) onChange();
    } finally { setBusy(false); }
  }
  return <section className="feature-settings scoped-feature-settings">
    <h3>Standorte, Rollen und einzelne Mitarbeitende</h3>
    <p className="muted">Hier können Funktionen zusätzlich gesperrt werden. Das Aufheben einer Sperre gewährt keine Berechtigung und hebt keine andere Sperre auf.</p>
    <label>Geltungsbereich<select value={scope} disabled={busy} onChange={e => setScope(e.target.value as 'role' | 'member' | 'branch')}>
      <option value="branch">Standort</option><option value="role">Rolle</option><option value="member">Einzelne Person</option>
    </select></label>
    {scope === 'role' ? <label>Rolle<select value={role} disabled={busy} onChange={e => setRole(e.target.value)}>
      {Object.entries(roles).map(([key,label]) => <option key={key} value={key}>{label}</option>)}
    </select></label> : scope === 'branch' ? <label>Standort<select value={branch} disabled={busy} onChange={e=>setBranch(e.target.value)}>
      <option value="">Bitte auswählen</option>{data?.branches.map(b=><option key={b.id} value={b.id}>{b.name}{b.active?'':' · Archiviert'}</option>)}
    </select></label> : <>
      <label>Mitarbeitende suchen<input type="search" maxLength={120} value={query} disabled={busy}
        onChange={e => {setQuery(e.target.value);setMember('');}}/></label>
      <label>Person<select value={member} disabled={busy || !data || term !== query.trim()} onChange={e => setMember(e.target.value)}>
        <option value="">Bitte auswählen</option>{options.map(x => <option key={x.id} value={x.id}>{x.name}{x.role ? ' · ' + (roles[x.role] ?? x.role) : ''}</option>)}
      </select></label>
      <small>Bis zu 50 aktive Mitarbeitende pro Suche; gespeicherte Einschränkungen bleiben aufhebbar.</small>
    </>}
    {(error || snapshot.error) && <p className="notice" role="alert">{error || snapshot.error}</p>}
    <p role="status">{busy ? 'Wird gespeichert …' : notice || (!data && !snapshot.error ? 'Wird geladen …' : '')}</p>
    {data && target && data.features.map(feature => {
      const disabled = data.denials.includes(prefix + feature.key);
      const activeMember = scope === 'role' || (scope === 'branch' ? data.branches.some(b=>b.id===branch && b.active) : data.staff.some(x => x.id === member));
      return <label className="scoped-feature-choice" key={feature.key}>
        <input type="checkbox" checked={disabled} disabled={busy || (!activeMember && !disabled)} onChange={e => void change(feature,e.target.checked)}/>
        <span>{feature.label}<small>{disabled ? 'Zusätzlich gesperrt' : 'Keine zusätzliche Sperre'}</small></span>
      </label>;
    })}
  </section>;
}
