import { createRoot } from 'react-dom/client';
import { initializeTheme } from './theme';
import { currentLocale, initializeLocale } from './locale';
import './styles.css';
import './portal.css';
import './taskservice-one.css';
import './request-detail.css';
import './taskservice-product.css';
import './theme-palette.css';
import './design-system.css';
import './marketing.css';
import './commercial.css';
import './product-ui.css';
import './customer-glass.css';

const path = location.pathname.split('/').filter(Boolean);
const slug = path[0] === 'unternehmen' ? path[1] : undefined;
if (slug && /^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(slug))
  document.querySelector<HTMLLinkElement>('link[rel="manifest"]')!.href = '/api/v1/tenants/' + encodeURIComponent(slug) + '/manifest.webmanifest';

initializeTheme();
initializeLocale();
const root = createRoot(document.getElementById('root')!);
function showLoadError() {
  const en = currentLocale() === 'en';
  root.render(<main id="inhalt"><h1>{en ? 'TaskService could not be loaded' : 'TaskService konnte nicht geladen werden'}</h1>
    <p>{en ? 'Reload the page to try again.' : 'Laden Sie die Seite erneut.'}</p>
    <button type="button" className="primary" onClick={() => location.reload()}>{en ? 'Reload' : 'Neu laden'}</button></main>);
}
if (path.length === 0) {
  void import('./MarketingHome').then(({MarketingHome}) => root.render(<MarketingHome/>)).catch(showLoadError);
} else if (path[0] === 'demo' && path.length === 1) {
  document.title = 'TaskService · Produktdemo';
  void import('./DemoPage').then(({DemoPage}) => root.render(<DemoPage/>)).catch(showLoadError);
} else if (['unternehmen', 'plattform', 'anmelden', 'demo-datenschutz'].includes(path[0])) {
  document.title = 'TaskService · Serviceportal';
  void import('./PortalApp').then(({App}) => root.render(<App/>)).catch(showLoadError);
} else {
  document.title = 'TaskService';
  void import('./SystemPage').then(({SystemPage}) => root.render(<SystemPage type="not-found"/>)).catch(showLoadError);
}
if ('serviceWorker' in navigator)
  void navigator.serviceWorker.register('/sw.js?version=5', { updateViaCache: 'none' })
    .catch(() => { /* Online access remains available. */ });
