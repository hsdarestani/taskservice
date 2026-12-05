import { useRef, useState } from 'react';
import { CalendarDays } from 'lucide-react';
import { ApiError, send } from './api';
import { useLocale, textFor } from './locale';
import { SlotAvailability } from './SlotAvailability';
import { WorkingAvailability } from './WorkingAvailability';
import { useLoad } from './useLoad';

type Entry = { revision: number; canMove: boolean; id: string; requestId: string; title: string; startsAt: string; endsAt: string; technician: string; arrivalStatus: string };
type Page = { first: string; until: string; items: Entry[]; next?: {after: string; cursor: string} };
const day = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Berlin' });

const arrival: Record<string, string> = { planned: 'Geplant', departed: 'Unterwegs', delayed: 'Verspätet', arrived: 'Vor Ort' };

export function DispatchCalendar({ api, detailBase, technician, csrfToken, todayOnly = false }: {
  csrfToken: string; api: string; detailBase: string; technician: boolean; todayOnly?: boolean;
}) {
  const lang = useLocale();
  const t = (key:string) => textFor(lang,key);
  const stamp = new Intl.DateTimeFormat(lang, { timeZone: 'Europe/Berlin', day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
  const [selectedDate, setDate] = useState(day.format(new Date()));
  const date = todayOnly ? day.format(new Date()) : selectedDate;
  const [view, setView] = useState('day');
  const [cursor, setCursor] = useState('');
  const [reload, setReload] = useState(0);
  const page = useLoad<Page>(date ? api + '/dispatch?' + new URLSearchParams({date, view}) + cursor : undefined, reload);
  const [moving, setMoving] = useState<Entry>();
  const [destination, setDestination] = useState('');
  const [fold, setFold] = useState('');
  const [message, setMessage] = useState('');
  const [saving, setSaving] = useState(false);
  const dragged = useRef<Entry | undefined>(undefined);
  const editor = useRef<HTMLDialogElement>(null);
  const time = (value: string) => new Intl.DateTimeFormat('de-DE', {timeZone:'Europe/Berlin', hour:'2-digit', minute:'2-digit', hourCycle:'h23'}).format(new Date(value));
  function edit(row: Entry, target = day.format(new Date(row.startsAt))) {
    setMoving(row); setDestination(target + 'T' + time(row.startsAt)); setMessage(''); setFold('');
    editor.current?.showModal();
  }
  async function move(event: React.FormEvent) {
    event.preventDefault();
    if (!moving || saving) return;
    setSaving(true); setMessage('');
    try {
      await send(api + '/requests/' + moving.requestId + '/commands',
        { action: 'schedule', moveAppointment: true, startsAtLocal: destination, startsAtFold: fold },
        csrfToken, crypto.randomUUID(), moving.revision);
      editor.current?.close(); setCursor(''); setDate(destination.slice(0,10)); setReload(r => r + 1);
      setMessage(t('Termin verschoben.'));
    } catch (e) {
      if (e instanceof ApiError && e.status === 412) { editor.current?.close(); setReload(r => r + 1); }
      setMessage((e as Error).message);
    } finally { setSaving(false); }
  }
  const days = Array.from({length: 7}, (_, i) => {
    const d = new Date((page.data?.first ?? '2000-01-01') + 'T12:00Z'); d.setUTCDate(d.getUTCDate() + i);
    return d.toISOString().slice(0,10);
  });
  function card(entry: Entry) {
    return <li key={entry.id} draggable={entry.canMove} onDragStart={e => {
      if (!entry.canMove) return;
      dragged.current = entry; e.dataTransfer.effectAllowed = 'move'; e.dataTransfer.setData('text/plain', entry.id);
    }} onDragEnd={() => { dragged.current = undefined; }}>
      <div><time dateTime={entry.startsAt}>{stamp.format(new Date(entry.startsAt))}</time> – <time dateTime={entry.endsAt}>{time(entry.endsAt)}</time></div>
      <a href={detailBase + entry.requestId}>{entry.title}</a>
      <small>{entry.technician} · {t(arrival[entry.arrivalStatus] ?? entry.arrivalStatus)}</small>
      {entry.canMove && <button type="button" onClick={() => edit(entry)}>{t("Verschieben")}</button>}
    </li>;
  }
  return <section className="panel dispatch-calendar">
    <div className="section-line"><h2><CalendarDays size={20} aria-hidden/> {t(todayOnly ? 'Heutige Einsätze' : technician ? 'Meine Termine' : 'Einsatzkalender')}</h2>
      <button onClick={() => setReload(r => r + 1)}>{t("Aktualisieren")}</button></div>
    {!todayOnly && <div className="dispatch-controls">
      <label>{t("Zeitraum")}<select aria-label={t("Zeitraum")} value={view} onChange={e => { setView(e.target.value); setCursor(''); }}>
        <option value="day">{t("Tag")}</option><option value="week">{t("Woche")}</option><option value="month">{t("Monat")}</option>
      </select></label>
      <label>{t("Datum")}<input type="date" min="1900-01-01" max="2100-12-31" value={date}
        onChange={e => { setDate(e.target.value); setCursor(''); }}/></label>
    </div>}
    {date && !todayOnly && <WorkingAvailability api={api} token={csrfToken} technician={technician} date={date}
      onChanged={() => setReload(value => value + 1)}/>}
    {!technician && date && <SlotAvailability key={date} api={api} date={date} refresh={reload}/>}
    {!date && <p>{t("Bitte wählen Sie ein Datum.")}</p>}
    {date && !page.data && !page.error && <p role="status">{t("Termine werden geladen …")}</p>}
    {page.error && <p className="notice" role="alert">{page.error}</p>}
    {page.data && !page.data.items.length && <p>{t("Keine Termine in diesem Zeitraum.")}</p>}
    {view === 'week' && page.data ? <div className="dispatch-week">{days.map((slot, i) =>
      <section key={slot} aria-label={slot} onDragOver={e => { if (dragged.current) e.preventDefault(); }}
        onDrop={e => { e.preventDefault(); if (dragged.current) edit(dragged.current, slot); dragged.current = undefined; }}>
        <h3>{new Intl.DateTimeFormat(lang, {weekday:'short', day:'numeric', month:'short', timeZone:'UTC'}).format(new Date(slot + 'T12:00Z'))}</h3>
        <ul>{page.data!.items.filter(a => {
          const begins = day.format(new Date(a.startsAt));
          return begins === slot || i === 0 && begins < slot;
        }).map(card)}</ul></section>)}</div> : !!page.data?.items.length && <ul>{page.data.items.map(card)}</ul>}
    {!editor.current?.open && message && <p role="status">{message}</p>}
    <dialog className="ws-search-dialog dispatch-move" ref={editor} onCancel={e => { if (saving) e.preventDefault(); }}
      aria-labelledby="move-title" onClose={() => setMoving(undefined)}>
      {moving && <form onSubmit={move}><h2 id="move-title">{t("Termin verschieben")}</h2><strong>{moving.title}</strong>
        <p>{moving.technician} · {Math.round((Date.parse(moving.endsAt) - Date.parse(moving.startsAt)) / 60000)} {t("Minuten")}</p>
        <label>{t("Neuer Beginn (Berliner Zeit)")}<input type="datetime-local" required value={destination} onChange={e => setDestination(e.target.value)}/></label>
        <details><summary>{t("Zeitumstellung")}</summary><label>{t("Doppelte Stunde")}<select value={fold} onChange={e => setFold(e.target.value)}>
          <option value="">{t("Automatisch")}</option><option value="earlier">{t("Erste Stunde")}</option><option value="later">{t("Zweite Stunde")}</option>
        </select></label></details>
        {message && <p role="alert">{message}</p>}
        <footer><button type="button" disabled={saving} onClick={() => {setMessage(''); editor.current?.close();}}>{t("Abbrechen")}</button>
          <button className="primary" disabled={saving}>{t("Termin verschieben")}</button></footer></form>}
    </dialog>
    {page.data?.next && <button onClick={() => setCursor('&' + new URLSearchParams(page.data!.next))}>{t("Weitere Termine")}</button>}
    {cursor && <button onClick={() => setCursor('')}>{t("Zur ersten Seite")}</button>}
  </section>;
}
