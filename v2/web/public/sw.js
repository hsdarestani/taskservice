const staticCache = 'taskservice-static-v1';
const offlineFiles = ['/offline.html', '/offline.css'];
const portalPath = /^\/(?:unternehmen\/[a-z0-9-]+(?:\/.*)?|plattform\/?|)$/;
const assetPath = /^\/assets\/[A-Za-z0-9_.-]+-[A-Za-z0-9_-]{6,}\.(?:js|css)$/;

self.addEventListener('install', event => {
  event.waitUntil(caches.open(staticCache).then(cache => cache.addAll(offlineFiles)));
});

self.addEventListener('activate', event => {
  event.waitUntil(Promise.all([
    caches.keys().then(keys => Promise.all(keys
      .filter(key => key.startsWith('taskservice-static-') && key !== staticCache)
      .map(key => caches.delete(key)))),
    self.clients.claim(),
  ]));
});

self.addEventListener('fetch', event => {
  const request = event.request;
  const url = new URL(request.url);
  if (request.method !== 'GET' || url.origin !== self.location.origin) return;

  if (request.mode === 'navigate' && portalPath.test(url.pathname)) {
    event.respondWith(fetch(request).catch(async () =>
      (await caches.match('/offline.html')) || Response.error()));
    return;
  }
  if (url.search || !(assetPath.test(url.pathname) || offlineFiles.includes(url.pathname))) return;

  event.respondWith((async () => {
    const cache = await caches.open(staticCache);
    const match = await cache.match(request);
    if (match) return match;
    const response = await fetch(request);
    if (response.ok && response.type === 'basic' && !/no-store|private/i.test(response.headers.get('Cache-Control') || '')) {
      await cache.put(request, response.clone()).catch(() => {});
    }
    return response;
  })());
});


// Privacy-preserving receiver for a future authenticated Web Push transport.
// Do not display or follow arbitrary server-supplied text, identifiers or links.
// An unknown envelope is not a TaskService notification.
const notificationTag = 'taskservice-account-update';
self.addEventListener('push', event => {
  let payload;
  try { payload = event.data?.json(); } catch { return; }
  if (!payload || payload.version !== 1 || payload.type !== 'account-update') return;
  event.waitUntil(self.registration.showNotification('TaskService', {
    body: 'Es gibt Neuigkeiten. Öffne TaskService, um sie anzusehen.',
    icon: '/icons/taskservice-192.png',
    tag: notificationTag,
  }));
});

self.addEventListener('notificationclick', event => {
  if (event.notification.tag !== notificationTag) return;
  event.notification.close();
  // Only open the canonical entry point. The application resolves the account
  // and enforces the current session; no tenant/request ID or URL is accepted.
  event.waitUntil(self.clients.openWindow(new URL('/', self.location.origin).href));
});
