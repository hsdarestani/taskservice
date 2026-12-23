import { useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { useLocale } from './locale';
import { useLoad } from './useLoad';
import { ApiError, send, sessionUrl } from './api';
import { InstrumentPicker } from './InstrumentRegister';
import type { RegisteredInstrument } from './InstrumentRegister';
import { useOwnerLocale } from './ownerLocale';

type Measurement={label:string;value:number;unit:string;note:string};
type Evidence={basis:string;instrument:string;instrumentId:string;notes:string;assessment:string|null;measurements:Measurement[];defects:string};
type FollowUp={status:string;correction:string;reviewNote?:string};
type QualificationProof={title:string;evidenceReference:string;revision:number;validFrom:string;validUntil:string};
type Snapshot={protocols?:{revision:number;createdAt:string;sha256:string}[];qualification?:{required:boolean;mayInspect:boolean;mayReview:boolean};instrument?:RegisteredInstrument;followUp?:FollowUp;revision:number;status?:string;template?:string;passportAvailable?:boolean;asset?:{id:string;label:string;reference:string};evidence?:Evidence;actions:string[];history:{revision:number;action:string;at:string;snapshot:{reason?:string;status:string;evidence:Evidence;qualification?:QualificationProof;instrument?:RegisteredInstrument;followUp?:FollowUp}}[]};
type Assets={items:{id:string;label:string;reference:string}[];next?:string};
const copy={
 de:{heading:'Elektroprüfung',intro:'Dokumentation der fachlichen Prüfung. Keine automatische Normkonformität oder Sicherheitsfreigabe.',loading:'Prüfung wird geladen …',asset:'Anlage',search:'Anlage suchen',choose:'Bitte auswählen',more:'Weitere Anlagen',first:'Erste Seite',template:'Prüfart',initial:'Erstprüfung',periodic:'Wiederholungsprüfung',repair:'Prüfung nach Instandsetzung',other:'Sonstige Prüfung',create:'Prüfung anlegen',none:'Keine Prüfung angelegt. Eine Administration muss zuerst eine Anlage zuordnen.',basis:'Prüfgrundlage / angewandte Vorgaben',instrument:'Messgerät',instrumentId:'Gerätekennung / Seriennummer',notes:'Fachliche Beurteilung und Prüfbedingungen',assessment:'Beurteilung durch die prüfende Person',pass:'Bestanden (fachliche Angabe)',fail:'Nicht bestanden',inconclusive:'Nicht abschließend beurteilbar',measurements:'Messwerte',label:'Messgröße / Messpunkt',value:'Messwert',unit:'Einheit',note:'Bemerkung',add:'Messwert hinzufügen',remove:'Entfernen',defects:'Mängel und Feststellungen',save:'Entwurf speichern',submit:'Zur Prüfung einreichen',approve:'Dokumentation freigeben',return:'Zur Überarbeitung zurückgeben',reason:'Begründung der Prüfentscheidung',history:'Änderungsverlauf',draft:'Entwurf',submitted:'Eingereicht',returned:'Zurückgegeben',approved:'Dokumentation geprüft',busy:'Wird gespeichert …',reload:'Neu laden',readonly:'Keine Bearbeitungsaktion verfügbar.',invalid:'Bitte vervollständigen Sie die Messwertzeilen.',confirm:'Prüfentscheidung verbindlich dokumentieren?',followUp:'Mängelbeseitigung',correction:'Durchgeführte Maßnahmen und Nachweise',record_correction:'Maßnahmen dokumentieren',review_correction:'Maßnahmen geprüft',return_correction:'Maßnahmen zur Überarbeitung zurückgeben',recorded:'Maßnahmen dokumentiert',reviewed:'Maßnahmen geprüft',open:'Offen',followHint:'Die ursprüngliche Prüfbeurteilung bleibt unverändert. Dies ersetzt keine erneute Prüfung oder Sicherheitsfreigabe.'},
 en:{heading:'Electrical inspection',intro:'Record the professional inspection. No automatic standards compliance or safety certification.',loading:'Loading inspection…',asset:'Asset',search:'Search assets',choose:'Choose an option',more:'More assets',first:'First page',template:'Inspection type',initial:'Initial inspection',periodic:'Periodic inspection',repair:'Inspection after repair',other:'Other inspection',create:'Create inspection',none:'No inspection yet. An administrator must first assign an asset.',basis:'Inspection basis / applicable requirements',instrument:'Test instrument',instrumentId:'Instrument identifier / serial number',notes:'Professional assessment and test conditions',assessment:'Assessment by the inspecting person',pass:'Passed (professional assessment)',fail:'Failed',inconclusive:'Inconclusive',measurements:'Measurements',label:'Quantity / measurement point',value:'Measured value',unit:'Unit',note:'Note',add:'Add measurement',remove:'Remove',defects:'Defects and findings',save:'Save draft',submit:'Submit for review',approve:'Approve documentation',return:'Return for revision',reason:'Reason for review decision',history:'Change history',draft:'Draft',submitted:'Submitted',returned:'Returned',approved:'Documentation reviewed',busy:'Saving…',reload:'Reload',readonly:'No editing action available.',invalid:'Complete the measurement rows.',confirm:'Record this review decision?',followUp:'Corrective actions',correction:'Actions taken and supporting evidence',record_correction:'Record corrective actions',review_correction:'Review actions',return_correction:'Return actions for revision',recorded:'Actions recorded',reviewed:'Actions reviewed',open:'Open',followHint:'The original assessment remains unchanged. This does not replace a new inspection or safety certification.'}
};
export function InspectionPanel({api,base,id,token}:{api:string;base:string;id:string;token:string}) {
 const lang=useLocale(), t=copy[lang];
 const [rev,setRev]=useState(0);
 const endpoint=api+'/requests/'+id+'/inspection';
 const loaded=useLoad<Snapshot>(endpoint,rev);
 const data=loaded.data;
 return <section className="panel inspection-panel">
  <div className="section-line"><h2>{t.heading}</h2><button type="button" onClick={()=>setRev(v=>v+1)}>{t.reload}</button></div>
  <p className="muted">{t.intro}</p>
  {loaded.error&&<p role="alert" className="notice">{loaded.error}</p>}
  {!data&&!loaded.error&&<p role="status">{t.loading}</p>}
  {data&&<Editor key={data.revision} data={data} base={base} endpoint={endpoint} token={token} onChange={()=>setRev(v=>v+1)}/>}
 </section>;
}
function Editor({data,base,endpoint,token,onChange}:{data:Snapshot;base:string;endpoint:string;token:string;onChange:()=>void}) {
 const lang=useLocale(),t=copy[lang];
 const [query,setQuery]=useState(''),[cursor,setCursor]=useState(''),[asset,setAsset]=useState(''),[template,setTemplate]=useState('initial');
 const [term,setTerm]=useState('');
 useEffect(()=>{const timer=window.setTimeout(()=>setTerm(query.trim()),200);return()=>window.clearTimeout(timer);},[query]);
 const assets=useLoad<Assets>(data.actions.includes('create')?endpoint+'/assets?'+new URLSearchParams({q:term,...(cursor?{cursor}:{})}):undefined);
 const searching=term!==query.trim()||(!assets.data&&!assets.error);
 const [error,setError]=useState(''),[busy,setBusy]=useState(false);
 const retry=useRef({fingerprint:'',key:crypto.randomUUID()});
 const initial=data.evidence??{basis:'',instrument:'',instrumentId:'',notes:'',assessment:null,measurements:[],defects:''};
 const [evidence,setEvidence]=useState(initial);
 const [instrument,setInstrument]=useState<RegisteredInstrument|null>(data.instrument??null);
 const {t:translate}=useOwnerLocale();
 const [rows,setRows]=useState(()=>initial.measurements.map(m=>({...m,value:String(m.value),id:crypto.randomUUID()})));
 const [reason,setReason]=useState('');
 const [attested,setAttested]=useState(false);
 const [correction,setCorrection]=useState(data.followUp?.correction??'');
 const [correctionReason,setCorrectionReason]=useState('');
 const editable=data.actions.includes('save'), reviewing=data.actions.includes('approve');
 const label=(key:string)=>t[key as keyof typeof t]??key;
 async function command(body:unknown) {
  if(busy)return;
  const fingerprint=JSON.stringify([body,data.revision]);
  if(retry.current.fingerprint!==fingerprint)retry.current={fingerprint,key:crypto.randomUUID()};
  setBusy(true);setError('');
  try{await send(endpoint+'/commands',body,token,retry.current.key,data.revision);onChange();}
  catch(cause){setError((cause as Error).message);if(cause instanceof ApiError&&cause.status===412)onChange();}
  finally{setBusy(false);}
 }
 function submit(e:FormEvent<HTMLFormElement>){
  e.preventDefault();
  const action=(e.nativeEvent as SubmitEvent).submitter?.getAttribute('value')??'save';
  if(rows.some(m=>!m.label.trim()||!m.unit.trim()||!m.value.trim()||!Number.isFinite(Number(m.value)))){setError(t.invalid);return;}
  void command({action,registeredInstrument:instrument?{id:instrument.id,revision:instrument.revision,measuredOn:instrument.measuredOn}:null,evidence:{...evidence,measurements:rows.map(({id,...m})=>({...m,value:Number(m.value)}))}});
 }
 return <>
  {error&&<p role="alert" className="notice">{error}</p>}
  {!data.status?data.actions.includes('create')?<form onSubmit={e=>{e.preventDefault();void command({action:'create',assetId:asset,template});}}>
   <label>{t.search}<input type="search" maxLength={120} value={query} disabled={busy} onChange={e=>{setQuery(e.target.value);setCursor('');setAsset('');}}/></label>
   <label>{t.asset}<select aria-label={t.asset} required value={asset} disabled={busy||searching} onChange={e=>setAsset(e.target.value)}>
    <option value="">{t.choose}</option>{assets.data?.items.map(a=><option key={a.id} value={a.id}>{a.label} · {a.reference}</option>)}
   </select></label>
   {searching&&<p role="status">{t.loading}</p>}
   {assets.error&&<p role="alert">{assets.error}</p>}
   {assets.data?.next&&<button type="button" onClick={()=>{setCursor(assets.data!.next!);setAsset('');}}>{t.more}</button>}
   {cursor&&<button type="button" onClick={()=>{setCursor('');setAsset('');}}>{t.first}</button>}
   <label>{t.template}<select aria-label={t.template} value={template} disabled={busy} onChange={e=>setTemplate(e.target.value)}>
    {['initial','periodic','repair','other'].map(k=><option key={k} value={k}>{label(k)}</option>)}</select></label>
   <button className="primary" disabled={busy||searching||!asset}>{t.create}</button>
  </form>:<p>{t.none}</p>:<>
   <p><strong>{data.asset?.label}</strong> · {data.asset?.reference} · {label(data.template??'')} · {label(data.status)}</p>
   {data.passportAvailable&&data.asset&&<a href={base+'/anlagen/'+data.asset.id}>{translate('Anlagenpass öffnen')}</a>}
   {editable&&data.qualification?.required&&!data.qualification.mayInspect&&<p className="notice" role="status">{translate("Qualifikation fehlt oder deckt diesen Prüfbereich nicht ab. Ein Entwurf kann gespeichert werden.")}</p>}
   {data.qualification?.required&&!data.qualification.mayReview&&(reviewing||data.actions.includes("review_correction"))&&<p className="notice" role="status">{translate("Für die Freigabe ist eine gültige dokumentierte Prüfberechtigung erforderlich.")}</p>}
   <form onSubmit={submit}>
    <fieldset disabled={!editable||busy} className="inspection-fields">
     <label>{t.basis}<input maxLength={300} value={evidence.basis} onChange={e=>setEvidence({...evidence,basis:e.target.value})}/></label>
     {editable&&<InstrumentPicker api={endpoint.split('/requests/')[0]} selected={instrument} disabled={busy} onSelect={value=>{setInstrument(value);if(value)setEvidence(current=>({...current,instrument:value.name,instrumentId:value.serial}));}}/>}
     {(['instrument','instrumentId'] as const).map(k=><label key={k}>{t[k]}<input readOnly={!!instrument} maxLength={k==='instrument'?160:120} value={evidence[k]} onChange={e=>setEvidence({...evidence,[k]:e.target.value})}/></label>)}
     {!editable&&<p className="muted">{instrument?translate('Kalibriernachweis / Referenz')+': '+instrument.certificateReference+' · '+instrument.calibratedOn+' — '+instrument.validUntil+' · '+translate('Messdatum')+': '+instrument.measuredOn:translate('Manuelle Angabe (nicht abgeglichen)')}</p>}
     <h3>{t.measurements}</h3>
     {rows.map((m,i)=><div className="inspection-measurement" key={m.id}>
       {(['label','value','unit','note'] as const).map(k=><label key={k}>{t[k]}<input type={k==='value'?'number':'text'} step={k==='value'?'any':undefined} maxLength={k==='label'?160:k==='unit'?24:300} value={m[k]} onChange={e=>setRows(v=>v.map((r,j)=>j===i?{...r,[k]:e.target.value}:r))}/></label>)}
       {editable&&<button type="button" onClick={()=>setRows(v=>v.filter(r=>r.id!==m.id))}>{t.remove}</button>}
     </div>)}
     {editable&&rows.length<40&&<button type="button" onClick={()=>setRows(v=>[...v,{id:crypto.randomUUID(),label:'',value:'',unit:'',note:''}])}>{t.add}</button>}
     <label>{t.notes}<textarea rows={4} maxLength={3000} value={evidence.notes} onChange={e=>setEvidence({...evidence,notes:e.target.value})}/></label>
     <label>{t.assessment}<select aria-label={t.assessment} value={evidence.assessment??''} onChange={e=>setEvidence({...evidence,assessment:e.target.value||null})}>
      <option value="">{t.choose}</option>{['pass','fail','inconclusive'].map(k=><option key={k} value={k}>{label(k)}</option>)}
     </select></label>
     <label>{t.defects}<textarea rows={3} maxLength={3000} value={evidence.defects} onChange={e=>setEvidence({...evidence,defects:e.target.value})}/></label>
    </fieldset>
    {editable&&<div className="inspection-actions"><button value="save" disabled={busy}>{t.save}</button><button className="primary" value="submit" disabled={busy||!!data.qualification?.required&&!data.qualification.mayInspect}>{t.submit}</button></div>}
   </form>
   {reviewing&&<form onSubmit={e=>{e.preventDefault();const action=(e.nativeEvent as SubmitEvent).submitter?.getAttribute('value');if(action&&window.confirm(t.confirm))void command({action,reason,attested:action==='approve'?attested:null});}}>
    <label>{t.reason}<textarea required maxLength={1000} value={reason} disabled={busy} onChange={e=>setReason(e.target.value)}/></label>
    <label className="inspection-attestation"><input type="checkbox" checked={attested} onChange={e=>setAttested(e.target.checked)} disabled={busy}/>{translate("Ich bestätige die fachliche Prüfung der Dokumentation.")}</label>
    <button value="return" disabled={busy}>{t.return}</button><button className="primary" value="approve" disabled={busy||!attested||!!data.qualification?.required&&!data.qualification.mayReview}>{t.approve}</button>
   </form>}
   {!editable&&!reviewing&&<p className="muted">{t.readonly}</p>}
   {data.status==='approved'&&evidence.defects.trim()&&<section className="inspection-follow-up">
    <h3>{t.followUp} · {label(data.followUp?.status??'open')}</h3><p className="muted">{t.followHint}</p>
    <p className="preserve">{evidence.defects}</p>
    {data.followUp?.reviewNote&&<p className="notice">{t.reason}: {data.followUp.reviewNote}</p>}
    {data.actions.includes('record_correction')?<form onSubmit={e=>{e.preventDefault();void command({action:'record_correction',correction});}}>
     <label>{t.correction}<textarea required maxLength={3000} rows={4} value={correction} onChange={e=>setCorrection(e.target.value)} disabled={busy}/></label>
     <button className="primary" disabled={busy}>{t.record_correction}</button>
    </form>:data.followUp&&<p className="preserve">{data.followUp.correction}</p>}
    {data.actions.includes('review_correction')&&<form onSubmit={e=>{e.preventDefault();const action=(e.nativeEvent as SubmitEvent).submitter?.getAttribute('value');if(action&&window.confirm(t.confirm))void command({action,reason:correctionReason,attested:action==='review_correction'?attested:null});}}>
     <label>{t.reason}<textarea required maxLength={1000} value={correctionReason} onChange={e=>setCorrectionReason(e.target.value)} disabled={busy}/></label>
     <label className="inspection-attestation"><input type="checkbox" checked={attested} onChange={e=>setAttested(e.target.checked)} disabled={busy}/>{translate("Ich bestätige die fachliche Prüfung der Dokumentation.")}</label>
     <div className="inspection-actions"><button value="return_correction" disabled={busy}>{t.return_correction}</button><button className="primary" value="review_correction" disabled={busy||!attested||!!data.qualification?.required&&!data.qualification.mayReview}>{t.review_correction}</button></div>
    </form>}
   </section>}
   {!!data.protocols?.length&&<section className="inspection-follow-up"><h3>{translate("Archivierte Prüfprotokolle")}</h3>
    <p className="muted">{translate("Unveränderliche PDF-Versionen mit dokumentierter Freigabe; keine qualifizierte elektronische Signatur.")}</p>
    <ul className="rows">{data.protocols.map(p=><li key={p.revision}><div><strong>{translate("Dokumentversion")} {p.revision}</strong><small>{new Intl.DateTimeFormat(lang==='de'?'de-DE':'en-GB',{dateStyle:'medium',timeStyle:'short',timeZone:'Europe/Berlin'}).format(new Date(p.createdAt))}</small><small className="protocol-checksum">SHA-256: {p.sha256}</small></div>
     <a className="primary" href={sessionUrl(endpoint+'/protocols/'+p.revision+'/pdf')}>{translate("Prüfprotokoll herunterladen")}</a></li>)}</ul>
   </section>}
   <h3>{t.history}</h3><div className="report-history">{data.history.map(h=><details key={h.revision}>
    <summary>#{h.revision} · {label(h.action)} · <time dateTime={h.at}>{new Intl.DateTimeFormat(lang==='de'?'de-DE':'en-GB',{dateStyle:'medium',timeStyle:'short',timeZone:'Europe/Berlin'}).format(new Date(h.at))}</time></summary>
    <p>{label(h.snapshot.status)}</p>{h.snapshot.reason&&<p className="notice">{t.reason}: {h.snapshot.reason}</p>}
    {h.snapshot.followUp&&<p className="preserve">{t.followUp}: {h.snapshot.followUp.correction} · {label(h.snapshot.followUp.status)}</p>}
    {h.snapshot.qualification&&<p>{translate("Qualifikationsnachweis")}: {h.snapshot.qualification.title} · {h.snapshot.qualification.evidenceReference} · #{h.snapshot.qualification.revision}</p>}
    {h.snapshot.instrument&&<p>{translate('Kalibriernachweis / Referenz')}: {h.snapshot.instrument.certificateReference} · {h.snapshot.instrument.measuredOn}</p>}
    <p className="preserve">{h.snapshot.evidence.notes}</p><p className="preserve">{h.snapshot.evidence.defects}</p>
    <ul>{h.snapshot.evidence.measurements.map((m,i)=><li key={i}>{m.label}: {m.value} {m.unit} · {m.note}</li>)}</ul>
   </details>)}</div>
  </>}
 </>;
}
