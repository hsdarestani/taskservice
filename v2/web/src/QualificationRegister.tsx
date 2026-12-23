import {useEffect,useRef,useState} from 'react';
import {useOwnerLocale} from './ownerLocale';
import {useLoad} from './useLoad';
import {send} from './api';

type Qualification={memberId:string;revision:number;title:string;evidenceReference:string;validFrom:string;validUntil:string;scopes:string[];mayInspect:boolean;mayReview:boolean;active:boolean;at:string};
type Staff={id:string;name:string;role:string;active:boolean;qualification:Qualification|null};
type Page={items:Staff[];today:string;next?:string};
type History={items:Qualification[];next?:number};
const scopes=[['initial','Erstprüfung'],['periodic','Wiederholungsprüfung'],['repair','Prüfung nach Instandsetzung'],['other','Sonstige Prüfung']] as const;
type Draft=Omit<Qualification,'memberId'|'revision'|'at'>;
const empty:Draft={title:'',evidenceReference:'',validFrom:'',validUntil:'',scopes:[],mayInspect:false,mayReview:false,active:true};

export function QualificationRegister({api,token}:{api:string;token:string}){
 const {t}=useOwnerLocale();
 const [query,setQuery]=useState(''),[term,setTerm]=useState(''),[cursor,setCursor]=useState(''),[refresh,setRefresh]=useState(0);
 const [editing,setEditing]=useState<Staff|null>(null),[history,setHistory]=useState<Staff|null>(null),[before,setBefore]=useState<number>();
 useEffect(()=>{const timer=window.setTimeout(()=>setTerm(query.trim()),200);return()=>clearTimeout(timer);},[query]);
 const url=api+'/inspection-qualifications';
 const list=useLoad<Page>(url+'?'+new URLSearchParams({q:term,...(cursor?{cursor}:{})}),refresh);
 const versions=useLoad<History>(history?url+'/'+history.id+'/history'+(before?'?before='+before:''):undefined,refresh);
 const status=(item:Staff,today:string)=>!item.active?'Konto deaktiviert':!item.qualification?'Keine Qualifikation dokumentiert':!item.qualification.active?'Deaktiviert':item.qualification.validUntil<today?'Qualifikation abgelaufen':item.qualification.validFrom>today?'Noch nicht gültig':'Dokumentierte Gültigkeit';
 return <section className="panel qualification-register">
  <h2>{t('Qualifikationen und Prüfberechtigungen')}</h2>
  <p className="muted">{t('Die Administration dokumentiert geprüfte Nachweise und Zuständigkeiten. Die Software prüft nur die hinterlegten Angaben, nicht die Echtheit oder rechtliche Anerkennung.')}</p>
  <label>{t('Mitarbeitende suchen')}<input type="search" maxLength={120} value={query} onChange={e=>{setQuery(e.target.value);setCursor('');}}/></label>
  {list.error&&<p role="alert" className="notice">{list.error}</p>}
  {!list.data&&!list.error&&<p role="status">{t('Wird geladen …')}</p>}
  {editing&&<QualificationForm key={editing.id} item={editing} url={url} token={token} close={()=>setEditing(null)} saved={()=>{setEditing(null);setRefresh(v=>v+1);}}/>}
  {list.data&&<ul className="rows">{list.data.items.map(item=><li className="instrument-row" key={item.id}>
   <div><strong>{item.name}</strong><small>{t(item.role==='admin'?'Administration':item.role==='dispatcher'?'Prüfung':'Technik')}</small>
    <span className={'badge '+(status(item,list.data!.today)==='Dokumentierte Gültigkeit'?'completed':'delayed')}>{t(status(item,list.data!.today))}</span>
    {item.qualification&&<><small>{item.qualification.title} · {item.qualification.evidenceReference}</small><small>{item.qualification.validFrom} — {item.qualification.validUntil}</small><small>{scopes.filter(([key])=>item.qualification!.scopes.includes(key)).map(([,label])=>t(label)).join(' · ')}</small></>}
   </div><div className="inspection-actions"><button onClick={()=>setEditing(item)}>{t('Qualifikation bearbeiten')}</button>{item.qualification&&<button onClick={()=>{setHistory(item);setBefore(undefined);}}>{t('Qualifikationshistorie')}</button>}</div>
  </li>)}</ul>}
  {list.data?.items.length===0&&<p>{t('Keine Mitarbeitenden gefunden.')}</p>}
  {cursor&&<button onClick={()=>setCursor('')}>{t('Erste Seite')}</button>}
  {list.data?.next&&<button onClick={()=>setCursor(list.data!.next!)}>{t('Weitere Mitarbeitende')}</button>}
  {history&&<section className="inspection-follow-up"><div className="section-line"><h3>{t('Qualifikationshistorie')} · {history.name}</h3><button onClick={()=>setHistory(null)}>{t('Schließen')}</button></div>
   {versions.error&&<p role="alert">{versions.error}</p>}
   <ul className="rows">{versions.data?.items.map(v=><li key={v.revision}><div><strong>#{v.revision} · {v.title}</strong><small>{v.validFrom} — {v.validUntil} · {v.evidenceReference}</small><small>{t(v.active?'Aktiv':'Deaktiviert')} · {v.mayInspect?t('Prüfung dokumentieren'):''} · {v.mayReview?t('Prüfdokumentation freigeben'):''}</small></div></li>)}</ul>
   {before&&<button onClick={()=>setBefore(undefined)}>{t('Erste Seite')}</button>}
   {versions.data?.next&&<button onClick={()=>setBefore(versions.data!.next)}>{t('Weitere Versionen')}</button>}
  </section>}
 </section>;
}

function QualificationForm({item,url,token,close,saved}:{item:Staff;url:string;token:string;close:()=>void;saved:()=>void}){
 const {t}=useOwnerLocale();const q=item.qualification;
 const [draft,setDraft]=useState<Draft>(q?{title:q.title,evidenceReference:q.evidenceReference,validFrom:q.validFrom,validUntil:q.validUntil,scopes:q.scopes,mayInspect:q.mayInspect,mayReview:q.mayReview,active:q.active}: {...empty,active:item.active});
 const [busy,setBusy]=useState(false),[error,setError]=useState('');
 const retry=useRef({fingerprint:'',key:crypto.randomUUID()});
 return <form className="inspection-follow-up" onSubmit={async e=>{
  e.preventDefault();if(busy)return;
  const body={...draft,memberId:item.id};const fingerprint=JSON.stringify(body);
  if(retry.current.fingerprint!==fingerprint)retry.current={fingerprint,key:crypto.randomUUID()};
  setBusy(true);setError('');try{await send(url,body,token,retry.current.key,q?.revision??0);saved();}catch(x){setError((x as Error).message);}finally{setBusy(false);}
 }}>
  <h3>{t('Qualifikation bearbeiten')} · {item.name}</h3>
  {error&&<p role="alert" className="notice">{error}</p>}
  <fieldset className="inspection-fields" disabled={busy}>
   <label>{t('Qualifikationsbezeichnung')}<input required maxLength={160} value={draft.title} onChange={e=>setDraft({...draft,title:e.target.value})}/></label>
   <label>{t('Nachweis / Referenz')}<input required maxLength={200} value={draft.evidenceReference} onChange={e=>setDraft({...draft,evidenceReference:e.target.value})}/></label>
   <label>{t('Gültig ab')}<input type="date" required min="1900-01-01" value={draft.validFrom} onChange={e=>setDraft({...draft,validFrom:e.target.value})}/></label>
   <label>{t('Gültig bis')}<input type="date" required min={draft.validFrom||'1900-01-01'} value={draft.validUntil} onChange={e=>setDraft({...draft,validUntil:e.target.value})}/></label>
   <fieldset className="inspection-fields"><legend>{t('Prüfbereiche')}</legend>{scopes.map(([key,label])=><label key={key}><input type="checkbox" checked={draft.scopes.includes(key)} onChange={e=>setDraft({...draft,scopes:e.target.checked?[...draft.scopes,key]:draft.scopes.filter(s=>s!==key)})}/>{t(label)}</label>)}</fieldset>
   <label><input type="checkbox" checked={draft.mayInspect} onChange={e=>setDraft({...draft,mayInspect:e.target.checked})}/>{t('Prüfung dokumentieren')}</label>
   <label><input type="checkbox" checked={draft.mayReview} disabled={item.role==='technician'} onChange={e=>setDraft({...draft,mayReview:e.target.checked})}/>{t('Prüfdokumentation freigeben')}</label>
   <label><input type="checkbox" checked={draft.active} disabled={!item.active} onChange={e=>setDraft({...draft,active:e.target.checked})}/>{t('Aktiv')}</label>
  </fieldset>
  <div className="inspection-actions"><button type="button" onClick={close} disabled={busy}>{t('Abbrechen')}</button><button className="primary" disabled={busy||draft.scopes.length===0||draft.active&&!(draft.mayInspect||draft.mayReview)}>{t('Speichern')}</button></div>
 </form>;
}
