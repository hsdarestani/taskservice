import { useState } from 'react';
import { send, type RequestRow } from './api';
import { useLocale } from './locale';
import { SearchableSelect } from './SearchableSelect';
import { useLoad } from './useLoad';

type Connection = { id: string; mappingEnabled: boolean };
type Mapping = { externalId: string; requestId: string; revision: number; active: boolean;
  latestReceipt?: { eventType: string; revision: number; receivedAt: string } };
const uuid = '[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}';

export function IntegrationMappings({api, token, requestPath}: {api: string; token: string; requestPath: string}) {
  const en = useLocale() === 'en';
  const tr = (de: string, english: string) => en ? english : de;
  const [refresh, reload] = useState(0);
  const [selection, choose] = useState('');
  const connections = useLoad<Connection[]>(api + '/integrations/connections', refresh);
  const selected = connections.data?.find(row => row.id === selection);
  return <section className="panel" aria-labelledby="mapping-title">
    <div className="section-line"><h2 id="mapping-title">{tr('Externe Vorgangszuordnungen', 'External request mappings')}</h2>
      <button type="button" className="text-button" onClick={() => reload(x => x + 1)}>{tr('Aktualisieren', 'Refresh')}</button></div>
    <p>{tr('Vergleichen Sie signierte Ereignisse mit internen Vorgängen. Zuordnungen ändern keine Vorgangsdaten.', 'Compare signed events with internal requests. Mappings never change request data.')}</p>
    {connections.error && <p role="alert" className="notice">{connections.error}</p>}
    {!connections.data && !connections.error && <p role="status">{tr('Verbindungen werden geladen …', 'Loading connections…')}</p>}
    {connections.data?.length === 0 && <p className="muted">{tr('Keine Integrationsverbindung für dieses Unternehmen konfiguriert.', 'No integration connection is configured for this company.')}</p>}
    {!!connections.data?.length && <label>{tr('Verbindung', 'Connection')}<select value={selected?.id ?? ''} onChange={event => choose(event.target.value)}>
      <option value="">{tr('Bitte auswählen', 'Choose an option')}</option>
      {connections.data.map(row => <option key={row.id} value={row.id}>{row.id}</option>)}
    </select></label>}
    {selected && <MappingList key={selected.id} api={api} token={token} connection={selected} requestPath={requestPath} outerRevision={refresh}/>}
  </section>;
}

function MappingList({api, token, connection, requestPath, outerRevision}: {api: string; token: string; connection: Connection; requestPath: string; outerRevision: number}) {
  const en = useLocale() === 'en';
  const tr = (de: string, english: string) => en ? english : de;
  const [cursor, setCursor] = useState('');
  const [revision, refresh] = useState(0);
  const [query, setQuery] = useState('');
  const [search, setSearch] = useState('');
  const [external, setExternal] = useState('');
  const [requestId, setRequestId] = useState<string>();
  const [busy, setBusy] = useState(false);
  const [feedback, setFeedback] = useState('');
  const [error, setError] = useState('');
  const endpoint = `${api}/integrations/connections/${connection.id}/mappings`;
  const list = useLoad<{enabled: boolean; nextCursor?: string; items: Mapping[]}>(endpoint + (cursor ? '?cursor=' + encodeURIComponent(cursor) : ''), revision + outerRevision);
  const editable = connection.mappingEnabled && list.data?.enabled === true;
  const requests = useLoad<{items: RequestRow[]}>(editable ? `${api}/requests?view=staff${query ? '&q=' + encodeURIComponent(query) : ''}` : undefined);
  const date = new Intl.DateTimeFormat(en ? 'en-GB' : 'de-DE', {dateStyle:'medium',timeStyle:'short',timeZone:'Europe/Berlin'});

  async function change(id: string, action: 'bind' | 'retire', version: number, local?: string) {
    if (busy || !editable || !window.confirm(action === 'bind' ? tr('Diese Zuordnung speichern?', 'Save this mapping?') : tr('Diese Zuordnung dauerhaft stilllegen?', 'Retire this mapping permanently?'))) return;
    setBusy(true); setFeedback(''); setError('');
    try {
      await send(`${endpoint}/${id}/commands`, {action, requestId: local ?? null}, token, crypto.randomUUID(), version);
      setFeedback(action === 'bind' ? tr('Zuordnung gespeichert.', 'Mapping saved.') : tr('Zuordnung stillgelegt.', 'Mapping retired.'));
      setExternal(''); setRequestId(undefined); setCursor(''); refresh(x => x + 1);
    } catch (cause) { setError((cause as Error).message); }
    finally { setBusy(false); }
  }

  return <>
    {!editable && list.data && <p className="muted">{tr('Zuordnungen sind in dieser Umgebung schreibgeschützt.', 'Mappings are read-only in this environment.')}</p>}
    {(error || list.error) && <p role="alert" className="notice">{error || list.error}</p>}
    {feedback && <p role="status">{feedback}</p>}
    {!list.data && !list.error && <p role="status">{tr('Zuordnungen werden geladen …', 'Loading mappings…')}</p>}
    {list.data?.items.length === 0 && <p>{tr('Keine Zuordnungen vorhanden.', 'No mappings yet.')}</p>}
    {!!list.data?.items.length && <ul className="rows mail-recovery-list">{list.data.items.map(row => <li key={row.externalId}>
      <div style={{minWidth:0, overflowWrap:'anywhere'}}><strong>{row.active ? tr('Aktiv', 'Active') : tr('Stillgelegt', 'Retired')}</strong>
        <small>{tr('Externe ID', 'External ID')}: {row.externalId}</small>
        <small><a href={`${requestPath}/${row.requestId}`}>{tr('Vorgang öffnen', 'Open request')}</a></small>
        <small>{row.latestReceipt ? `${row.latestReceipt.eventType} · ${tr('Revision', 'Revision')} ${row.latestReceipt.revision} · ${date.format(new Date(row.latestReceipt.receivedAt))}` : tr('Noch kein signiertes Ereignis', 'No signed event yet')}</small></div>
      {editable && row.active && <button type="button" disabled={busy} onClick={() => void change(row.externalId, 'retire', row.revision)}>{tr('Stilllegen', 'Retire')}</button>}
    </li>)}</ul>}
    {list.data?.nextCursor && <button type="button" onClick={() => setCursor(list.data!.nextCursor!)}>{tr('Weitere Zuordnungen', 'More mappings')}</button>}
    {cursor && <button type="button" onClick={() => setCursor('')}>{tr('Zur ersten Seite', 'First page')}</button>}
    {editable && <>
      <h3>{tr('Neue Zuordnung', 'New mapping')}</h3>
      <form className="actions" onSubmit={event => {event.preventDefault(); if (query !== search.trim()) {setRequestId(undefined); setQuery(search.trim());}}}>
        <label>{tr('Vorgänge suchen', 'Search requests')}<input value={search} onChange={event => setSearch(event.target.value)}/></label>
        <button type="submit">{tr('Suchen', 'Search')}</button>
      </form>
      {requests.error && <p role="alert" className="notice">{requests.error}</p>}
      <form onSubmit={event => {event.preventDefault(); if (requestId) void change(external.trim(), 'bind', 0, requestId);}}>
        <label>{tr('Externe ID (UUID)', 'External ID (UUID)')}<input required pattern={uuid} value={external} onChange={event => setExternal(event.target.value)} autoComplete="off"/></label>
        <SearchableSelect key={`${query}-${revision}`} label={tr('Interner Vorgang', 'Internal request')} name="request" required options={(requests.data?.items ?? []).map(row => ({id:row.id,name:row.title}))} onSelection={setRequestId}/>
        <button type="submit" disabled={busy || !requestId}>{tr('Zuordnung speichern', 'Save mapping')}</button>
      </form>
    </>}
  </>;
}
