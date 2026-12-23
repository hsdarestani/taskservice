import { useState } from 'react';
import type { FormEvent } from 'react';
import { useLocale } from './locale';
import { useOwnerLocale } from './ownerLocale';
import { slotAvailabilityLabel } from './WorkingAvailability';
import { useLoad } from './useLoad';

type Roster = {items:{id:string;name:string;booked:boolean;unavailable?: 'absence' | 'outside_hours'}[]; next?:string};
const copy = {
  de:{heading:'Kalenderbelegung prüfen',start:'Von (Berliner Zeit)',end:'Bis (Berliner Zeit)',submit:'Belegung prüfen',booked:'Belegt',free:'Kalender frei',
    none:'Keine aktiven Fachkräfte.',busy:'Belegung wird geprüft …',next:'Weitere Fachkräfte',first:'Erste Seite',dst:'Zeitumstellung',early:'Erste Stunde',late:'Zweite Stunde',auto:'Automatisch'},
  en:{heading:'Check calendar availability',start:'From (Berlin time)',end:'Until (Berlin time)',submit:'Check bookings',booked:'Booked',free:'Calendar clear',
    none:'No active technicians.',busy:'Checking bookings…',next:'More technicians',first:'First page',dst:'Daylight saving time',early:'First occurrence',late:'Second occurrence',auto:'Automatic'}
};
export function SlotAvailability({api, date, refresh}: {api:string;date:string;refresh:number}) {
  const t = copy[useLocale()];
  const {t: label} = useOwnerLocale();
  const [query,setQuery] = useState('');
  const [cursor,setCursor] = useState('');
  const [revision,setRevision] = useState(0);
  const roster = useLoad<Roster>(query ? api + '/dispatch/availability?' + query + (cursor ? '&cursor=' + encodeURIComponent(cursor) : '') : undefined, revision + refresh);
  function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const form = new FormData(e.currentTarget);
    const params = new URLSearchParams();
    for (const key of ['start','end','startFold','endFold']) params.set(key,String(form.get(key) ?? ''));
    setQuery(params.toString()); setCursor(''); setRevision(n => n+1);
  }
  return <details className="slot-availability"><summary>{t.heading}</summary>
    <form onSubmit={submit} onChange={() => {setQuery('');setCursor('');}}>
      <div className="dispatch-controls">{(['start','end'] as const).map((field,i) => <label key={field}>{t[field]}
        <input type="datetime-local" required name={field} defaultValue={date + (i ? 'T10:00' : 'T09:00')}/></label>)}</div>
      <details><summary>{t.dst}</summary><div className="dispatch-controls">
        {(['start','end'] as const).map(field => <label key={field}>{t[field]}<select name={field + 'Fold'}>
          <option value="">{t.auto}</option><option value="earlier">{t.early}</option><option value="later">{t.late}</option>
        </select></label>)}</div></details>
      <button type="submit">{t.submit}</button></form>
    {query && <div aria-live="polite">{roster.error ? <p role="alert">{roster.error}</p> : !roster.data ? <p>{t.busy}</p> : <>
      {!roster.data.items.length && <p>{t.none}</p>}
      <ul className="availability-list">{roster.data.items.map(row => <li key={row.id}><strong>{row.name}</strong>
        <span className={row.booked || row.unavailable ? 'slot-booked' : 'slot-clear'}>{label(slotAvailabilityLabel(row))}</span></li>)}</ul>
      {roster.data.next && <button onClick={() => setCursor(roster.data!.next!)}>{t.next}</button>}
      {cursor && <button onClick={() => setCursor('')}>{t.first}</button>}</>}</div>}
  </details>;
}
