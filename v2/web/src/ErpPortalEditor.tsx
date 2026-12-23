import { useState } from 'react';
import { ArrowDown, ArrowUp, Plus } from 'lucide-react';
import { send } from './api';
import { CompanyLogoEditor } from './CompanyLogoEditor';
import { useOwnerLocale } from './ownerLocale';
import { useLoad } from './useLoad';

type Topic = { id?: string; label: string; english?: string; active: boolean };
export type PortalAppearance = {
  name?: string; accent?: string; heading?: string; introduction?: string;
  englishHeading?: string; englishIntroduction?: string;
};
type Settings = {
  revision: number; name: string; accent: string; logoId?: string; logoVersion?: number;
  appearance: PortalAppearance & { topics: Topic[] };
};

export function erpLogoUrl(slug: string, id: string) {
  return '/api/v1/tenants/' + encodeURIComponent(slug) + '/brand/erp-logo/' + encodeURIComponent(id);
}

export function ErpPortalEditor({ api, token, slug }: { api: string; token: string; slug: string }) {
  const { locale } = useOwnerLocale();
  const en = locale === 'en';
  const [revision, setRevision] = useState(0);
  const [notice, setNotice] = useState('');
  const endpoint = api + '/erp-portal';
  const { data, error } = useLoad<Settings>(endpoint, revision);
  const saved = (message: string) => {
    setNotice(message);
    setRevision(value => value + 1);
  };
  return <>
    {notice && <p role="status">{notice}</p>}
    {error && <p role="alert" className="notice">{error}</p>}
    {!data && !error && <p role="status">{en ? 'Loading portal settings …' : 'Portaleinstellungen werden geladen …'}</p>}
    {data && <PortalForm key={data.revision} api={endpoint} token={token} slug={slug} data={data} saved={saved}/>}
  </>;
}

function PortalForm({ api, token, slug, data, saved }: {
  api: string; token: string; slug: string; data: Settings; saved: (message: string) => void;
}) {
  const { t, locale } = useOwnerLocale();
  const tr = (de: string, en: string) => locale === 'en' ? en : de;
  const [appearance, setAppearance] = useState(data.appearance);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const topics = appearance.topics;
  function changeTopic(index: number, patch: Partial<Topic>) {
    setAppearance(previous => ({ ...previous, topics: previous.topics.map((topic, i) => i === index ? {...topic, ...patch} : topic) }));
  }
  function moveTopic(index: number, direction: -1 | 1) {
    const ordered = [...topics];
    [ordered[index], ordered[index + direction]] = [ordered[index + direction], ordered[index]];
    setAppearance({ ...appearance, topics: ordered });
  }
  const texts = [
    { key: 'name', label: tr('Anzeigename', 'Display name'), max: 120, placeholder: data.name },
    { key: 'heading', label: tr('Überschrift auf Deutsch', 'Heading in German'), max: 120 },
    { key: 'introduction', label: tr('Einleitung auf Deutsch', 'Introduction in German'), max: 400 },
    { key: 'englishHeading', label: tr('Überschrift auf Englisch', 'Heading in English'), max: 120 },
    { key: 'englishIntroduction', label: tr('Einleitung auf Englisch', 'Introduction in English'), max: 400 },
  ] as const;
  return <section className="panel erp-portal-editor" aria-labelledby="erp-appearance-title">
    <h2 id="erp-appearance-title">{tr('Erscheinungsbild', 'Appearance')}</h2>
    <CompanyLogoEditor slug={slug} name={appearance.name || data.name} revision={data.revision}
      version={data.logoVersion} customSource={data.logoId ? erpLogoUrl(slug, data.logoId) : undefined}
      endpoint={api + '/logo'} suspended={false} token={token} onSaved={saved}/>
    <form onSubmit={async event => {
      event.preventDefault();
      setBusy(true);
      setError('');
      try {
        await send(api, appearance, token, undefined, data.revision);
        saved(tr('Portaleinstellungen gespeichert.', 'Portal settings saved.'));
      } catch (reason) {
        setError((reason as Error).message);
      } finally {
        setBusy(false);
      }
    }}>
      <div className="erp-portal-fields">
        {texts.map(field => <label key={field.key}>{field.label}
          {field.max === 400 ? <textarea maxLength={field.max} value={appearance[field.key] || ''}
            onChange={event => setAppearance({ ...appearance, [field.key]: event.currentTarget.value })}/>
            : <input maxLength={field.max} placeholder={'placeholder' in field ? field.placeholder : undefined}
              value={appearance[field.key] || ''} onChange={event => setAppearance({ ...appearance, [field.key]: event.currentTarget.value })}/>}
        </label>)}
        <label>{tr('Akzentfarbe', 'Accent color')}
          <input type="color" value={appearance.accent || data.accent}
            onChange={event => setAppearance({ ...appearance, accent: event.currentTarget.value })}/>
        </label>
      </div>
      <h2>{tr('Anfragekategorien', 'Request categories')}</h2>
      <p className="muted">{tr('Inaktive Kategorien bleiben bei früheren Anfragen sichtbar.',
        'Inactive categories remain visible on earlier requests.')}</p>
      <ol className="erp-topic-list">
        {topics.map((topic, index) => <li key={index}>
          <div className="erp-portal-fields">
            <label>{tr('Kategorie auf Deutsch', 'Category in German')}
              <input required maxLength={80} value={topic.label} onChange={event => changeTopic(index, {label: event.currentTarget.value})}/>
            </label>
            <label>{tr('Kategorie auf Englisch', 'Category in English')}
              <input maxLength={80} value={topic.english || ''} onChange={event => changeTopic(index, {english: event.currentTarget.value})}/>
            </label>
          </div>
          <div className="erp-topic-actions">
            <label><input type="checkbox" checked={topic.active}
              onChange={event => changeTopic(index, {active: event.currentTarget.checked})}/> {tr('Aktiv', 'Active')}</label>
            <button type="button" disabled={index === 0} aria-label={tr('Nach oben', 'Move up')} onClick={() => moveTopic(index, -1)}><ArrowUp size={16} aria-hidden/></button>
            <button type="button" disabled={index === topics.length - 1} aria-label={tr('Nach unten', 'Move down')} onClick={() => moveTopic(index, 1)}><ArrowDown size={16} aria-hidden/></button>
            {!topic.id && <button type="button" onClick={() => setAppearance({ ...appearance, topics: topics.filter((_, i) => i !== index) })}>{t('Entfernen')}</button>}
          </div>
        </li>)}
      </ol>
      <div className="erp-topic-actions">
        <button type="button" disabled={topics.length >= 32} onClick={() => setAppearance({ ...appearance, topics: [...topics, {label: '', active: true}] })}>
          <Plus size={16} aria-hidden/> {tr('Kategorie hinzufügen', 'Add category')}
        </button>
        <button type="submit" className="primary" disabled={busy}>{t('Speichern')}</button>
      </div>
      {error && <p role="alert" className="notice">{error}</p>}
    </form>
  </section>;
}
