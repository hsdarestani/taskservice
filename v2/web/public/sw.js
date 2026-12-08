const staticCache = 'taskservice-static-v2';
const offlineFiles = ['/offline.html', '/offline.css'];
const portalPath = /^\/(?:unternehmen\/[a-z0-9-]+(?:\/.*)?|plattform\/?|service\/?|)$/;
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


const notificationTag = 'taskservice-account-update';
async function sessionMatches(data) {
  const { binding, receipt } = data ?? {};
  if (typeof binding !== 'string' || !/^[a-f0-9]{64}$/.test(binding) ||
      typeof receipt !== 'string' || !/^[A-Za-z0-9_-]{1,512}$/.test(receipt)) return false;
  try {
    const response = await fetch('/api/v1/push/session', {
      credentials: 'same-origin', cache: 'no-store', redirect: 'error', headers: { 'X-TaskService-Push': receipt },
    });
    return response.ok && (await response.json()).binding === binding;
  } catch {
    return false;
  }
}

self.addEventListener('push', event => {
  let payload;
  try { payload = event.data?.json(); } catch { return; }
  if (!payload || payload.version !== 2 || payload.type !== 'account-update') return;
  event.waitUntil((async () => {
    if (!await sessionMatches(payload)) return;
    await self.registration.showNotification('TaskService', {
      body: 'Es gibt Neuigkeiten. Öffne TaskService, um sie anzusehen.',
      icon: '/icons/taskservice-192.png',
      tag: notificationTag,
      data: { binding: payload.binding, receipt: payload.receipt },
    });
  })());
});

self.addEventListener('notificationclick', event => {
  if (event.notification.tag !== notificationTag) return;
  event.notification.close();
  event.waitUntil((async () => {
    if (await sessionMatches(event.notification.data))
      await self.clients.openWindow(new URL('/service', self.location.origin).href);
  })());
});
