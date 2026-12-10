import {useRef,useState} from 'react';
import {useOwnerLocale} from './ownerLocale';
import {useLoad} from './useLoad';
import {send,sessionUrl,ApiError} from './api';

type Version={revision:number;createdAt:string;sha256:string};
type Publication={revision?:number;canPublish?:boolean;canRevoke?:boolean;recipientChanged?:boolean;publishedRevision?:number;processingAvailable?:boolean;versions?:Version[];published?:{revision:number;publishedAt:string}};
export function InspectionPublicationPanel({api,id,token}:{api:string;id:string;token:string}){
 const {t}=useOwnerLocale();const url=api+'/requests/'+id+'/inspection-publication';
 const [refresh,setRefresh]=useState(0);const result=useLoad<Publication>(url,refresh);const data=result.data;
 const download=(revision:number)=>sessionUrl(url+'/versions/'+revision+'/pdf');
 return <section className="panel inspection-publication">
  <div className="section-line"><h2>{t('Prüfprotokolle für Kunden')}</h2><button className="text-button" onClick={()=>setRefresh(x=>x+1)}>{t('Aktualisieren')}</button></div>
  {result.error&&<p className="notice" role="alert">{result.error}</p>}
  {!data&&!result.error&&<p role="status">{t('Wird geladen …')}</p>}
  {data?.versions!==undefined?<Publisher key={data.revision} data={data} url={url} token={token} download={download} refresh={()=>setRefresh(x=>x+1)}/>:data?.published?
    <div><p>{t('Dokumentversion')} {data.published.revision} · {t('Veröffentlicht am')} {new Date(data.published.publishedAt).toLocaleDateString()}</p><a className="primary" href={download(data.published.revision)}>{t('Kundenprotokoll herunterladen')}</a></div>:data&&<p className="muted">{t('Hier erscheint Ihr Prüfprotokoll, sobald es veröffentlicht wurde.')}</p>}
 </section>;
}

function Publisher({data,url,token,download,refresh}:{data:Publication;url:string;token:string;download:(revision:number)=>string;refresh:()=>void}){
 const {t}=useOwnerLocale();const latest=data.versions?.[0];const [previewed,setPreviewed]=useState(false),[attested,setAttested]=useState(false),[reason,setReason]=useState(''),[busy,setBusy]=useState(false),[error,setError]=useState('');
 const retry=useRef({fingerprint:'',key:crypto.randomUUID()});
 async function command(action:'publish'|'revoke'){
  if(busy||!reason.trim()||!window.confirm(t('Änderung verbindlich speichern?')))return;
  const revision=action==='publish'?latest?.revision:data.publishedRevision;if(!revision)return;
  const body={action,revision,reason,attested:action==='publish'?attested:null};
  const fingerprint=JSON.stringify(body);if(retry.current.fingerprint!==fingerprint)retry.current={fingerprint,key:crypto.randomUUID()};
  setBusy(true);setError('');try{await send(url+'/commands',body,token,retry.current.key,data.revision);refresh();}catch(x){setError((x as Error).message);if(x instanceof ApiError&&x.status===412)refresh();}finally{setBusy(false);}
 }
 return <>
  <p>{data.publishedRevision?t('Veröffentlichte Kundenfassung')+' · '+t('Dokumentversion')+' '+data.publishedRevision:t('Keine Kundenfassung veröffentlicht.')}</p>
  {data.processingAvailable===false&&<p className="notice">{t('Veröffentlichung deaktiviert. Ein Widerruf bleibt möglich.')}</p>}
  <p className="muted">{t('Kundenfassungen enthalten fachliche Angaben, aber keine internen Freigabebegründungen oder Qualifikationsnachweise. Prüfen Sie auch alle Freitexte vor Veröffentlichung.')}</p>
  <ul className="rows">{data.versions?.map(v=><li key={v.revision}><div><strong>{t('Dokumentversion')} {v.revision}</strong><small className="protocol-checksum">SHA-256: {v.sha256}</small></div><a href={download(v.revision)} onClick={()=>{if(v.revision===latest?.revision)setPreviewed(true);}}>{t('Kundenfassung zur Prüfung herunterladen')}</a></li>)}</ul>
  {error&&<p role="alert" className="notice">{error}</p>}
  {(data.canPublish&&latest&&(latest.revision!==data.publishedRevision||data.recipientChanged)||data.canRevoke)&&<form className="inspection-follow-up" onSubmit={e=>e.preventDefault()}>
   <label>{t('Begründung der Veröffentlichung / des Widerrufs')}<textarea required maxLength={1000} rows={3} value={reason} onChange={e=>setReason(e.target.value)} disabled={busy}/></label>
   {data.canPublish&&latest&&(latest.revision!==data.publishedRevision||data.recipientChanged)&&<label className="inspection-attestation"><input type="checkbox" checked={attested} disabled={busy||!previewed} onChange={e=>setAttested(e.target.checked)}/>{t('Ich habe die aktuelle Kundenfassung geprüft und bestätige die Weitergabe an das zugeordnete Kundenkonto.')}</label>}
   <div className="inspection-actions">
    {data.canPublish&&latest&&(latest.revision!==data.publishedRevision||data.recipientChanged)&&<button className="primary" type="button" disabled={busy||!reason.trim()||!attested} onClick={()=>void command('publish')}>{t('Kundenfassung veröffentlichen')}</button>}
    {data.canRevoke&&<button type="button" disabled={busy||!reason.trim()} onClick={()=>void command('revoke')}>{t('Kundenzugriff widerrufen')}</button>}
   </div>
   {data.canRevoke&&<small>{t('Der Widerruf sperrt zukünftige Downloads, nicht bereits heruntergeladene Dateien.')}</small>}
  </form>}
 </>;
}
