import { useRef, useState } from 'react';
import { send } from './api';
import { useOwnerLocale } from './ownerLocale';

export function companyLogoUrl(slug: string, version: number) {
  return '/api/v1/tenants/' + encodeURIComponent(slug) + '/brand/logo/' + version;
}

export function CompanyLogoEditor({ slug, name, revision, version, suspended, token, onSaved, endpoint, customSource }: {
  slug: string; name: string; revision: number; version?: number | null;
  endpoint?: string; customSource?: string; suspended: boolean; token: string; onSaved: (message: string) => void;
}) {
  const { t } = useOwnerLocale();
  const [preview, setPreview] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const pendingFile = useRef<FileReader | undefined>(undefined);
  const source = preview || customSource || (version && !suspended ? companyLogoUrl(slug, version) : '');
  const invalid = t('Wähle ein gültiges PNG-Logo mit höchstens 512 × 512 Pixeln und 128 KiB.');

  function choose(file?: File) {
    setPreview('');
    pendingFile.current?.abort();
    pendingFile.current = undefined;
    setError('');
    if (!file) return;
    if (file.type !== 'image/png' || file.size > 131_072) {
      setError(invalid);
      return;
    }

    const reader = new FileReader();
    pendingFile.current = reader;
    reader.onerror = () => setError(invalid);
    reader.onload = () => setPreview(String(reader.result));
    reader.readAsDataURL(file);
  }

  async function change(action: 'publish' | 'remove') {
    setBusy(true);
    setError('');
    try {
      await send(endpoint ?? '/api/v1/platform/companies/' + encodeURIComponent(slug) + '/logo',
        { action, content: action === 'publish' ? preview.split(',', 2)[1] : null },
        token, crypto.randomUUID(), revision);
      setPreview('');
      onSaved(t(action === 'publish' ? 'Firmenlogo veröffentlicht.' : 'Firmenlogo entfernt.'));
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : invalid);
    } finally {
      setBusy(false);
    }
  }

  return <section className="company-logo-editor" aria-label={t('Firmenlogo')}>
    <label>{t('Firmenlogo')}
      <input type="file" accept="image/png" disabled={busy} onChange={event => {
        choose(event.currentTarget.files?.[0]);
        event.currentTarget.value = '';
      }}/>
    </label>
    {source && <img className="company-logo-preview" src={source} alt={t('Logo von {name}', {name})}
      onError={() => { if (preview) { setError(invalid); setPreview(''); } }}/>}
    <div className="section-line">
      <button type="button" className="primary" disabled={!preview || busy} onClick={() => void change('publish')}>
        {t('Logo veröffentlichen')}
      </button>
      {(version || customSource) && <button type="button" disabled={busy} onClick={() => void change('remove')}>{t('Logo entfernen')}</button>}
    </div>
    {error && <p role="alert" className="notice">{error}</p>}
  </section>;
}
