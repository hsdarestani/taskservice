import { useEffect, useId, useRef, useState } from 'react';
import { Check, ChevronDown } from 'lucide-react';
import { useLocale } from './locale';

type Option = { id: string; name: string };
const normalize = (value: string) => value.toLocaleLowerCase('de').replaceAll('ä','ae').replaceAll('ö','oe').replaceAll('ü','ue').replaceAll('ß','ss');

export function SearchableSelect({ label, name, options, required = false, onSelection }: {
  label: string; name: string; options: Option[]; required?: boolean; onSelection?: (id?: string) => void;
}) {
  const en = useLocale() === 'en';
  const listId = useId();
  const input = useRef<HTMLInputElement>(null);
  const [selected, setSelected] = useState<Option>();
  const [text, setText] = useState('');
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(0);
  const selectedId = options.some(option => option.id === selected?.id) ? selected?.id : undefined;
  const matches = options.filter(option => selectedId || normalize(option.name).includes(normalize(text.trim())));
  const invalid = !selectedId && (required || !!text.trim());
  useEffect(() => { input.current?.setCustomValidity(invalid ? (en ? 'Choose an entry from the list.' : 'Bitte wählen Sie einen Eintrag aus der Liste.') : ''); }, [invalid, en]);
  useEffect(() => { setActive(i => Math.max(0, Math.min(i, matches.length - 1))); }, [matches.length]);
  useEffect(() => {
    if (open) document.getElementById(listId + '-' + active)?.scrollIntoView({block:'nearest'});
  }, [active, listId, open]);
  function choose(option: Option) {
    setSelected(option); setText(option.name); setOpen(false);
    onSelection?.(option.id);
  }
  return <div className="ws-picker">
    <label htmlFor={listId + '-input'}>{label}</label>
    <div className="ws-picker-input"><input ref={input} id={listId + '-input'} type="text" role="combobox"
      aria-autocomplete="list" aria-expanded={open} aria-controls={listId}
      aria-activedescendant={open && matches[active] ? listId + '-' + active : undefined}
      value={text} required={required} autoComplete="off" placeholder={en ? "Search or choose" : "Suchen oder auswählen"}
      onFocus={() => {setOpen(true); setActive(0);}} onBlur={() => setOpen(false)}
      onClick={() => setOpen(true)}
      onChange={e => {setText(e.target.value); setSelected(undefined); setActive(0); setOpen(true); onSelection?.();}}
      onKeyDown={e => {
        if (e.key === 'Escape' && open) {e.preventDefault(); e.stopPropagation(); setOpen(false);}
        if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
          e.preventDefault(); setOpen(true); setActive(i => !open ? 0 : Math.max(0, Math.min(matches.length - 1, i + (e.key === 'ArrowDown' ? 1 : -1))));
        }
        if (open && (e.key === 'Home' || e.key === 'End')) { e.preventDefault(); setActive(e.key === 'Home' ? 0 : Math.max(0, matches.length - 1)); }
        if (open && e.key === 'Enter') {e.preventDefault(); if (matches[active]) choose(matches[active]);}
      }}/><ChevronDown size={16} aria-hidden/></div>
    <input type="hidden" name={name} value={selectedId ?? ''}/>
    <ul id={listId} role="listbox" aria-label={label} hidden={!open}>
      {matches.map((option,i) => <li role="option" key={option.id} id={listId + '-' + i}
        aria-selected={option.id === selectedId} data-active={i === active}
        onPointerDown={e => e.preventDefault()} onClick={() => choose(option)}>
        {option.name}{option.id === selectedId && <Check size={16}/>}</li>)}
      {!matches.length && <li role="presentation">{en ? "No results" : "Keine Treffer"}</li>}
    </ul>
  </div>;
}
