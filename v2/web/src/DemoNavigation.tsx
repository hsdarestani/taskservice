import { useId, useRef, useState } from 'react';
import { ArrowLeft, ChevronDown } from 'lucide-react';
import { useLocale } from './locale';

export function DemoNavigation({tenant, compact, erp, mailHeld, demoHref}: {
  tenant?: string; compact?: boolean; erp?: boolean; mailHeld?: boolean; demoHref: string;
}) {
  const en = useLocale() === 'en';
  const [open, setOpen] = useState(false);
  const linksId = useId();
  const switcher = useRef<HTMLButtonElement>(null);
  const base = tenant && /^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(tenant) ? '/unternehmen/' + encodeURIComponent(tenant) : '';
  return <aside className="presentation-strip" aria-label={en ? 'Demo' : 'Demoversion'} onKeyDown={event => {
    if (event.key === 'Escape' && open) { setOpen(false); switcher.current?.focus(); }
  }}>
    <div><p><strong>Demo</strong> <span>{en ? 'Fictional data' : 'Fiktive Geschäftsdaten'}</span>
      {mailHeld && <span className="presentation-mail"> · {en ? 'External mail paused' : 'Externer E-Mail-Versand pausiert'}</span>}</p>
      <a href={demoHref}><ArrowLeft size={16} aria-hidden/>{en ? 'Demo overview' : 'Demo-Übersicht'}</a>
      {!compact && base && <button ref={switcher} type="button" aria-expanded={open} aria-controls={linksId} onClick={() => setOpen(value => !value)}>
        {en ? 'Role sign-in' : 'Rollenanmeldung'} <ChevronDown size={16} aria-hidden/>
      </button>}
    </div>
    {!compact && base && <nav hidden={!open} id={linksId} aria-label={en ? 'Demo workspaces' : 'Demo · Arbeitsbereich wählen'}>
      <a href={base + '/betrieb'}>{en ? 'Company' : 'Unternehmensverwaltung'}</a>
      {!erp && <a href={base + '/technik'}>{en ? 'Field service' : 'Technik'}</a>}
      <a href={base + '/konto'}>{en ? 'Customer account' : 'Kundenkonto'}</a>
      <a href="/plattform">{en ? 'Platform' : 'Plattform'}</a>
    </nav>}
  </aside>;
}
