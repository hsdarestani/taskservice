import { useRef, useState } from 'react';
import { ApiError, send } from './api';
import { SearchableSelect } from './SearchableSelect';
import { useOwnerLocale } from './ownerLocale';
import { useLoad } from './useLoad';

type Hour = { day: number; start: string; end: string };
type Absence = { start: string; end: string; startFold?: string; endFold?: string };
type Schedule = { restrictHours: boolean; hours: Hour[]; absences: Absence[] };
type VersionedSchedule = { revision: number; schedule: Schedule };
const days = ['Montag', 'Dienstag', 'Mittwoch', 'Donnerstag', 'Freitag', 'Samstag', 'Sonntag'];

export function slotAvailabilityLabel(slot: { booked: boolean; unavailable?: 'absence' | 'outside_hours' }) {
  if (slot.unavailable === 'absence') return 'Abwesend';
  if (slot.unavailable === 'outside_hours') return 'Außerhalb der Arbeitszeiten';
  return slot.booked ? 'Bereits eingeplant' : 'Kalender frei';
}

export function WorkingAvailability({ api, token, technician, date, onChanged }: {
  api: string; token: string; technician: boolean; date: string; onChanged: () => void;
}) {
  const {t} = useOwnerLocale();
  const [open, setOpen] = useState(false);
  const [member, setMember] = useState<string>();
  const [reload, setReload] = useState(0);
  const [saved, setSaved] = useState(false);
  const roster = useLoad<{id: string; name: string}[]>(open && !technician ? api + '/technicians' : undefined);
  const endpoint = api + '/dispatch/working-time' + (member ? '/' + encodeURIComponent(member) : '');
  const active = open && (technician || !!member);
  const view = useLoad<VersionedSchedule>(active ? endpoint : undefined, reload);
  return <details className="slot-availability working-availability" onToggle={event => setOpen(event.currentTarget.open)}>
    <summary>{t(technician ? 'Meine Einsatzverfügbarkeit' : 'Arbeitszeiten und Abwesenheiten')}</summary>
    {open && <>
      {!technician && <SearchableSelect label={t('Fachkraft für Verfügbarkeit')} name="availabilityMember" options={roster.data ?? []}
        onSelection={id => {setMember(id); setSaved(false);}}/>}
      {roster.error && <p className="notice" role="alert">{roster.error}</p>}
      {active && !view.data && !view.error && <p role="status">{t('Verfügbarkeit wird geladen …')}</p>}
      {view.error && <>
        <p className="notice" role="alert">{view.error}</p>
        <button type="button" onClick={() => setReload(value => value + 1)}>{t('Erneut laden')}</button>
      </>}
      {view.data && active && <AvailabilitySchedule key={endpoint + '/' + view.data.revision} record={view.data}
        date={date} readOnly={technician} endpoint={endpoint} token={token}
        onReload={() => {setSaved(false); setReload(value => value + 1);}}
        onChange={() => {setSaved(true); setReload(value => value + 1); onChanged();}}/>}
      {saved && <p role="status">{t('Einsatzverfügbarkeit gespeichert.')}</p>}
    </>}
  </details>;
}

function AvailabilitySchedule({ record, date, readOnly, endpoint, token, onReload, onChange }: {
  record: VersionedSchedule; date: string; readOnly: boolean; endpoint: string; token: string;
  onReload: () => void; onChange: () => void;
}) {
  const {t} = useOwnerLocale();
  const [schedule, setSchedule] = useState(record.schedule);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [stale, setStale] = useState(false);
  const key = useRef(crypto.randomUUID());
  const ids = useRef({ hours: schedule.hours.map(() => crypto.randomUUID()), absences: schedule.absences.map(() => crypto.randomUUID()) });
  function edit(next: Schedule) {
    setSchedule(next);
    setError('');
    key.current = crypto.randomUUID();
  }
  function changeHour(index: number, patch: Partial<Hour>) {
    edit({...schedule, hours: schedule.hours.map((row, i) => i === index ? {...row, ...patch} : row)});
  }
  function changeAbsence(index: number, patch: Partial<Absence>) {
    edit({...schedule, absences: schedule.absences.map((row, i) => i === index ? {...row, ...patch} : row)});
  }
  if (readOnly) return <div>
    <p>{t(schedule.restrictHours ? 'Regelmäßige Arbeitszeiten · Berliner Zeit' : 'Keine festen Arbeitszeiten hinterlegt.')}</p>
    {schedule.restrictHours && !schedule.hours.length && <p>{t('Keine Arbeitszeitfenster eingetragen.')}</p>}
    {schedule.restrictHours && <ul>{schedule.hours.map((hour, i) =>
      <li key={ids.current.hours[i]}>{t(days[hour.day - 1])} · {hour.start}–{hour.end}</li>)}</ul>}
    <h3>{t('Abwesenheiten · Berliner Zeit')}</h3>
    {schedule.absences.length ? <ul>{schedule.absences.map((row, i) =>
      <li key={ids.current.absences[i]}>{row.start.replace('T', ' ')}{row.startFold && ' · ' + t(row.startFold === 'earlier' ? 'Erste Stunde' : 'Zweite Stunde')}
        {' – '}{row.end.replace('T', ' ')}{row.endFold && ' · ' + t(row.endFold === 'earlier' ? 'Erste Stunde' : 'Zweite Stunde')}</li>)}</ul>
      : <p>{t('Keine Abwesenheiten eingetragen.')}</p>}
  </div>;
  return <form onSubmit={async event => {
    event.preventDefault();
    if (busy || stale) return;
    setBusy(true); setError('');
    try {
      await send(endpoint, schedule, token, key.current, record.revision);
      onChange();
    } catch (issue) {
      setError((issue as Error).message);
      setStale(issue instanceof ApiError && issue.status === 412);
    } finally {setBusy(false);}
  }}>
    <fieldset disabled={busy || stale}>
      <legend>{t('Regelmäßige Arbeitszeiten · Berliner Zeit')}</legend>
      <label className="working-restriction"><input type="checkbox" checked={schedule.restrictHours}
        onChange={event => edit({...schedule, restrictHours: event.currentTarget.checked})}/>
        {t('Termine auf Arbeitszeiten begrenzen')}</label>
      {schedule.restrictHours && <>
        {!schedule.hours.length && <p>{t('Keine Arbeitszeitfenster eingetragen.')}</p>}
        {schedule.hours.map((row, i) => <fieldset className="working-row" key={ids.current.hours[i]}>
          <legend>{t('Arbeitszeitfenster')} {i + 1}</legend>
          <div className="appointment-slot-fields">
            <label>{t('Wochentag')}<select value={row.day} onChange={event => changeHour(i, {day: Number(event.currentTarget.value)})}>
              {days.map((day, index) => <option value={index + 1} key={day}>{t(day)}</option>)}
            </select></label>
            <label>{t('Beginn')}<input type="time" required value={row.start} onChange={event => changeHour(i, {start: event.currentTarget.value})}/></label>
            <label>{t('Ende')}<input type="time" required value={row.end === '24:00' ? '00:00' : row.end}
              onChange={event => changeHour(i, {end: event.currentTarget.value === '00:00' ? '24:00' : event.currentTarget.value})}/></label>
          </div>
          <button type="button" onClick={() => {
            ids.current.hours.splice(i, 1);
            edit({...schedule, hours: schedule.hours.filter((_, n) => n !== i)});
          }}>{t('Arbeitszeitfenster entfernen')}</button>
        </fieldset>)}
        <button type="button" disabled={schedule.hours.length >= 28} onClick={() => {
          ids.current.hours.push(crypto.randomUUID());
          edit({...schedule, hours: [...schedule.hours, {day: 1, start: '08:00', end: '17:00'}]});
        }}>{t('Arbeitszeitfenster hinzufügen')}</button>
      </>}
    </fieldset>
    <fieldset disabled={busy || stale}>
      <legend>{t('Abwesenheiten · Berliner Zeit')}</legend>
      {!schedule.absences.length && <p>{t('Keine Abwesenheiten eingetragen.')}</p>}
      {schedule.absences.map((row, i) => <fieldset className="working-row" key={ids.current.absences[i]}>
        <legend>{t('Abwesenheit')} {i + 1}</legend>
        <div className="appointment-slot-fields">
          <label>{t('Beginn')}<input type="datetime-local" required value={row.start} onChange={event => changeAbsence(i, {start: event.currentTarget.value})}/></label>
          <label>{t('Ende')}<input type="datetime-local" required value={row.end} onChange={event => changeAbsence(i, {end: event.currentTarget.value})}/></label>
        </div>
        <details><summary>{t('Zeitumstellung')}</summary>
          <div className="appointment-slot-fields">
            {(['startFold', 'endFold'] as const).map(field => <label key={field}>{t(field === 'startFold' ? 'Beginn' : 'Ende')}
              <select value={row[field] ?? ''} onChange={event => changeAbsence(i, {[field]: event.currentTarget.value || undefined})}>
                <option value="">{t('Automatisch')}</option><option value="earlier">{t('Erste Stunde')}</option><option value="later">{t('Zweite Stunde')}</option>
              </select></label>)}
          </div>
        </details>
        <button type="button" onClick={() => {
          ids.current.absences.splice(i, 1);
          edit({...schedule, absences: schedule.absences.filter((_, n) => n !== i)});
        }}>{t('Abwesenheit entfernen')}</button>
      </fieldset>)}
      <button type="button" disabled={schedule.absences.length >= 60} onClick={() => {
        ids.current.absences.push(crypto.randomUUID());
        edit({...schedule, absences: [...schedule.absences, {start: date + 'T09:00', end: date + 'T10:00'}]});
      }}>{t('Abwesenheit hinzufügen')}</button>
    </fieldset>
    {error && <p className="notice" role="alert">{error}</p>}
    {stale && <button type="button" onClick={onReload}>{t('Aktuellen Stand laden')}</button>}
    <button className="primary" type="submit" disabled={busy || stale}>{t('Einsatzverfügbarkeit speichern')}</button>
  </form>;
}
