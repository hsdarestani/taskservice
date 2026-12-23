import { useSyncExternalStore } from 'react';

export type Locale = 'de' | 'en';
const preference = 'taskservice.language';
const changed = 'taskservice-language-change';
let temporary: Locale | undefined;
export function currentLocale(): Locale {
  if (temporary) return temporary;
  try { return localStorage.getItem(preference) === 'en' ? 'en' : 'de'; }
  catch { return 'de'; }
}
function subscribe(listener: () => void) {
  window.addEventListener('storage', listener);
  window.addEventListener(changed, listener);
  return () => { window.removeEventListener('storage', listener); window.removeEventListener(changed, listener); };
}
export function useLocale() { return useSyncExternalStore(subscribe, currentLocale); }
export function initializeLocale() {
  document.documentElement.lang = currentLocale();
  window.addEventListener('storage', event => {
    if (event.key === preference || event.key === null) {
      temporary = undefined;
      document.documentElement.lang = currentLocale();
    }
  });
}
export function chooseLocale(value: string) {
  const next = value === 'en' ? 'en' : 'de';
  try { localStorage.setItem(preference, next); temporary = undefined; }
  catch { temporary = next; }
  document.documentElement.lang = next;
  window.dispatchEvent(new Event(changed));
}

const english: Record<string,string> = {
  'TaskService konnte nicht geladen werden':'TaskService could not be loaded',
  'TaskService wird geladen …':'Loading TaskService…',
  'Meine Termine':'My appointments',
  'Heutige Einsätze':'Today’s assignments',
  'Einsatzkalender':'Dispatch calendar',
  'Geplant':'Planned',
  'Unterwegs':'En route',
  'Verspätet':'Delayed',
  'Vor Ort':'On site',
  'Termin verschoben.':'Appointment moved.',
  'Aktualisieren':'Refresh',
  'Zeitraum':'View',
  'Tag':'Day',
  'Woche':'Week',
  'Monat':'Month',
  'Datum':'Date',
  'Bitte wählen Sie ein Datum.':'Choose a date.',
  'Termine werden geladen …':'Loading appointments…',
  'Keine Termine in diesem Zeitraum.':'No appointments in this period.',
  'Verschieben':'Move',
  'Termin verschieben':'Move appointment',
  'Neuer Beginn (Berliner Zeit)':'New start (Berlin time)',
  'Zeitumstellung':'Daylight saving time',
  'Doppelte Stunde':'Repeated hour',
  'Automatisch':'Automatic',
  'Erste Stunde':'First occurrence',
  'Zweite Stunde':'Second occurrence',
  'Abbrechen':'Cancel',
  'Weitere Termine':'More appointments',
  'Zur ersten Seite':'First page',
  'Minuten':'minutes',
  'Plattformverwaltung':'Platform management','Servicebetrieb':'Service company','Technik':'Field service',
  'Übersicht':'Overview','Unternehmen':'Companies','Funktionsverwaltung':'Feature management',
  'Änderungsprotokoll':'Change history','Disposition':'Dispatch','Servicevorgänge':'Service requests',
  'Kunden und Anlagen':'Customers and assets','Techniker':'Technicians','Team und Rechte':'Team and permissions',
  'Integrationen':'Integrations','Unternehmenschat':'Company chat','Einsätze':'Jobs','Tagesplan':'Daily schedule',
  'Chat':'Chat','Serviceübersicht':'Service overview','Technikerverzeichnis':'Technician directory',
  'Meine Einsätze':'My jobs','Teamchat':'Team chat','Arbeitsbereiche':'Workspaces','Bereich auswählen':'Choose section',
  'Geschützter Arbeitsbereich':'Protected workspace','Plattformadmin':'Platform administrator','Prüfung':'Review',
  'Administration':'Administration','Abmelden':'Sign out','Arbeitsbereich durchsuchen':'Search workspace','Suchen':'Search',
  'Schließen':'Close','Suchbegriff':'Search term','Suchbegriff eingeben':'Enter a search term',
  'Gib mindestens zwei Zeichen ein.':'Enter at least two characters.','Suche läuft …':'Searching…',
  'Vorgänge':'Requests','Fachkräfte':'Technicians','Kunden- und Anlagenregister':'Customer and asset register',
};
export function textFor(locale: Locale, german: string) { return locale === 'en' ? Object.hasOwn(english,german) ? english[german] : german : german; }
