import {useEffect,useRef,useState} from 'react';
import {useLoad} from './useLoad';
import {useOwnerLocale} from './ownerLocale';
import {send} from './api';

export type Instrument={id:string;revision:number;name:string;serial:string;certificateReference:string;calibratedOn:string;validUntil:string;active:boolean};
type Page={items:Instrument[];today:string;canEdit:boolean;next?:string};
type History={items:Instrument[];next?:number};
type Draft=Omit<Instrument,'id'|'revision'>;
export type RegisteredInstrument=Omit<Instrument,'active'>&{measuredOn:string};
const blank:Draft={name:'',serial:'',certificateReference:'',calibratedOn:'',validUntil:'',active:true};

export function InstrumentRegister({api,token}:{api:string;token:string}){
 const {t}=useOwnerLocale();
 const [query,setQuery]=useState(''),[term,setTerm]=useState(''),[cursor,setCursor]=useState(''),[refresh,setRefresh]=useState(0);
 const [editing,setEditing]=useState<Instrument|null|undefined>(undefined);
 const [history,setHistory]=useState<Instrument|null>(null),[before,setBefore]=useState<number>();
 useEffect(()=>{const timer=window.setTimeout(()=>setTerm(query.trim()),200);return()=>clearTimeout(timer);},[query]);
 const url=api+'/inspection-instruments';
 const list=useLoad<Page>(url+'?'+new URLSearchParams({q:term,...(cursor?{cursor}:{})}),refresh);
 const versions=useLoad<History>(history?url+'/'+history.id+'/history'+(before?'?before='+before:''):undefined,refresh);
 return <section className="panel instrument-register">
  <div className="section-line"><h2>{t('Messgeräte und Kalibrierung')}</h2>{list.data?.canEdit&&<button className="primary" onClick={()=>setEditing(null)}>{t('Messgerät anlegen')}</button>}</div>
  <p className="muted">{t('Kalibrierdaten sind dokumentierte Angaben, keine automatische Sicherheitsfreigabe.')}</p>
  <label>{t('Messgeräte suchen')}<input type="search" maxLength={120} value={query} onChange={e=>{setQuery(e.target.value);setCursor('');}}/></label>
  {list.error&&<p role="alert" className="notice">{list.error}</p>}
  {!list.data&&!list.error&&<p role="status">{t('Wird geladen …')}</p>}
  {editing!==undefined&&list.data?.canEdit&&<InstrumentForm key={editing?.id??'new'} url={url} token={token} item={editing} today={list.data.today} close={()=>setEditing(undefined)} saved={()=>{setEditing(undefined);setRefresh(x=>x+1);}}/>}
  {list.data&&<ul className="rows">{list.data.items.map(item=><li key={item.id} className="instrument-row"><div><strong>{item.name}</strong><small>{item.serial} · {item.certificateReference}</small><small>{item.calibratedOn} — {item.validUntil}</small><span className={'badge '+(!item.active?'cancelled':item.validUntil<list.data!.today?'delayed':'completed')}>{t(!item.active?'Deaktiviert':item.validUntil<list.data!.today?'Kalibrierung abgelaufen':'Kalibrierzeitraum gültig')}</span></div>{list.data?.canEdit&&<div className="inspection-actions"><button onClick={()=>setEditing(item)}>{t('Bearbeiten')}</button><button onClick={()=>{setHistory(item);setBefore(undefined);}}>{t('Kalibrierhistorie')}</button></div>}</li>)}</ul>}
  {list.data?.items.length===0&&<p className="muted">{t('Keine Messgeräte gefunden.')}</p>}
  {cursor&&<button onClick={()=>setCursor('')}>{t('Erste Seite')}</button>}
  {list.data?.next&&<button onClick={()=>setCursor(list.data!.next!)}>{t('Weitere Messgeräte')}</button>}
  {history&&<section className="inspection-follow-up"><div className="section-line"><h3>{t('Kalibrierhistorie')} · {history.serial}</h3><button onClick={()=>setHistory(null)}>{t('Schließen')}</button></div>
   {versions.error&&<p role="alert">{versions.error}</p>}
   <ul className="rows">{versions.data?.items.map(v=><li key={v.revision}><div><strong>#{v.revision} · {v.name}</strong><small>{v.calibratedOn} — {v.validUntil} · {v.certificateReference}</small><small>{t(v.active?'Aktiv':'Deaktiviert')}</small></div></li>)}</ul>
   {before&&<button onClick={()=>setBefore(undefined)}>{t('Erste Seite')}</button>}
   {versions.data?.next&&<button onClick={()=>setBefore(versions.data!.next)}>{t('Weitere Versionen')}</button>}
  </section>}
 </section>;
}
function InstrumentForm({url,token,item,today,close,saved}:{url:string;token:string;item:Instrument|null;today:string;close:()=>void;saved:()=>void}){
 const {t}=useOwnerLocale();
 const [draft,setDraft]=useState<Draft>(item?{name:item.name,serial:item.serial,certificateReference:item.certificateReference,calibratedOn:item.calibratedOn,validUntil:item.validUntil,active:item.active}:blank);
 const [busy,setBusy]=useState(false),[error,setError]=useState('');
 const retry=useRef({fingerprint:'',key:crypto.randomUUID()});
 return <form className="inspection-follow-up" onSubmit={async e=>{
  e.preventDefault();if(busy)return;
  const body={...draft,id:item?.id??null};const fingerprint=JSON.stringify(body);
  if(retry.current.fingerprint!==fingerprint)retry.current={fingerprint,key:crypto.randomUUID()};
  setBusy(true);setError('');try{await send(url,body,token,retry.current.key,item?.revision??0);saved();}catch(x){setError((x as Error).message);}finally{setBusy(false);}
 }}>
  <h3>{t(item?'Messgerät bearbeiten':'Messgerät anlegen')}</h3>
  {error&&<p role="alert" className="notice">{error}</p>}
  <fieldset className="inspection-fields" disabled={busy}>
   <label>{t('Messgerät')}<input required maxLength={160} value={draft.name} onChange={e=>setDraft({...draft,name:e.target.value})}/></label>
   <label>{t('Seriennummer')}<input required readOnly={!!item} maxLength={120} value={draft.serial} onChange={e=>setDraft({...draft,serial:e.target.value})}/></label>
   <label>{t('Kalibriernachweis / Referenz')}<input required maxLength={200} value={draft.certificateReference} onChange={e=>setDraft({...draft,certificateReference:e.target.value})}/></label>
   <label>{t('Kalibriert am')}<input type="date" required min="1900-01-01" max={today} value={draft.calibratedOn} onChange={e=>setDraft({...draft,calibratedOn:e.target.value})}/></label>
   <label>{t('Gültig bis')}<input type="date" required min={draft.calibratedOn||'1900-01-01'} value={draft.validUntil} onChange={e=>setDraft({...draft,validUntil:e.target.value})}/></label>
   <label><input type="checkbox" checked={draft.active} onChange={e=>setDraft({...draft,active:e.target.checked})}/> {t('Aktiv')}</label>
  </fieldset>
  <div className="inspection-actions"><button type="button" onClick={close} disabled={busy}>{t('Abbrechen')}</button><button className="primary" disabled={busy}>{t('Speichern')}</button></div>
 </form>;
}

export function InstrumentPicker({api,selected,onSelect,disabled}:{api:string;selected:RegisteredInstrument|null;onSelect:(value:RegisteredInstrument|null)=>void;disabled:boolean}){
 const {t}=useOwnerLocale();const [query,setQuery]=useState(''),[term,setTerm]=useState(''),[cursor,setCursor]=useState('');
 useEffect(()=>{const timer=window.setTimeout(()=>setTerm(query.trim()),200);return()=>clearTimeout(timer);},[query]);
 const list=useLoad<Page>(api+'/inspection-instruments?'+new URLSearchParams({q:term,...(cursor?{cursor}:{})}));
 const loading=term!==query.trim()||!list.data;
 const items=list.data?.items.filter(x=>x.active)??[];
 return <div className="instrument-picker">
  <label>{t('Messgeräte suchen')}<input type="search" maxLength={120} value={query} disabled={disabled} onChange={e=>{setQuery(e.target.value);setCursor('');}}/></label>
  <label>{t('Registriertes Messgerät')}<select aria-label={t('Registriertes Messgerät')} value={selected?.id??''} disabled={disabled||loading} onChange={e=>{const row=items.find(x=>x.id===e.target.value);onSelect(row?{...row,measuredOn:selected?.measuredOn??list.data!.today}:null);}}>
   <option value="">{t('Manuelle Angabe (nicht abgeglichen)')}</option>
   {selected&&!items.some(x=>x.id===selected.id)&&<option value={selected.id}>{selected.name} · {selected.serial}</option>}
   {items.map(x=><option key={x.id} value={x.id}>{x.name} · {x.serial}</option>)}
  </select></label>
  {list.error&&<p role="alert">{list.error}</p>}
  {cursor&&<button type="button" onClick={()=>setCursor('')}>{t('Erste Seite')}</button>}
  {list.data?.next&&<button type="button" onClick={()=>setCursor(list.data!.next!)}>{t('Weitere Messgeräte')}</button>}
  {selected&&<><label>{t('Messdatum')}<input type="date" required disabled={disabled} min={selected.calibratedOn} max={list.data?.today&&list.data.today<selected.validUntil?list.data.today:selected.validUntil} value={selected.measuredOn} onChange={e=>onSelect({...selected,measuredOn:e.target.value})}/></label>
   <p className="muted">{t('Kalibriernachweis / Referenz')}: {selected.certificateReference} · {selected.calibratedOn} — {selected.validUntil}</p>
   {items.some(x=>x.id===selected.id&&x.revision!==selected.revision)&&<button type="button" disabled={disabled} onClick={()=>{const row=items.find(x=>x.id===selected.id)!;onSelect({...row,measuredOn:selected.measuredOn});}}>{t('Aktuelle Kalibrierdaten übernehmen')}</button>}
  </>}
 </div>;
}
