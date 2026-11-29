import {useEffect,useRef,useState} from 'react';
import {useLoad} from './useLoad';
import {useOwnerLocale} from './ownerLocale';
import {send} from './api';

type Schedule={id:string;revision:number;assetId:string;sourceRequestId:string;kind:'periodic'|'reinspection';dueOn:string;intervalMonths:number;status:'open'|'closed'|'cancelled';completedRequestId?:string;note:string;at:string};
type Item={schedule:Schedule;asset:{label:string;reference:string}};
type Page={today:string;canEdit:boolean;items:Item[];next?:string};
type Candidate={id:string;assetId:string;template:string;label:string;reference:string;clean:boolean};
type Candidates={items:Candidate[];next?:string};
type Versions={items:Schedule[];next?:number};
type Mode='create'|'reschedule'|'cancel'|'complete';
const labels:Record<string,string>={periodic:'Wiederholungsprüfung',reinspection:'Nachprüfung',open:'Offen',overdue:'Überfällig',upcoming:'In den nächsten 30 Tagen',closed:'Abgeschlossen',cancelled:'Storniert',initial:'Erstprüfung',repair:'Prüfung nach Instandsetzung',other:'Sonstige Prüfung'};

export function InspectionSchedules({api,token,base}:{api:string;token:string;base:string}){
 const {t}=useOwnerLocale();
 const [q,setQ]=useState(''),[term,setTerm]=useState(''),[status,setStatus]=useState('open'),[cursor,setCursor]=useState(''),[refresh,setRefresh]=useState(0);
 const [editor,setEditor]=useState<{mode:Mode;item?:Item}|null>(null);
 const [history,setHistory]=useState<Item|null>(null),[before,setBefore]=useState<number>();
 useEffect(()=>{const id=window.setTimeout(()=>setTerm(q.trim()),200);return()=>clearTimeout(id);},[q]);
 const url=api+'/inspection-schedules';
 const list=useLoad<Page>(url+'?'+new URLSearchParams({q:term,...(status?{status}:{}),...(cursor?{cursor}:{})}),refresh);
 const versions=useLoad<Versions>(history?url+'/'+history.schedule.id+'/history'+(before?'?before='+before:''):undefined,refresh);
 const items=[...(list.data?.items??[])].sort((a,b)=>a.schedule.dueOn.localeCompare(b.schedule.dueOn));
 const link=(id:string)=>base+'/betrieb/anfragen/'+id;
 return <section className="panel inspection-schedules">
  <div className="section-line"><h2>{t('Prüfplanung und Fälligkeiten')}</h2>{list.data?.canEdit&&<button className="primary" onClick={()=>setEditor({mode:'create'})}>{t('Prüftermin anlegen')}</button>}</div>
  <p className="muted">{t('Die Administration legt Fristen und Intervalle fachlich fest. Die Planung ist keine Buchung und keine automatische Sicherheitsfreigabe.')}</p>
  <div className="schedule-filters"><label>{t('Anlage suchen')}<input type="search" maxLength={120} value={q} onChange={e=>{setQ(e.target.value);setCursor('');}}/></label>
   <label>{t('Fälligkeiten filtern')}<select aria-label={t('Fälligkeiten filtern')} value={status} onChange={e=>{setStatus(e.target.value);setCursor('');}}>
    <option value="">{t('Alle')}</option>{['open','overdue','upcoming','closed','cancelled'].map(key=><option key={key} value={key}>{t(labels[key])}</option>)}
   </select></label>
  </div>
  {list.error&&<p role="alert" className="notice">{list.error}</p>}
  {!list.data&&!list.error&&<p role="status">{t('Wird geladen …')}</p>}
  {editor&&list.data?.canEdit&&<ScheduleForm key={editor.mode+':'+(editor.item?.schedule.id??'new')} mode={editor.mode} item={editor.item} url={url} token={token} close={()=>setEditor(null)} saved={()=>{setEditor(null);setRefresh(x=>x+1);}}/>}
  {list.data&&<ul className="rows">{items.map(item=>{const s=item.schedule;const state=s.status==='open'&&s.dueOn<list.data!.today?'overdue':s.status;return <li key={s.id} className="instrument-row">
   <div><strong>{item.asset.label} · {item.asset.reference}</strong><small>{t(labels[s.kind])} · {t('Fällig am')}: <time dateTime={s.dueOn}>{s.dueOn}</time></small>
    <span className={'badge '+(state==='overdue'?'delayed':state==='closed'?'completed':state==='cancelled'?'cancelled':'')}>{t(labels[state])}</span>
    {s.kind==='periodic'&&<small>{t('Intervall in Monaten')}: {s.intervalMonths}</small>}
    <small className="preserve">{s.note}</small><small><a href={link(s.sourceRequestId)}>{t('Ausgangsprüfung')}</a>{s.completedRequestId&&<> · <a href={link(s.completedRequestId)}>{t('Letzte zugeordnete Prüfung')}</a></>}</small>
   </div>
   <div className="inspection-actions">{s.status==='open'&&list.data?.canEdit&&<>
    <button onClick={()=>setEditor({mode:'reschedule',item})}>{t('Termin ändern')}</button>
    <button onClick={()=>setEditor({mode:'complete',item})}>{t('Neue Prüfung zuordnen')}</button>
    <button onClick={()=>setEditor({mode:'cancel',item})}>{t('Termin stornieren')}</button>
   </>}<button onClick={()=>{setHistory(item);setBefore(undefined);}}>{t('Änderungsverlauf')}</button></div>
  </li>})}</ul>}
  {list.data?.items.length===0&&<p>{t('Keine Prüftermine gefunden.')}</p>}
  {cursor&&<button onClick={()=>setCursor('')}>{t('Erste Seite')}</button>}
  {list.data?.next&&<button onClick={()=>setCursor(list.data!.next!)}>{t('Weitere Termine')}</button>}
  {history&&<section className="inspection-follow-up"><div className="section-line"><h3>{t('Änderungsverlauf')} · {history.asset.label}</h3><button onClick={()=>setHistory(null)}>{t('Schließen')}</button></div>
   {versions.error&&<p role="alert">{versions.error}</p>}
   <ul className="rows">{versions.data?.items.map(v=><li key={v.revision}><div><strong>#{v.revision} · {t(labels[v.status])} · {v.dueOn}</strong><small>{v.note}</small>{v.completedRequestId&&<a href={link(v.completedRequestId)}>{t('Zugeordnete Prüfung')}</a>}</div></li>)}</ul>
   {before&&<button onClick={()=>setBefore(undefined)}>{t('Erste Seite')}</button>}{versions.data?.next&&<button onClick={()=>setBefore(versions.data!.next)}>{t('Weitere Versionen')}</button>}
  </section>}
 </section>;
}

function ScheduleForm({mode,item,url,token,close,saved}:{mode:Mode;item?:Item;url:string;token:string;close:()=>void;saved:()=>void}){
 const {t}=useOwnerLocale(),s=item?.schedule;
 const [kind,setKind]=useState<'periodic'|'reinspection'>(s?.kind??'periodic'),[due,setDue]=useState(s?.dueOn??''),[interval,setInterval]=useState(String(s?.intervalMonths||12)),[note,setNote]=useState('');
 const [selected,setSelected]=useState(''),[query,setQuery]=useState(''),[term,setTerm]=useState(''),[cursor,setCursor]=useState('');
 const [busy,setBusy]=useState(false),[error,setError]=useState('');
 const retry=useRef({fingerprint:'',key:crypto.randomUUID()});
 const needsCandidate=mode==='create'||mode==='complete';
 useEffect(()=>{const id=window.setTimeout(()=>setTerm(query.trim()),200);return()=>clearTimeout(id);},[query]);
 const candidates=useLoad<Candidates>(needsCandidate?url+'/candidates?'+new URLSearchParams({q:term,...(cursor?{cursor}:{}),...(s?{asset:s.assetId}:{})}):undefined);
 const options=(candidates.data?.items??[]).filter(x=>mode==='create'?(kind==='periodic')===x.clean:x.clean&&x.template===(kind==='periodic'?'periodic':'repair')&&x.id!==s?.sourceRequestId&&x.id!==s?.completedRequestId);
 const searching=needsCandidate&&(term!==query.trim()||!candidates.data);
 const title=mode==='create'?'Prüftermin anlegen':mode==='reschedule'?'Termin ändern':mode==='cancel'?'Termin stornieren':'Neue Prüfung zuordnen';
 return <form className="inspection-follow-up" onSubmit={async e=>{
  e.preventDefault();if(busy||searching)return;
  if((mode==='cancel'||mode==='complete')&&!window.confirm(t('Änderung verbindlich speichern?')))return;
  const body={action:mode,id:s?.id??null,sourceRequestId:mode==='create'?selected:null,kind,dueOn:due||null,intervalMonths:kind==='periodic'?Number(interval):0,completedRequestId:mode==='complete'?selected:null,note};
  const fingerprint=JSON.stringify(body);if(retry.current.fingerprint!==fingerprint)retry.current={fingerprint,key:crypto.randomUUID()};
  setBusy(true);setError('');try{await send(url+'/commands',body,token,retry.current.key,s?.revision??0);saved();}catch(x){setError((x as Error).message);}finally{setBusy(false);}
 }}>
  <h3>{t(title)}</h3>{error&&<p role="alert" className="notice">{error}</p>}
  <fieldset className="inspection-fields" disabled={busy}>
   {mode==='create'&&<label>{t('Terminart')}<select aria-label={t('Terminart')} value={kind} onChange={e=>{setKind(e.target.value as typeof kind);setSelected('');}}>
    <option value="periodic">{t(labels.periodic)}</option><option value="reinspection">{t(labels.reinspection)}</option>
   </select></label>}
   {needsCandidate&&<>
    <label>{t('Anlage suchen')}<input type="search" maxLength={120} value={query} onChange={e=>{setQuery(e.target.value);setSelected('');setCursor('');}}/></label>
    <label>{t(mode==='create'?'Ausgangsprüfung':'Neue geprüfte Prüfung')}<select aria-label={t(mode==='create'?'Ausgangsprüfung':'Neue geprüfte Prüfung')} required disabled={searching} value={selected} onChange={e=>setSelected(e.target.value)}>
      <option value="">{t('Bitte auswählen')}</option>{options.map(x=><option key={x.id} value={x.id}>{x.label} · {x.reference} · {t(labels[x.template]??x.template)} · {x.id.slice(0,8)}</option>)}
    </select></label>
    {candidates.error&&<p role="alert">{candidates.error}</p>}
    {cursor&&<button type="button" onClick={()=>{setCursor('');setSelected('');}}>{t('Erste Seite')}</button>}
    {candidates.data?.next&&<button type="button" onClick={()=>{setCursor(candidates.data!.next!);setSelected('');}}>{t('Weitere Prüfungen')}</button>}
   </>}
   {(mode==='create'||mode==='reschedule')&&<>
    <label>{t('Fällig am')}<input type="date" required min="1900-01-01" max="2100-12-31" value={due} onChange={e=>setDue(e.target.value)}/></label>
    {kind==='periodic'&&<label>{t('Intervall in Monaten')}<input type="number" min={1} max={120} step={1} required value={interval} onChange={e=>setInterval(e.target.value)}/></label>}
   </>}
   {mode==='complete'&&<p className="muted">{t('Nur eine neue mängelfreie geprüfte Dokumentation derselben Anlage ist zulässig. Der nächste periodische Termin wird ab dem Datum der Freigabe berechnet.')}</p>}
   <label>{t('Begründung der Terminplanung')}<textarea required maxLength={1000} rows={3} value={note} onChange={e=>setNote(e.target.value)}/></label>
  </fieldset>
  <div className="inspection-actions"><button type="button" disabled={busy} onClick={close}>{t('Abbrechen')}</button><button className="primary" disabled={busy||searching||needsCandidate&&!selected}>{t('Speichern')}</button></div>
 </form>;
}
