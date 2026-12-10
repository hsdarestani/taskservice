import { useId, useRef, useState } from 'react';
import { Building2, ChevronDown, ChevronRight, ShieldCheck, UserRound, Wrench } from 'lucide-react';
import { useLocale } from './locale';

const copy={
 de:{heading:'Demo · Arbeitsbereich wählen',hint:'Jeder Bereich benötigt das passende Konto. Die Links ändern keine Berechtigungen.',platform:'Super-Admin',platformHint:'Unternehmen, Tarife, Funktionen',company:'Unternehmenspanel',companyHint:'Aufträge, Kalender, Team',technician:'Technikerpanel',technicianHint:'Einsätze und Berichte',customer:'Kundenportal',customerHint:'Services und Anfragen'},
 en:{heading:'Demo · Choose a workspace',hint:'Each area requires the matching account. These links do not grant access.',platform:'Super admin',platformHint:'Companies, plans, features',company:'Company panel',companyHint:'Jobs, calendar, team',technician:'Technician panel',technicianHint:'Assignments and reports',customer:'Customer portal',customerHint:'Services and requests'}
};
export function DemoNavigation({tenant, compact = false, erp = false}:{tenant?:string; compact?:boolean; erp?:boolean}) {
 const locale=useLocale();
 const t=copy[locale];
 const [open, setOpen] = useState(false);
 const switcher = useRef<HTMLButtonElement>(null);
 const linksId = useId();
 const safe=tenant && /^[a-z0-9][a-z0-9-]{0,62}$/.test(tenant);
 const base=safe?'/unternehmen/'+encodeURIComponent(tenant!):'';
 const current=location.pathname;
 const items=[
  {href:'/plattform',label:t.platform,hint:t.platformHint,Icon:ShieldCheck,active:current==='/plattform'},
  ...(base?[{href:base+'/betrieb',label:t.company,hint:erp ? (locale === 'en' ? 'Requests, portal, ERP' : 'Anfragen, Portal, ERP') : t.companyHint,Icon:Building2,active:current.startsWith(base+'/betrieb')},
    ...(!erp ? [{href:base+'/technik',label:t.technician,hint:t.technicianHint,Icon:Wrench,active:current.startsWith(base+'/technik')}] : []),
    {href:base,label:t.customer,hint:t.customerHint,Icon:UserRound,active:current===base||current===base+'/konto'}]:[])
 ];
 return <nav className={'demo-workspaces' + (compact ? ' demo-workspaces-compact' : '')} aria-label={t.heading}
  onKeyDown={event => {
   if (event.key === 'Escape' && open && switcher.current?.getClientRects().length) {
    setOpen(false);
    switcher.current.focus();
   }
  }}>
  <div className="demo-workspaces-inner">
   {compact && <button className="demo-switcher" ref={switcher} aria-expanded={open} aria-controls={linksId}
    type="button" onClick={() => setOpen(current => !current)}>{t.heading}<ChevronDown size={16} aria-hidden/></button>}
   <div className="demo-workspaces-content" id={linksId} data-open={open}>
   <div className="demo-workspaces-title"><strong>{t.heading}</strong><small>{t.hint}</small></div>
   <div className="demo-workspaces-links">{items.map(({href,label,hint,Icon,active})=><a key={href} href={href} aria-current={active?'page':undefined}>
    <Icon size={20} aria-hidden/><span><strong>{label}</strong><small>{hint}</small></span><ChevronRight size={15} aria-hidden/>
   </a>)}</div>
   </div>
  </div>
 </nav>;
}
