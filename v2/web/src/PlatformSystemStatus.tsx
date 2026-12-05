import { useState } from 'react';
import { useOwnerLocale } from './ownerLocale';
import { useLoad } from './useLoad';

const stages: Record<string, string> = {
  configuration: 'Bereitstellungskonfiguration',
  tenant: 'Standardunternehmen',
  identity: 'Anmeldung und Identität',
  scanner: 'Dateiprüfung',
  'scanner-signatures': 'Signaturen der Dateiprüfung',
};

type Snapshot = {
  readiness: 'ready' | 'blocked';
  blockedAt: string | null;
  checkedAt: string;
  enforced: boolean;
  demo: boolean;
  mailHeld: boolean;
  pushHeld: boolean;
};

export function PlatformSystemStatus({ api }: { api: string }) {
  const { t, locale } = useOwnerLocale();
  const [revision, setRevision] = useState(0);
  const { data, error } = useLoad<Snapshot>(api + '/system-status', revision);
  const busy = !data && !error;

  return <section className="panel" aria-labelledby="platform-system-status" aria-busy={busy}>
    <div className="section-line">
      <h2 id="platform-system-status">{t('Systemstatus')}</h2>
      <button type="button" aria-disabled={busy} onClick={() => { if (!busy) setRevision(current => current + 1); }}>
        {t('Status aktualisieren')}
      </button>
    </div>
    {busy && <p role="status">{t('Systemstatus wird geprüft …')}</p>}
    {error && <p className="notice" role="alert">{error}</p>}
    {data && <>
      <p role="status" className={data.readiness === 'blocked' ? 'notice' : undefined}>
        <strong>{t(data.readiness === 'ready' ? 'Bereitschaft geprüft' : 'Bereitschaft blockiert')}</strong>
        {data.blockedAt && <> · {t(stages[data.blockedAt] ?? 'Unbekannte Prüfphase')}</>}
      </p>
      {!data.enforced && <p>{t('Der Bereitschaftscheck ist in dieser Umgebung informativ.')}</p>}
      <p className="muted">{t('Zuletzt geprüft am')} <time dateTime={data.checkedAt}>
        {new Intl.DateTimeFormat(locale === 'en' ? 'en-GB' : 'de-DE', {
          dateStyle: 'medium', timeStyle: 'medium', timeZone: 'Europe/Berlin',
        }).format(new Date(data.checkedAt))}
      </time></p>
      {(data.demo || data.mailHeld || data.pushHeld) && <ul>
        {data.demo && <li>{t('Synthetische Demo')}</li>}
        {data.mailHeld && <li>{t('E-Mail-Versand angehalten')}</li>}
        {data.pushHeld && <li>{t('Push-Versand angehalten')}</li>}
      </ul>}
    </>}
  </section>;
}
