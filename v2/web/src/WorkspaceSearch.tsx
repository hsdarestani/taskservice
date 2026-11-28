import { useEffect, useRef, useState } from 'react';
import { ClipboardList, Search, UserRound, X } from 'lucide-react';
import { useLoad } from './useLoad';

type Results = { records: {id:string;label:string;kind:string}[]; requests: { id: string; title: string }[]; technicians: { id: string; name: string }[] };

export function WorkspaceSearch({ api, root }: { api: string; root: string }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const trigger = useRef<HTMLButtonElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const [query, setQuery] = useState('');
  const [term, setTerm] = useState('');
  const [open, setOpen] = useState(false);
  function show() {
    if (!dialog.current?.open) dialog.current?.showModal();
    setOpen(true);
    input.current?.focus();
  }
  useEffect(() => {
    const key = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') { e.preventDefault(); show(); }
    };
    window.addEventListener('keydown', key);
    return () => window.removeEventListener('keydown', key);
  }, []);
  useEffect(() => {
    const timer = window.setTimeout(() => setTerm(query.trim()), 180);
    return () => window.clearTimeout(timer);
  }, [query]);
  const current = open && query.trim().length >= 2 && term === query.trim();
  const result = useLoad<Results>(current ? api + '/search?' + new URLSearchParams({ q: term }) : undefined);
  return <>
    <button type="button" className="ws-search-trigger" ref={trigger} onClick={show} aria-label="Arbeitsbereich durchsuchen">
      <Search size={17} aria-hidden/><span>Suchen</span>
    </button>
    <dialog className="ws-search-dialog" ref={dialog} onKeyDown={e => {
      if (e.key === 'Escape') { e.preventDefault(); dialog.current?.close(); }
    }} aria-labelledby="ws-search-title" onClose={() => {
      setOpen(false); setQuery(''); setTerm(''); trigger.current?.focus();
    }}>
      <header><h2 id="ws-search-title">Arbeitsbereich durchsuchen</h2>
        <button type="button" aria-label="Schließen" onClick={() => dialog.current?.close()}><X size={19}/></button></header>
      <label className="ws-search-field"><Search size={20} aria-hidden/>
        <input ref={input} type="search" aria-label="Suchbegriff" placeholder="Suchbegriff eingeben" maxLength={100}
          value={query} onChange={e => setQuery(e.target.value)}/></label>
      <div className="ws-search-results" aria-live="polite">
        {query.trim().length < 2 ? <p>Gib mindestens zwei Zeichen ein.</p> : !current || !result.data && !result.error
          ? <p>Suche läuft …</p> : result.error ? <p role="alert">{result.error}</p> : result.data && <>
            {result.data.requests.length > 0 && <section><h3>Vorgänge</h3>{result.data.requests.map(r =>
              <a key={r.id} href={root + '/anfragen/' + r.id}><ClipboardList size={18}/>{r.title}</a>)}</section>}
            {result.data.technicians.length > 0 && <section><h3>Fachkräfte</h3>{result.data.technicians.map(t =>
              <a key={t.id} href={root + '?fachkraft=' + encodeURIComponent(t.id) + '#technicians'}><UserRound size={18}/>{t.name}</a>)}</section>}
            {!!result.data.records.length && <section><h3>Kunden und Anlagen</h3>{result.data.records.map(r =>
              <a key={r.id} href={root + '?register=' + encodeURIComponent(r.id) + '#register'}><ClipboardList size={18}/>{r.label}</a>)}</section>}
            {!result.data.records.length && !result.data.requests.length && !result.data.technicians.length && <p>Keine Treffer für „{term}“.</p>}
          </>}
      </div>
    </dialog>
  </>;
}
