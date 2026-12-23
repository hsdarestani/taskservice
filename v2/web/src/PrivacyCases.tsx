import { useState } from 'react';
import { send } from './api';
import { useLocale } from './locale';
import { useLoad } from './useLoad';

type PrivacyCase = {id:string; requestId:string; kind:string; state:string; revision:number; createdAt:string; updatedAt:string; decisionReference?:string};
const kinds: Record<string,[string,string]> = {access:['Auskunft','Access'],correction:['Berichtigung','Correction'],erasure:['Löschung','Erasure'],restriction:['Einschränkung','Restriction']};
const states: Record<string,[string,string]> = {open:['Eingegangen','Received'],review:['In Bearbeitung','Under review'],hold:['Zurückgestellt','On hold'],closed:['Abgeschlossen','Closed']};

export function CustomerPrivacyCases({endpoint,token}: {endpoint:string;token:string}) {
  const en = useLocale() === 'en';
  const tr = (de:string,english:string) => en ? english : de;
  const [kind,choose] = useState('access');
  const [refresh,reload] = useState(0);
  const [feedback,setFeedback] = useState('');
  const [error,setError] = useState('');
  const [busy,setBusy] = useState(false);
  const cases = useLoad<PrivacyCase[]>(endpoint,refresh);
  const pending = cases.data?.some(row => row.kind === kind && row.state !== 'closed');
  async function create() {
    setBusy(true);setError('');setFeedback('');
    try {await send(endpoint,{kind},token);setFeedback(tr('Anliegen eingereicht.','Request submitted.'));reload(x=>x+1);}
    catch(cause){setError((cause as Error).message);}
    finally{setBusy(false);}
  }
  return <section className="ticket-surface" aria-labelledby="privacy-case-heading">
    <h2 id="privacy-case-heading">{tr('Datenschutzanliegen','Privacy requests')}</h2>
    <p>{tr('Bitte den Betrieb um Prüfung eines Anliegens zu diesem Vorgang. Es werden keine Daten automatisch gelöscht.','Ask the company to review a privacy request about this service. No data is deleted automatically.')}</p>
    {(cases.error || error) && <p role="alert" className="notice">{cases.error || error}</p>}
    {feedback && <p role="status">{feedback}</p>}
    {!cases.data && !cases.error && <p role="status">{tr('Anliegen werden geladen …','Loading requests…')}</p>}
    {cases.data?.length === 0 && <p className="muted">{tr('Noch keine Anliegen.','No requests yet.')}</p>}
    {!!cases.data?.length && <ul className="rows">{cases.data.map(row=><li key={row.id}><strong>{kinds[row.kind]?.[en?1:0]}</strong><small>{states[row.state]?.[en?1:0]}</small></li>)}</ul>}
    {cases.data && <form onSubmit={event=>{event.preventDefault();if(!busy&&!pending)void create();}}>
      <label>{tr('Anliegen auswählen','Choose request')}<select value={kind} onChange={event=>choose(event.target.value)}>{Object.entries(kinds).map(([key,label])=><option key={key} value={key}>{label[en?1:0]}</option>)}</select></label>
      {pending && <p className="muted">{tr('Dieses Anliegen wird bereits bearbeitet.','This request is already being reviewed.')}</p>}
      <button type="submit" disabled={busy||pending}>{tr('Anliegen einreichen','Submit request')}</button>
    </form>}
  </section>;
}

type Action = 'review'|'hold'|'resume'|'close';
const actions: Record<Action,[string,string]> = {review:['Bearbeitung beginnen','Start review'],hold:['Zurückstellen','Place on hold'],resume:['Fortsetzen','Resume review'],close:['Abschließen','Close request']};

export function CompanyPrivacyCases({endpoint,token,requestPath}: {endpoint:string;token:string;requestPath:string}) {
  const en = useLocale() === 'en';
  const tr = (de:string,english:string) => en ? english : de;
  const [refresh,reload] = useState(0);
  const [cursor,setCursor] = useState('');
  const [closed,setClosed] = useState(false);
  const [selected,select] = useState<{row:PrivacyCase;action:Action}>();
  const [reference,setReference] = useState('');
  const [feedback,setFeedback] = useState('');
  const [error,setError] = useState('');
  const [busy,setBusy] = useState(false);
  const cases = useLoad<{items:PrivacyCase[];nextCursor?:string}>(endpoint+'?closed='+closed+(cursor?'&cursor='+encodeURIComponent(cursor):''),refresh);
  function choose(row:PrivacyCase,action:Action){select({row,action});setReference('');setError('');setFeedback('');}
  async function apply() {
    if(!selected||busy)return;
    setBusy(true);setError('');setFeedback('');
    try {await send(`${endpoint}/${selected.row.id}/commands`,{action:selected.action,reference:selected.action==='review'?null:reference.trim()},token,crypto.randomUUID(),selected.row.revision);
      select(undefined);setFeedback(tr('Bearbeitungsschritt gespeichert.','Review step saved.'));setCursor('');reload(x=>x+1);}
    catch(cause){setError((cause as Error).message);}
    finally{setBusy(false);}
  }
  return <section className="panel" aria-labelledby="company-privacy-title">
    <div className="section-line"><h2 id="company-privacy-title">{tr('Datenschutzanliegen','Privacy requests')}</h2><button className="text-button" onClick={()=>{select(undefined);reload(x=>x+1);}}>{tr('Aktualisieren','Refresh')}</button></div>
    <p>{tr('Erfassen Sie den Bearbeitungsstand und eine interne Entscheidungsreferenz. Dieser Bereich verändert oder löscht keine Kundendaten.','Record review status and an internal decision reference. This area neither changes nor deletes customer data.')}</p>
    <label>{tr('Bearbeitungsstand','Review status')}<select value={closed?'closed':'open'} onChange={event=>{setClosed(event.target.value==='closed');setCursor('');select(undefined);}}><option value="open">{tr('Offene Anliegen','Open requests')}</option><option value="closed">{tr('Abgeschlossene Anliegen','Closed requests')}</option></select></label>
    {(cases.error||error)&&<p role="alert" className="notice">{cases.error||error}</p>}
    {feedback&&<p role="status">{feedback}</p>}
    {!cases.data&&!cases.error&&<p role="status">{tr('Anliegen werden geladen …','Loading requests…')}</p>}
    {cases.data?.items.length===0&&<p className="muted">{closed?tr('Keine abgeschlossenen Anliegen.','No closed requests.'):tr('Keine offenen Datenschutzanliegen.','No open privacy requests.')}</p>}
    {!!cases.data?.items.length&&<ul className="rows mail-recovery-list">{cases.data.items.map(row=><li key={row.id}>
      <div style={{minWidth:0,overflowWrap:'anywhere'}}><strong>{kinds[row.kind]?.[en?1:0]} · {states[row.state]?.[en?1:0]}</strong><small><a href={`${requestPath}/${row.requestId}`}>{tr('Vorgang öffnen','Open request')}</a></small>{row.decisionReference&&<small>{tr('Referenz','Reference')}: {row.decisionReference}</small>}</div>
      <div className="actions">{(row.state==='closed'?[]:row.state==='open'?['review']:row.state==='hold'?['resume']:['hold','close']).map(action=><button type="button" key={action} disabled={busy} onClick={()=>choose(row,action as Action)}>{actions[action as Action][en?1:0]}</button>)}</div>
    </li>)}</ul>}
    {selected&&<form onSubmit={event=>{event.preventDefault();void apply();}}>
      <h3>{actions[selected.action][en?1:0]}</h3>
      {selected.action!=='review'&&<label>{tr('Interne Entscheidungsreferenz (keine personenbezogenen Daten)','Internal decision reference (no personal data)')}<input required maxLength={80} value={reference} onChange={event=>setReference(event.target.value)}/></label>}
      <p>{tr('Bestätigen Sie den dokumentierten Bearbeitungsschritt. Eine Datenlöschung erfolgt hier nicht.','Confirm this documented review step. It does not erase any data.')}</p>
      <button type="submit" disabled={busy}>{tr('Bestätigen','Confirm')}</button> <button type="button" disabled={busy} onClick={()=>select(undefined)}>{tr('Abbrechen','Cancel')}</button>
    </form>}
    {cases.data?.nextCursor&&<button type="button" onClick={()=>{select(undefined);setCursor(cases.data!.nextCursor!);}}>{tr('Weitere Anliegen','More requests')}</button>}
    {cursor&&<button type="button" onClick={()=>{select(undefined);setCursor('');}}>{tr('Zur ersten Seite','First page')}</button>}
  </section>;
}
