import { ArrowLeft, CircleAlert, Compass } from 'lucide-react';
import { LanguageControl } from './LanguageControl';
import { ThemeControl } from './ThemeControl';
import { useLocale } from './locale';

export function SystemPage({ type }: {type: 'not-found' | 'unavailable'}) {
  const en = useLocale() === 'en';
  const unavailable = type === 'unavailable';
  const title = unavailable ? en ? 'TaskService is temporarily unavailable' : 'TaskService ist vorübergehend nicht erreichbar'
    : en ? 'Page not found' : 'Seite nicht gefunden';
  return <div className="workspace-gate">
    <header className="workspace-gate-top">
      <a className="wordmark" aria-label="TaskService" href="/">taskservice<span>.</span></a>
      <ThemeControl/><LanguageControl/>
    </header>
    <main id="inhalt" className="workspace-gate-main">
      <section className="workspace-gate-card">
        <div className="workspace-gate-icon">{unavailable ? <CircleAlert size={25} aria-hidden/> : <Compass size={25} aria-hidden/>}</div>
        <h1>{title}</h1>
        <p>{unavailable ? en ? 'Reload the page in a moment.' : 'Laden Sie die Seite in einem Moment erneut.'
          : en ? 'Check the address or go to the TaskService homepage.' : 'Prüfen Sie die Adresse oder öffnen Sie die TaskService-Startseite.'}</p>
        <div className="workspace-gate-actions">
          {unavailable && <button className="primary" type="button" onClick={() => location.reload()}>{en ? 'Reload page' : 'Seite neu laden'}</button>}
          <a className={unavailable ? 'workspace-return' : 'primary'} href="/"><ArrowLeft size={17} aria-hidden/>
            {en ? 'Go to homepage' : 'Zur Startseite'}</a>
        </div>
      </section>
    </main>
  </div>;
}
