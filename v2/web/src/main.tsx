import { createRoot } from 'react-dom/client';
import { initializeTheme } from './theme';
import { initializeLocale } from './locale';
import './styles.css';
import './portal.css';
import './taskservice-one.css';
import './request-detail.css';
import './taskservice-product.css';
import './theme-palette.css';
import './design-system.css';
import './marketing.css';

const path = location.pathname.split('/').filter(Boolean);
const slug = path[0] === 'unternehmen' ? path[1] : undefined;
if (slug && /^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(slug))
  document.querySelector<HTMLLinkElement>('link[rel="manifest"]')!.href = '/api/v1/tenants/' + encodeURIComponent(slug) + '/manifest.webmanifest';

initializeTheme();
initializeLocale();
const root = createRoot(document.getElementById('root')!);
if (path.length === 0) {
  void import('./MarketingHome').then(({MarketingHome}) => root.render(<MarketingHome/>));
} else {
  document.title = 'TaskService · Serviceportal';
  void import('./PortalApp').then(({App}) => root.render(<App/>));
}
if ('serviceWorker' in navigator)
  void navigator.serviceWorker.register('/sw.js?version=4', { updateViaCache: 'none' })
    .catch(() => { /* Online access remains available. */ });
