import { useOwnerLocale } from './ownerLocale';
import { useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { MailPlus, ShieldCheck } from 'lucide-react';
import { send } from './api';
import type { Session } from './api';
import { useLoad } from './useLoad';

const roleNames: Record<string, string> = { admin: 'Unternehmensverwaltung', dispatcher: 'Disposition', technician: 'Technik' };
const rights: Record<string, string> = {
  'report.create': 'Arbeitsbericht erstellen', 'report.approve': 'Arbeitsbericht prüfen',
  'report.publish': 'Arbeitsbericht veröffentlichen', 'invoice.upload': 'Rechnung hochladen',
  'invoice.read': 'Rechnung lesen', 'invoice.approve': 'Rechnung prüfen', 'invoice.publish': 'Rechnung veröffentlichen',
};

type Member = { id: string; name: string; role: string; active: boolean; revision: number; permissions: string[]; allowedPermissions: string[] };
type Invite = { id: string; name: string; role: string; email: string; expiresAt: string };

export function Team({ api, session }: { api: string; session: Session }) {
  const {t} = useOwnerLocale();
  const [revision, refresh] = useState(0);
  const [cursor, setCursor] = useState<string>();
  const endpoint = api + '/team';
  const team = useLoad<{ members: Member[]; invitations: Invite[]; nextCursor?: string }>(
    endpoint + (cursor ? '?cursor=' + encodeURIComponent(cursor) : ''), revision);
  const [notice, setNotice] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const inviteKey = useRef(crypto.randomUUID());

  async function invite(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = event.currentTarget;
    setBusy(true); setError(''); setNotice('');
    try {
      await send(endpoint + '/invitations', Object.fromEntries(new FormData(form)), session.csrfToken, inviteKey.current);
      form.reset();
      inviteKey.current = crypto.randomUUID();
      setNotice(t("Einladung zur Zustellung vorgemerkt."));
      refresh(x => x + 1);
    } catch (cause) { setError((cause as Error).message); }
    finally { setBusy(false); }
  }
  async function revoke(id: string) {
    setBusy(true); setError(''); setNotice('');
    try {
      await send(endpoint + '/invitations/' + id + '/revoke', {}, session.csrfToken);
      setNotice(t("Einladung widerrufen."));
      refresh(x => x + 1);
    } catch (cause) { setError((cause as Error).message); }
    finally { setBusy(false); }
  }

  return <section id="team" className="panel team-panel">
    <div className="section-line"><h2>{t("Team und Berechtigungen")}</h2></div>
    {error || team.error ? <p className="notice" role="alert">{error || team.error}</p> : null}
    {notice && <p role="status">{notice}</p>}
    {!team.data && !team.error && <p role="status">{t("Team wird geladen …")}</p>}
    {!!team.data && <div className="team-grid">
      <div><h3>{t("Mitglieder")}</h3><div className="report-history">
        {team.data.members.map(member => <MemberEditor key={member.id + ':' + member.revision} member={member}
          endpoint={endpoint} session={session} onSave={() => refresh(x => x + 1)}/>)}
      </div>
      {team.data.nextCursor && <button onClick={() => setCursor(team.data!.nextCursor)}>{t("Weitere Mitglieder")}</button>}
      {cursor && <button onClick={() => setCursor(undefined)}>{t("Zur ersten Seite")}</button>}
      </div>
      <div>
        <h3><MailPlus size={19} aria-hidden/> {t("Mitarbeitende einladen")}</h3>
        <form onSubmit={invite} onInput={() => {inviteKey.current = crypto.randomUUID();}}>
          <label>{t("Name")}<input name="name" required maxLength={120}/></label>
          <label>{t("Geschäftliche E-Mail-Adresse")}<input type="email" name="email" required maxLength={254}/></label>
          <label>{t("Rolle")}<select name="role" defaultValue="technician"><option value="technician">{t("Technik")}</option>
            <option value="dispatcher">{t("Disposition")}</option></select></label>
          <button className="primary" type="submit" disabled={busy}>{t("Einladung erstellen")}</button>
        </form>
        {team.data.invitations.length > 0 && <><h3>{t("Offene Einladungen")}</h3><ul className="rows">
          {team.data.invitations.map(x => <li key={x.id}><span><strong>{x.name}</strong><small>{x.email} · {t(roleNames[x.role])}</small></span>
            <button type="button" className="text-button" disabled={busy} onClick={() => void revoke(x.id)}>{t("Widerrufen")}</button></li>)}
        </ul></>}
      </div>
    </div>}
  </section>;
}

function MemberEditor({ member, endpoint, session, onSave }: { member: Member; endpoint: string; session: Session; onSave: () => void }) {
  const {t} = useOwnerLocale();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const key = useRef(crypto.randomUUID());
  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault(); setError(''); setBusy(true);
    const form = new FormData(event.currentTarget);
    try {
      await send(endpoint + '/members/' + member.id + '/commands', {
        active: member.role === 'admin' || form.has('active'),
        permissions: form.getAll('permission').map(String)
      }, session.csrfToken, key.current, member.revision);
      onSave();
    } catch (cause) { setError((cause as Error).message); }
    finally { setBusy(false); }
  }
  return <details><summary>{member.name} · {t(roleNames[member.role])}{member.active ? '' : ' · '+t('Gesperrt')}</summary>
    <form onSubmit={save} onInput={() => {key.current = crypto.randomUUID();}}>
      {member.role !== 'admin' && <label className="choice-line"><input type="checkbox" name="active" defaultChecked={member.active}/> {t("Mitgliedschaft aktiv")}</label>}
      <fieldset className="role-permissions"><legend>{t("Freigaben")}</legend>
        {member.allowedPermissions.map(permission => <label className="choice-line" key={permission}>
          <input type="checkbox" name="permission" value={permission} defaultChecked={member.permissions.includes(permission)}/>
          {t(rights[permission])}
        </label>)}
      </fieldset>
      {error && <p role="alert" className="notice">{error}</p>}
      <button className="primary" disabled={busy}>{t("Berechtigungen speichern")}</button>
    </form>
  </details>;
}

export function InitialAdminSetup({ companyUrl, session, initiallyOpen = false }: {
  companyUrl: string; session: Session; initiallyOpen?: boolean;
}) {
  const {t} = useOwnerLocale();
  const [show, setShow] = useState(initiallyOpen);
  const [revision, setRevision] = useState(0);
  const status = useLoad<{ state: 'active' | 'pending' | 'missing' | 'inactive'; pendingId?: string }>(
    show ? companyUrl + '/setup' : undefined, revision);
  const pendingId = status.data?.pendingId;
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [busy, setBusy] = useState(false);
  const key = useRef(crypto.randomUUID());

  async function sendInvite(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setError(''); setNotice(''); setBusy(true);
    try {
      await send(companyUrl + '/setup', Object.fromEntries(new FormData(event.currentTarget)), session.csrfToken, key.current);
      key.current = crypto.randomUUID();
      setRevision(value => value + 1);
      setNotice(t('Erste Einladung erstellt.'));
    } catch (cause) { setError((cause as Error).message); }
    finally { setBusy(false); }
  }

  async function revoke(id: string) {
    if (!window.confirm(t('Die offene erste Einladung widerrufen?'))) return;
    setError(''); setNotice(''); setBusy(true);
    try {
      await send(companyUrl + '/setup/' + encodeURIComponent(id) + '/revoke', {}, session.csrfToken);
      setRevision(value => value + 1);
      setNotice(t('Erste Einladung widerrufen.'));
    } catch (cause) {
      setError((cause as Error).message);
      setRevision(value => value + 1);
    } finally { setBusy(false); }
  }

  return <div className="initial-admin">
    <button className="text-button" type="button" aria-expanded={show} onClick={() => setShow(!show)}>
      {show ? t("Ersteinrichtung ausblenden") : t("Ersteinrichtung anzeigen")}
    </button>
    {show && <>
      {status.error && <p className="notice" role="alert">{status.error}</p>}
      {!status.data && !status.error && <p role="status">{t("Ersteinrichtung wird geprüft …")}</p>}
      {status.data?.state === 'active' && <p>{t("Eine Unternehmensverwaltung ist aktiv.")}</p>}
      {status.data?.state === 'pending' && <>
        <p>{t("Die erste Einladung wartet auf Annahme.")}</p>
        {pendingId && <button type="button" disabled={busy}
          onClick={() => void revoke(pendingId)}>{t('Erste Einladung widerrufen')}</button>}
      </>}
      {status.data?.state === 'inactive' && <p>{t("Für die Ersteinrichtung muss das Portal aktiv sein.")}</p>}
      {status.data?.state === 'missing' && <form onSubmit={sendInvite} onInput={() => {key.current = crypto.randomUUID();}}>
        <h3>{t("Erste Administration einladen")}</h3>
        <label>{t("Name der Administration")}<input name="name" required maxLength={120}/></label>
        <label>{t("E-Mail-Adresse der Administration")}<input name="email" type="email" required maxLength={254}/></label>
        <button className="primary" disabled={busy}>{t("Erste Einladung erstellen")}</button>
      </form>}
      {error && <p className="notice" role="alert">{error}</p>}
      {notice && <p role="status">{notice}</p>}
    </>}
  </div>;
}

export function AcceptInvitation({ endpoint, base, login, session, id }: {
  endpoint: string; base: string; login: string; session: Session; id: string;
}) {
  const {t} = useOwnerLocale();
  const cacheKey = 'taskservice-invitation:' + base + ':' + id;
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [setup, setSetup] = useState<{key: string; challenge: string}>();
  const [activated, setActivated] = useState('');
  const inviteUrl = endpoint + '/team/invitations/' + encodeURIComponent(id);
  useEffect(() => {
    if (/^#[0-9a-f]{64}$/i.test(location.hash)) {
      sessionStorage.setItem(cacheKey, location.hash.slice(1));
      history.replaceState(null, '', location.pathname);
    }
  }, [cacheKey]);
  async function accept() {
    setError(''); setBusy(true);
    try {
      const member = await send<{ role: string }>(inviteUrl + '/accept',
        { token: sessionStorage.getItem(cacheKey) || '' }, session.csrfToken);
      sessionStorage.removeItem(cacheKey);
      location.replace(base + (member.role === 'technician' ? '/technik' : '/betrieb'));
    } catch (cause) { setError((cause as Error).message); }
    finally { setBusy(false); }
  }
  async function enroll(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = event.currentTarget;
    const token = sessionStorage.getItem(cacheKey) || '';
    setError(''); setBusy(true);
    try {
      if (!setup) {
        setSetup(await send<{key: string; challenge: string}>(inviteUrl + '/enrollment', { token }, session.csrfToken));
      } else {
        const fields = new FormData(form);
        const account = await send<{role: string}>(inviteUrl + '/enrollment', {
          token, challenge: setup.challenge, password: fields.get('password'), code: fields.get('code')
        }, session.csrfToken);
        form.reset();
        sessionStorage.removeItem(cacheKey);
        setSetup(undefined);
        setActivated(base + (account.role === 'technician' ? '/technik' : '/betrieb'));
      }
    } catch (cause) { setError((cause as Error).message); }
    finally { setBusy(false); }
  }
  return <section className="panel"><div className="account-empty"><ShieldCheck aria-hidden/>
    <h1>{t("Einladung zum Arbeitsbereich")}</h1>
    {activated ? <>
      <p role="status">{t("Dein Arbeitskonto ist eingerichtet. Melde dich mit deinem Passwort und einem frischen App-Code an.")}</p>
      <a className="primary" href={'/api/v1/login?mode=workforce&returnTo=' + encodeURIComponent(activated)}>{t("Mit Arbeitskonto anmelden")}</a>
    </> : session.signedIn ? <>
      <p>{t("Melden Sie sich mit dem eingeladenen Konto an und bestätigen Sie die Einladung.")}</p>
      <button className="primary" type="button" onClick={accept} disabled={busy}>{t("Einladung annehmen")}</button>
    </> : <>
      <a className="primary" href={login}>{t("Mit Arbeitskonto anmelden")}</a>
      {session.native && <form className="stack" onSubmit={enroll}>
        {setup && <>
          <p>{t("Füge in deiner Authenticator-App ein zeitbasiertes Konto namens TaskService hinzu und gib diesen Schlüssel manuell ein.")}</p>
          <output aria-label={t("Authenticator-Schlüssel")}><code>{setup.key}</code></output>
          <label>{t("Passwort")}<input name="password" type="password" minLength={12} maxLength={128}
            autoComplete="new-password" required/></label>
          <label>{t("Code aus der Authenticator-App")}<input name="code" inputMode="numeric"
            autoComplete="one-time-code" pattern="[0-9]{6}" maxLength={6} required/></label>
        </>}
        <button type="submit" className="primary" disabled={busy}>{t(setup ? "Einrichtung abschließen" : "Arbeitskonto einrichten")}</button>
        {setup && <button type="button" disabled={busy} onClick={() => {setError(''); setSetup(undefined);}}>
          {t("Einrichtung neu beginnen")}</button>}
      </form>}
    </>}
    {error && <p className="notice" role="alert">{error}</p>}
  </div></section>;
}
