import { useOwnerLocale } from './ownerLocale';
import { useState } from 'react';
import type { FormEvent } from 'react';
import { CheckCircle2, ClipboardCheck, LockKeyhole, ShieldCheck } from 'lucide-react';
import { get, send } from './api';
import type { Company, Session } from './api';
import { useLoad } from './useLoad';

const unavailable = 'Diese Funktion ist in der Demoversion noch nicht verfügbar.';

export function NativeLogin({ session }: { session: Session }) {
  const {t, locale} = useOwnerLocale();
  const en = locale === 'en';
  const query = new URLSearchParams(location.search);
  const workforce = query.get('mode') === 'workforce';
  const requested = query.get('returnTo') || '/';
  const safePath = /^\/(?:[a-zA-Z0-9-]+\/?)*$/.test(requested) ? requested : '/';
  const fromPlatform = workforce && query.get('von') === 'plattform' && /^\/unternehmen\/[a-z0-9-]+\/(betrieb|technik)$/.test(safePath);
  const destination = safePath + (fromPlatform ? '?von=plattform' : '');
  const platformAccess = workforce && ['/plattform', '/demo'].includes(safePath);
  const tenantSlug = !workforce && destination.split('/')[1] === 'unternehmen' ? destination.split('/')[2] : undefined;
  const tenant = useLoad<Company>(tenantSlug ? '/api/v1/tenants/' + encodeURIComponent(tenantSlug) : undefined);
  const allowRegistration = !tenantSlug || tenant.data?.edition === 'standalone';
  const [mode, setMode] = useState<'login' | 'register' | 'recovery' | 'magic' | 'consume' | 'setup'>(
    workforce && query.get('setup') === '1' ? 'setup' : !workforce && session.customerLinks && query.has('link') ? 'consume' : 'login');
  const [link] = useState(() => location.hash.slice(1).split('.'));
  const isRecovery = query.get('link') === 'recovery';
  const [setupKey, setSetupKey] = useState('');
  const [notice, setNotice] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = event.currentTarget;
    const values = new FormData(form);
    setBusy(true);
    setError('');
    setNotice('');
    try {
      const fields = { email: values.get('email'), password: values.get('password'),
        workforce, code: values.get('code') || null };
      if (mode === 'magic' || mode === 'recovery') {
        await send(`/api/v1/auth/customer-links/${mode}`, {email: fields.email}, session.csrfToken);
        setNotice(en ? 'If this address is authorized, you will receive a link.' : 'Wenn die Adresse für diesen Zugang freigeschaltet ist, erhältst du einen Link.');
      } else if (mode === 'consume') {
        await send(`/api/v1/auth/customer-links/${isRecovery ? 'recovery' : 'magic'}/consume`,
          {id: link[0], token: link[1], password: fields.password}, session.csrfToken);
        history.replaceState(null, '', '/anmelden');
        if (isRecovery) { setMode('login'); setNotice(en ? 'Password changed. Sign in with your new password.' : 'Passwort geändert. Melde dich mit deinem neuen Passwort an.'); }
        else location.assign(destination);
      } else if (mode === 'setup') {
        const setup = await send<{key: string}>('/api/v1/auth/platform-setup', {
          email: fields.email, password: fields.password,
          code: setupKey ? fields.code : null, newPassword: setupKey ? values.get('newPassword') : null
        }, session.csrfToken);
        if (setupKey) {
          form.reset();
          setSetupKey('');
          setMode('login');
          history.replaceState(null, '', '/anmelden?mode=workforce&returnTo=' + encodeURIComponent(safePath));
          setNotice(t("Einrichtung abgeschlossen. Melde dich mit deinem neuen Passwort und einem frischen App-Code an."));
        } else {
          setSetupKey(setup.key);
        }
      } else if (mode === 'register') {
        await send('/api/v1/auth/register', fields, session.csrfToken);
        form.reset();
        setMode('login');
        setNotice(t("Wenn das Konto neu ist, kannst du dich jetzt mit deinem Passwort anmelden."));
      } else {
        await send('/api/v1/auth/login', fields, session.csrfToken);
        if (safePath.startsWith('/unternehmen/')) {
          const key = workforce ? 'ts-demo-workforce' : 'ts-demo-customer';
          if (sessionStorage.getItem(key) === safePath.split('/')[2]) sessionStorage.removeItem(key);
        }
        location.assign(destination);
      }
    } catch (cause) {
      setError((cause as Error).message);
    } finally {
      setBusy(false);
    }
  }

  async function showRecovery() {
    setMode('recovery');
    setError('');
    setNotice('');
    if (!workforce && session.customerLinks) return;
    try {
      const recovery = await get<{ message?: string; url?: string }>('/api/v1/auth/recovery');
      if (recovery.url) location.assign(recovery.url);
      else setNotice(recovery.message || t(unavailable));
    } catch {
      setNotice(t(unavailable));
    }
  }

  return <div className="auth-layout">
    <aside className="auth-benefit" aria-label={t("Über TaskService")}>
      <div className="auth-benefit-mark"><ShieldCheck size={22} aria-hidden/> TaskService One</div>
      <div className="auth-benefit-main">
        <span className="auth-benefit-eyebrow">{t("DEIN SERVICEPORTAL")}</span>
        <h2>{workforce ? t("Dein Team. Ein zentraler Arbeitsbereich.") : t("Deine Anfragen. Alles im Blick.")}</h2>
        <p>{workforce ? t("Serviceeinsätze, Dokumentation und Zusammenarbeit übersichtlich organisiert.") :
          t('Behalte den Überblick über Termine, Nachrichten und den Bearbeitungsstand deiner Anliegen.')}</p>
        <ul>
          <li><CheckCircle2 size={18} aria-hidden/> {t("Klare Aufgaben und Status")}</li>
          <li><ClipboardCheck size={18} aria-hidden/> {t("Alle Vorgänge an einem Ort")}</li>
          <li><LockKeyhole size={18} aria-hidden/> {t("Geschützter persönlicher Zugang")}</li>
        </ul>
      </div>
      <span className="auth-benefit-foot">taskservice. <span>{t("Einfach. Übersichtlich. Direkt.")}</span></span>
    </aside>
    <section className="panel native-login">
      <div className="auth-form-kicker">{platformAccess ? en ? 'PLATFORM' : 'PLATTFORM' : workforce ? t("TEAM-LOGIN") : t("KUNDENZUGANG")}</div>
    <h1>{mode === 'setup' ? t("Plattformzugang einrichten")
      : mode === 'magic' ? 'Anmeldelink anfordern' : mode === 'consume' ? isRecovery ? 'Neues Passwort festlegen' : 'Mit Anmeldelink anmelden'
      : mode === 'recovery' ? t("Passwort vergessen?") : mode === 'register' ? t("Kundenkonto erstellen")
      : platformAccess ? en ? 'Sign in to the platform' : 'Bei TaskService anmelden'
      : workforce ? t("Im Arbeitsbereich anmelden") : t("Im Kundenkonto anmelden")}</h1>
    {platformAccess && mode === 'login' && <p>{en ? 'Use your platform account and an authenticator code.' : 'Verwenden Sie Ihr Plattformkonto und einen aktuellen Code aus Ihrer Authenticator-App.'}</p>}
    {fromPlatform && <p>{en ? 'Use an account authorized for this company workspace.' : 'Verwenden Sie das Unternehmenskonto für diesen Arbeitsbereich.'}</p>}
    {mode === 'register' && <p>{t("Verwende für die Demo eine Testadresse und keine echten Kundendaten.")}</p>}
    {notice && <p role="status">{notice}</p>}
    {error && <p role="alert" className="notice">{error}</p>}
    {(mode === 'magic' || mode === 'recovery' && !workforce && session.customerLinks) && <form className="stack" onSubmit={submit}>
      <label>{t('E-Mail-Adresse')}<input required name="email" type="email" autoComplete="email" maxLength={254}/></label>
      <button className="primary" disabled={busy}>Link anfordern</button>
    </form>}
    {mode === 'consume' && <form className="stack" onSubmit={submit}>
      {isRecovery && <label>{t('Neues Passwort')}<input name="password" type="password" autoComplete="new-password" minLength={12} maxLength={128} required/></label>}
      <button className="primary" disabled={busy}>{isRecovery ? 'Passwort ändern' : 'Anmeldelink bestätigen'}</button>
    </form>}
    {mode !== 'recovery' && mode !== 'magic' && mode !== 'consume' && <form className="stack" key={mode} onSubmit={submit}>
      <label>{t("E-Mail-Adresse")}<input required name="email" type="email" maxLength={254} autoComplete="username"
        readOnly={mode === 'setup' && !!setupKey}/></label>
      <label>{t(mode === 'setup' ? "Einrichtungspasswort" : "Passwort")}<input required name="password" type="password"
        minLength={mode === 'setup' ? 32 : mode === 'register' ? 12 : undefined} maxLength={128}
        readOnly={mode === 'setup' && !!setupKey}
        autoComplete={mode === 'setup' ? 'off' : mode === 'register' ? 'new-password' : 'current-password'}/></label>
      {mode === 'register' && <p className="muted">{t("Mindestens 12 Zeichen. Verwende ein Passwort, das du für kein anderes Konto nutzt.")}</p>}
      {mode === 'setup' && setupKey && <>
        <p>{t("Füge in deiner Authenticator-App ein zeitbasiertes Konto namens TaskService hinzu und gib diesen Schlüssel manuell ein.")}</p>
        <output aria-label={t("Authenticator-Schlüssel")}><code>{setupKey}</code></output>
        <label>{t("Neues Passwort")}<input required name="newPassword" type="password"
          minLength={12} maxLength={128} autoComplete="new-password"/></label>
      </>}
      {workforce && (mode !== 'setup' || setupKey) && <label>
        {t(mode === 'setup' || platformAccess ? "Code aus der Authenticator-App" : "Code aus der Authenticator-App (falls eingerichtet)")}
        <input required={mode === 'setup' || platformAccess} name="code" inputMode="numeric" pattern="[0-9]{6}" maxLength={6}
          autoComplete="one-time-code"/></label>}
      <button type="submit" className="primary" disabled={busy}>
        {mode === 'setup' ? t(setupKey ? "Einrichtung abschließen" : "Authenticator einrichten")
          : mode === 'register' ? t("Konto erstellen") : t("Anmelden")}</button>
    </form>}
    <div className="native-login-links">
      {fromPlatform && <a className="text-button" href={'/plattform?unternehmen=' + safePath.split('/')[2] + '#companies'}>{en ? 'Back to company in platform' : 'Zurück zum Unternehmen in der Plattform'}</a>}
      {session.demo && <a className="text-button" href="/demo">{en ? 'Back to demo' : 'Zur Demo-Übersicht'}</a>}
      {mode !== 'login' && <button className="text-button" onClick={() => {
        setMode('login'); setSetupKey(''); setNotice(''); setError('');
      }}>{t("Zur Anmeldung")}</button>}
      {mode === 'login' && !workforce && allowRegistration && <button className="text-button" onClick={() => {
        setMode('register'); setNotice(''); setError('');
      }}>{t("Kundenkonto erstellen")}</button>}
      {mode === 'login' && !workforce && tenantSlug && tenant.data?.erpSelfRegistration && <a className="text-button"
        href={'/unternehmen/' + encodeURIComponent(tenantSlug) + '/kundenregistrierung'}>{en
        ? 'Request access as an existing customer' : 'Zugang als Bestandskunde beantragen'}</a>}
      {mode === 'login' && !workforce && session.customerLinks && <button className="text-button" onClick={() => setMode('magic')}>{en ? 'Sign in with a link' : 'Mit Anmeldelink anmelden'}</button>}
      {mode === 'login' && <button className="text-button" onClick={showRecovery}>{t("Passwort vergessen?")}</button>}
    </div>
    </section>
  </div>;
}
