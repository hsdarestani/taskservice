import { useState } from 'react';
import type { FormEvent } from 'react';
import { ApiError, send } from './api';
import { useLocale } from './locale';
import { useLoad } from './useLoad';

type Edition = 'standalone' | 'erp';
type Settings = {
  edition: Edition;
  active: boolean;
  companyRevision: number;
  tenantRevision: number;
  mapping?: { installationReference: string; tenantReference: string };
  features: { key: string; label: string; english: string; enabled: boolean }[];
};

export function CompanyEdition({ path, revision, editor }: {
  path: string; revision?: number; editor?: { csrfToken: string; refresh: () => void };
}) {
  const language = useLocale();
  const en = language === 'en';
  const [updates, setUpdates] = useState(0);
  const settings = useLoad<Settings>(path + '/edition', (revision ?? 0) + updates);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState('');
  const [error, setError] = useState('');
  const selected = settings.data;
  const [draft, setDraft] = useState<{ version: number; edition: Edition }>();
  const edition = draft && draft.version === selected?.companyRevision ? draft.edition : selected?.edition;
  const title = en ? 'Edition and ERP configuration' : 'Edition und ERP-Konfiguration';

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!selected || !editor || !edition) return;
    const form = new FormData(event.currentTarget);
    const installationReference = form.get('installationReference') || undefined;
    const tenantReference = form.get('tenantReference') || undefined;
    setBusy(true);
    setError('');
    setMessage('');
    try {
      await send(path + '/commands', {
        action: 'edition',
        edition: { edition, active: form.has('active'), companyRevision: selected.companyRevision, installationReference, tenantReference },
      }, editor.csrfToken, crypto.randomUUID(), selected.tenantRevision);
      setMessage(en ? 'Configuration saved.' : 'Konfiguration gespeichert.');
      setUpdates(value => value + 1);
      editor.refresh();
    } catch (reason) {
      setError((reason as Error).message);
      if (reason instanceof ApiError && reason.status === 412) setUpdates(value => value + 1);
    } finally { setBusy(false); }
  }

  return <section className={editor ? 'feature-settings' : 'panel'} aria-label={title}>
    <h3>{title}</h3>
    {(error || settings.error) && <p role="alert" className="notice">{error || settings.error}</p>}
    {message && <p role="status">{message}</p>}
    {selected && <>
      <p><strong>{selected.edition === 'erp' ? 'ERP Edition' : 'Standalone Edition'}</strong>
        {' · '}{selected.active ? (en ? 'Company active' : 'Unternehmen aktiv') : (en ? 'Company suspended' : 'Unternehmen gesperrt')}</p>
      {selected.mapping && <dl className="columns">
        <div><dt>{en ? 'ERP installation reference' : 'ERP-Installationsreferenz'}</dt><dd>{selected.mapping.installationReference}</dd></div>
        <div><dt>{en ? 'ERP tenant reference' : 'ERP-Mandantenreferenz'}</dt><dd>{selected.mapping.tenantReference}</dd></div>
      </dl>}
      {editor && <form onSubmit={save} key={selected.companyRevision}>
        <div className="columns">
          <label>{en ? 'Company edition' : 'Unternehmensedition'}
            <select value={edition} onChange={event => setDraft({ version: selected.companyRevision, edition: event.currentTarget.value as Edition })}>
              <option value="standalone">Standalone Edition</option><option value="erp">ERP Edition</option>
            </select>
          </label>
          <label><input type="checkbox" name="active" defaultChecked={selected.active}/>{en ? 'Company active' : 'Unternehmen aktiv'}</label>
        </div>
        {edition === 'erp' && !selected.mapping && <div className="columns">
          <label>{en ? 'ERP installation reference' : 'ERP-Installationsreferenz'}<input name="installationReference" maxLength={160}/></label>
          <label>{en ? 'ERP tenant reference' : 'ERP-Mandantenreferenz'}<input name="tenantReference" maxLength={160}/></label>
        </div>}
        <button type="submit" className="primary" disabled={busy}>{en ? 'Save configuration' : 'Konfiguration speichern'}</button>
      </form>}
      <details open={!editor}>
        <summary>{en ? 'Effective feature policies' : 'Wirksame Funktionsrichtlinien'}</summary>
        <ul className="rows">{selected.features.map(feature => <li key={feature.key}>
          <span>{en ? feature.english : feature.label}</span>
          <strong>{feature.enabled ? (en ? 'Enabled' : 'Aktiv') : (en ? 'Disabled' : 'Inaktiv')}</strong>
        </li>)}</ul>
      </details>
    </>}
  </section>;
}
