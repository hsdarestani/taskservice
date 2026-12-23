import { useOwnerLocale } from './ownerLocale';
import { useEffect, useState } from 'react';
import { ApiError, send } from './api';
import { useLoad } from './useLoad';

type Branch = { id:string; name:string; active:boolean; assigned:number };
type Staff = { id:string; name:string; role:string; active:boolean; branchId?:string|null };
type Snapshot = { revision:number; branches:Branch[]; staff:Staff[] };

export function Branches({companyPath,revision,csrfToken,onChange}:{
  companyPath:string; revision:number; csrfToken:string; onChange:()=>void;
}) {
  const {t} = useOwnerLocale();
  const [query,setQuery] = useState('');
  const [term,setTerm] = useState('');
  const [name,setName] = useState('');
  const [edit,setEdit] = useState('');
  const [editName,setEditName] = useState('');
  const [busy,setBusy] = useState(false);
  const [error,setError] = useState('');
  const [notice,setNotice] = useState('');
  useEffect(()=>{
    const timer=window.setTimeout(()=>setTerm(query.trim()),200);
    return ()=>window.clearTimeout(timer);
  },[query]);
  const result=useLoad<Snapshot>(companyPath+'/branches?'+new URLSearchParams({q:term}),revision);
  const data=result.data;
  async function command(body:unknown) {
    if (!data || busy) return;
    setBusy(true);setError('');setNotice('');
    try {
      await send(companyPath+'/commands',body,csrfToken,crypto.randomUUID(),data.revision);
      setName('');setEdit('');setNotice(t('Standort erfolgreich gespeichert.'));onChange();
    } catch(cause) {
      setError((cause as Error).message);
      if(cause instanceof ApiError && cause.status===412) onChange();
    } finally {setBusy(false);}
  }
  return <section className="feature-settings scoped-feature-settings">
    <h3>{t("Standorte und Zuordnungen")}</h3>
    <p className="muted">{t("Standorte bündeln Mitarbeitende für zusätzliche Funktionssperren. Bestehende Unternehmens- und Datenberechtigungen bleiben unverändert.")}</p>
    {(error || result.error) && <p role="alert" className="notice">{error || result.error}</p>}
    <p role="status">{busy?t("Wird gespeichert …"):notice || (!data && !result.error?t("Standorte werden geladen …"):"")}</p>
    {data && <>
      <form onSubmit={e=>{e.preventDefault();void command({action:'branch',branch:{operation:'create',name:name.trim()}});}}>
        <label>{t("Neuer Standort")}<input required maxLength={120} value={name} onChange={e=>setName(e.target.value)} disabled={busy}/></label>
        <button type="submit" disabled={busy || !name.trim()}>{t("Standort anlegen")}</button>
      </form>
      {data.branches.map(b=><div className="feature-setting" key={b.id}>
        <div><strong>{b.name}</strong><small>{b.active?t("Aktiv"):t("Archiviert")} · {t('{count} Zuordnungen',{count:b.assigned})}</small></div>
        {edit===b.id ? <form onSubmit={e=>{e.preventDefault();void command({action:'branch',branch:{operation:'rename',id:b.id,name:editName.trim()}});}}>
          <label>{t("Name")}<input required maxLength={120} value={editName} onChange={e=>setEditName(e.target.value)}/></label>
          <button disabled={busy || !editName.trim()}>{t("Speichern")}</button><button type="button" onClick={()=>setEdit('')}>{t("Abbrechen")}</button>
        </form>:<button type="button" disabled={busy} onClick={()=>{setEdit(b.id);setEditName(b.name);}}>{t("Umbenennen")}</button>}
        <button type="button" disabled={busy || (b.active && b.assigned>0)} onClick={()=>{
          if(window.confirm(b.active?t("Standort archivieren?"):t("Standort erneut aktivieren?"))) void command({action:'branch',branch:{operation:b.active?'archive':'activate',id:b.id}});
        }}>{b.active?t("Archivieren"):t("Aktivieren")}</button>
      </div>)}
      <h4>{t("Mitarbeitende zuordnen")}</h4>
      <label>{t("Mitarbeitende suchen")}<input type="search" maxLength={120} value={query} onChange={e=>setQuery(e.target.value)}/></label>
      <p className="muted">{t("Bis zu 50 Treffer je Suche. Inaktive Personen mit bestehenden Zuordnungen können entfernt werden.")}</p>
      {data.staff.map(s=><div className="feature-setting" key={s.id}>
        <div><strong>{s.name}</strong><small>{s.active?t("Aktiv"):t("Inaktiv")} · {t(({admin:'Administration',dispatcher:'Disposition',technician:'Fachkraft'} as Record<string,string>)[s.role]??s.role)}</small></div>
        <select aria-label={t('Standort für {name}',{name:s.name})} value={s.branchId??''} disabled={busy || term!==query.trim()}
          onChange={e=>{const branch=e.target.value||null;if(window.confirm(t("Standortzuordnung ändern?")))void command({action:'branch_assignment',branchAssignment:{member:s.id,branch}});}}>
          <option value="">{t("Ohne Standort")}</option>
          {data.branches.filter(b=>b.id===s.branchId || (s.active && b.active)).map(b=><option key={b.id} value={b.id}>{b.name}</option>)}
        </select>
      </div>)}
    </>}
  </section>;
}
