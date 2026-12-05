import { useOwnerLocale } from './ownerLocale';
import { useState } from 'react';
import type { FormEvent } from 'react';
import { CheckCircle2, ClipboardCheck, LockKeyhole, ShieldCheck } from 'lucide-react';
import { get, send } from './api';
import type { Session } from './api';

const unavailable = 'Diese Funktion ist in der Demoversion noch nicht verfügbar.';

export function NativeLogin({ session }: { session: Session }) {
  const {t} = useOwnerLocale();
  const query = new URLSearchParams(location.search);
  const workforce = query.get('mode') === 'workforce';
  const requested = query.get('returnTo') || '/';
  const destination = /^\/(?:[a-zA-Z0-9-]+\/?)*$/.test(requested) ? requested : '/';
  const [mode, setMode] = useState<'login' | 'register' | 'recovery'>('login');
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
      if (mode === 'register') {
        await send('/api/v1/auth/register', fields, session.csrfToken);
        form.reset();
        setMode('login');
        setNotice(t("Wenn das Konto neu ist, kannst du dich jetzt mit deinem Passwort anmelden."));
      } else {
        await send('/api/v1/auth/login', fields, session.csrfToken);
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
      <div className="auth-form-kicker">{workforce ? t("TEAM-LOGIN") : t("KUNDENZUGANG")}</div>
    <h1>{mode === 'recovery' ? t("Passwort vergessen?") : mode === 'register' ? t("Kundenkonto erstellen")
      : workforce ? t("Im Arbeitsbereich anmelden") : t("Im Kundenkonto anmelden")}</h1>
    {mode === 'register' && <p>{t("Verwende für die Demo eine Testadresse und keine echten Kundendaten.")}</p>}
    {notice && <p role="status">{notice}</p>}
    {error && <p role="alert" className="notice">{error}</p>}
    {mode !== 'recovery' && <form className="stack" key={mode} onSubmit={submit}>
      <label>{t("E-Mail-Adresse")}<input required name="email" type="email" maxLength={254} autoComplete="username"/></label>
      <label>{t("Passwort")}<input required name="password" type="password" minLength={mode === 'register' ? 12 : undefined}
        maxLength={128} autoComplete={mode === 'register' ? 'new-password' : 'current-password'}/></label>
      {mode === 'register' && <p className="muted">{t("Mindestens 12 Zeichen. Verwende ein Passwort, das du für kein anderes Konto nutzt.")}</p>}
      {workforce && <label>{t('Code aus der Authenticator-App (falls eingerichtet)')}
        <input name="code" inputMode="numeric" pattern="[0-9]{6}" maxLength={6} autoComplete="one-time-code"/></label>}
      <button type="submit" className="primary" disabled={busy}>
        {mode === 'register' ? t("Konto erstellen") : t("Anmelden")}</button>
    </form>}
    <div className="native-login-links">
      {mode !== 'login' && <button className="text-button" onClick={() => {
        setMode('login'); setNotice(''); setError('');
      }}>{t("Zur Anmeldung")}</button>}
      {mode === 'login' && !workforce && <button className="text-button" onClick={() => {
        setMode('register'); setNotice(''); setError('');
      }}>{t("Kundenkonto erstellen")}</button>}
      {mode === 'login' && <button className="text-button" onClick={showRecovery}>{t("Passwort vergessen?")}</button>}
    </div>
    </section>
  </div>;
}
