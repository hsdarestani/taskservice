import { useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { useLocale } from './locale';
import QRCode from 'qrcode';
import { Building2, ChevronRight, ClipboardList, UserRound } from 'lucide-react';
import { ApiError, send } from './api';
import { useLoad } from './useLoad';

type Kind = 'customer' | 'building' | 'asset';
type Passport = { id: string; label: string; reference: string; details: string; revision: number };
type Entry = Passport & { parentId?: string; kind: Kind };
type Page = { current?: Entry; canEdit: boolean; items: Pick<Entry,'id'|'kind'|'label'|'reference'>[]; next?: string };
const words = {
  de: { customer:'Kunde', building:'Gebäude', asset:'Anlage', customers:'Kunden', buildings:'Gebäude', assets:'Anlagen', passport:'Anlagenpass',
    add:'Anlegen', edit:'Bearbeiten', name:'Bezeichnung', reference:'Referenz / Kennzeichen', details:'Beschreibung', save:'Speichern', cancel:'Abbrechen',
    up:'Zur übergeordneten Ebene', search:'Name oder Referenz suchen', empty:'Keine Einträge gefunden.', next:'Weitere Einträge', first:'Erste Seite',
    qr:'QR-Code zum geschützten Anlagenpass', loading:'Einträge werden geladen …', reload:'Neu laden', locale:'Sprache', code:'QR-Code herunterladen' },
  en: { customer:'Customer', building:'Building', asset:'Asset', customers:'Customers', buildings:'Buildings', assets:'Assets', passport:'Equipment passport',
    add:'Create', edit:'Edit', name:'Name', reference:'Reference / identifier', details:'Description', save:'Save', cancel:'Cancel',
    up:'Back to parent', search:'Search by name or reference', empty:'No records found.', next:'More records', first:'First page',
    qr:'QR code for the protected equipment passport', loading:'Loading records …', reload:'Reload', locale:'Language', code:'Download QR code' }
};
const icons = { customer:UserRound, building:Building2, asset:ClipboardList };
const link = (id?: string) => location.pathname + (id ? '?register=' + encodeURIComponent(id) : '') + '#register';

export function AssetPassport({ api, id }: { api: string; id: string }) {
  const lang = useLocale();
  const t = words[lang];
  const passport = useLoad<Passport>(api + '/register/assets/' + encodeURIComponent(id) + '/passport');
  const asset = passport.data;
  return <section className="panel asset-register" lang={lang}>
    <h1>{t.passport}</h1>
    {passport.error && <p className="notice" role="alert">{passport.error}</p>}
    {!asset && !passport.error && <p role="status">{t.loading}</p>}
    {asset && <div className="register-detail"><div>
      <h2>{asset.label}</h2>
      {asset.reference && <p>{t.reference} · {asset.reference}</p>}
      {asset.details && <p className="register-notes">{asset.details}</p>}
    </div></div>}
  </section>;
}

export function AssetRegister({ api, base, token }: { api: string; base: string; token: string }) {
  const lang = useLocale();
  const t = words[lang];
  const id = new URLSearchParams(location.search).get('register') ?? '';
  const [query, setQuery] = useState('');
  const [cursor, setCursor] = useState('');
  const [refresh, setRefresh] = useState(0);
  const params = new URLSearchParams();
  if (id) params.set('parent',id);
  if (query.trim()) params.set('q',query.trim());
  if (cursor) params.set('cursor',cursor);
  const page = useLoad<Page>(api + '/register?' + params, refresh);
  const current = page.data?.current;
  const child = !id ? 'customer' : current?.kind === 'customer' ? 'building' : current?.kind === 'building' ? 'asset' : undefined;
  const [editing, setEditing] = useState<'add'|'edit'>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const retry = useRef({ fingerprint:'', key:crypto.randomUUID() });
  const [qr, setQr] = useState('');
  useEffect(() => {
    let active = true; setQr('');
    if (current?.kind === 'asset') QRCode.toDataURL(new URL(base + '/anlagen/' + current.id, location.origin).href, {width:256, margin:4})
      .then(src => { if (active) setQr(src); }).catch(() => { if (active) setError(t.qr); });
    return () => {active=false;};
  }, [base,current?.id,current?.kind,t.qr]);
  async function save(e: FormEvent<HTMLFormElement>) {
    e.preventDefault(); if (busy) return;
    const form = new FormData(e.currentTarget);
    const body = { id:editing === 'edit' ? id : null, parentId:editing === 'edit' ? current?.parentId : id || null,
      kind:editing === 'edit' ? current?.kind : child, label:form.get('label'), reference:form.get('reference'), details:form.get('details') };
    const rev = editing === 'edit' ? current?.revision : 0;
    const fingerprint = JSON.stringify([body,rev]);
    if (retry.current.fingerprint !== fingerprint) retry.current = {fingerprint,key:crypto.randomUUID()};
    setBusy(true); setError('');
    try {
      const result = await send<{id:string}>(api + '/register', body, token, retry.current.key, rev);
      if (editing === 'add') location.assign(link(result.id));
      else {setEditing(undefined); setRefresh(v => v+1);}
    } catch (e) {
      setError((e as Error).message);
      if (e instanceof ApiError && e.status === 412) {setEditing(undefined); setRefresh(v => v+1);}
    } finally {setBusy(false);}
  }
  return <section className="panel asset-register" lang={lang}>
    <div className="register-toolbar">{id && page.data && <a href={link(current?.parentId)}>{t.up}</a>}
</div>
    {page.error && <p role="alert">{page.error} <button onClick={() => setRefresh(v => v+1)}>{t.reload}</button></p>}
    {error && <p className="notice" role="alert">{error}</p>}
    {!page.data && !page.error && <p role="status">{t.loading}</p>}
    {current && <div className="register-detail"><div><small>{current.kind === 'asset' ? t.passport : t[current.kind]}</small>
      <h2>{current.label}</h2>{current.reference && <p>{t.reference} · {current.reference}</p>}
      <p className="register-notes">{current.details}</p>
      {page.data?.canEdit && !editing && <button onClick={() => {setEditing('edit'); setError('');}}>{t.edit}</button>}</div>
      {qr && <a download={current.id + '.png'} href={qr}><img width={132} height={132} src={qr} alt={t.qr}/><span>{t.code}</span></a>}</div>}
    {child && page.data && !editing && <><div className="section-line"><h2>{child === 'customer' ? t.customers : child === 'building' ? t.buildings : t.assets}</h2>
      {page.data.canEdit && <button className="primary" onClick={() => {setEditing('add'); setError('');}}>{t.add}</button>}</div></>}
    {child && !editing && <label>{t.search}<input type="search" maxLength={100} value={query} onChange={e => {setQuery(e.target.value); setCursor('');}}/></label>}
    {page.data && child && !editing && <>{!page.data.items.length && <p>{t.empty}</p>}
      <ul className="register-list">{page.data.items.map(row => {const Icon = icons[row.kind]; return <li key={row.id}>
        <a href={link(row.id)}><Icon size={20}/><span><strong>{row.label}</strong><small>{row.reference}</small></span><ChevronRight size={16}/></a></li>;})}</ul>
      {page.data.next && <button onClick={() => setCursor(page.data!.next!)}>{t.next}</button>}
      {cursor && <button onClick={() => setCursor('')}>{t.first}</button>}</>}
    {editing && page.data?.canEdit && <form onSubmit={save}><h3>{t[editing === 'edit' ? current!.kind : child!]}</h3>
      <label>{t.name}<input name="label" required maxLength={160} defaultValue={editing === 'edit' ? current?.label : ''}/></label>
      <label>{t.reference}<input name="reference" maxLength={120} defaultValue={editing === 'edit' ? current?.reference : ''}/></label>
      <label>{t.details}<textarea name="details" rows={4} maxLength={1600} defaultValue={editing === 'edit' ? current?.details : ''}/></label>
      <footer><button type="button" disabled={busy} onClick={() => setEditing(undefined)}>{t.cancel}</button><button className="primary" disabled={busy}>{t.save}</button></footer></form>}
  </section>;
}
