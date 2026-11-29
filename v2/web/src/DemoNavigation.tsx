import { Building2, ChevronRight, ShieldCheck, UserRound, Wrench } from 'lucide-react';
import { useLocale } from './locale';

const copy={
 de:{heading:'Demo · Arbeitsbereich wählen',hint:'Jeder Bereich benötigt das passende Konto. Die Links ändern keine Berechtigungen.',platform:'Super-Admin',platformHint:'Unternehmen, Tarife, Funktionen',company:'Unternehmenspanel',companyHint:'Aufträge, Kalender, Team',technician:'Technikerpanel',technicianHint:'Einsätze und Berichte',customer:'Kundenportal',customerHint:'Services und Anfragen'},
 en:{heading:'Demo · Choose a workspace',hint:'Each area requires the matching account. These links do not grant access.',platform:'Super admin',platformHint:'Companies, plans, features',company:'Company panel',companyHint:'Jobs, calendar, team',technician:'Technician panel',technicianHint:'Assignments and reports',customer:'Customer portal',customerHint:'Services and requests'}
};
export function DemoNavigation({tenant}:{tenant?:string}) {
 const t=copy[useLocale()];
 const safe=tenant && /^[a-z0-9][a-z0-9-]{0,62}$/.test(tenant);
 const base=safe?'/unternehmen/'+encodeURIComponent(tenant!):'';
 const current=location.pathname;
 const items=[
  {href:'/plattform',label:t.platform,hint:t.platformHint,Icon:ShieldCheck,active:current==='/plattform'},
  ...(base?[{href:base+'/betrieb',label:t.company,hint:t.companyHint,Icon:Building2,active:current.startsWith(base+'/betrieb')},
    {href:base+'/technik',label:t.technician,hint:t.technicianHint,Icon:Wrench,active:current.startsWith(base+'/technik')},
    {href:base,label:t.customer,hint:t.customerHint,Icon:UserRound,active:current===base||current===base+'/konto'}]:[])
 ];
 return <nav className="demo-workspaces" aria-label={t.heading}>
  <div className="demo-workspaces-inner"><div className="demo-workspaces-title"><strong>{t.heading}</strong><small>{t.hint}</small></div>
   <div className="demo-workspaces-links">{items.map(({href,label,hint,Icon,active})=><a key={href} href={href} aria-current={active?'page':undefined}>
    <Icon size={20} aria-hidden/><span><strong>{label}</strong><small>{hint}</small></span><ChevronRight size={15} aria-hidden/>
   </a>)}</div>
  </div>
 </nav>;
}
