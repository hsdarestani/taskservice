import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';

const code = readFileSync(new URL('../public/sw.js', import.meta.url), 'utf8');
const binding = 'ab'.repeat(32);
const receipt = 'fakeProtectedSubscription';
const envelope = { version: 2, type: 'account-update', binding, receipt };
function worker() {
  const handlers = new Map(), shown = [], opened = [], requests = [];
  let session = binding;
  runInNewContext(code, { URL, async fetch(url, options) {
    requests.push({url, ...options});
    if (session === undefined) throw new Error('offline');
    return { ok: session !== null, async json() { return {binding: session}; } };
  }, self: {
    location: { origin: 'https://taskservice.example' },
    addEventListener(type, handler) { handlers.set(type, handler); },
    registration: { async showNotification(title, options) { shown.push({title, ...options}); } },
    clients: { async openWindow(url) { opened.push(url); } }
  }});
  async function fire(type, details) {
    const pending = [];
    handlers.get(type)({...details, waitUntil(promise) { pending.push(promise); }});
    await Promise.all(pending);
  }
  return { fire, shown, opened, requests, setSession(value) { session = value; } };
}

test('recognized push contains only generic fixed notification content', async () => {
  const w = worker();
  await w.fire('push', { data: { json: () => ({ ...envelope,
    body: 'private inspection evidence', title: 'Private customer', url: 'https://evil.example/',
    requestId: 'private-request-id', tenant: 'private-tenant' }) } });
  assert.equal(w.shown.length, 1);
  assert.equal(w.shown[0].title, 'TaskService');
  assert.equal(w.shown[0].body, 'Es gibt Neuigkeiten. Öffne TaskService, um sie anzusehen.');
  assert.equal(w.shown[0].tag, 'taskservice-account-update');
  assert.equal(w.shown[0].icon, '/icons/taskservice-192.png');
  assert.deepEqual(Object.keys(w.shown[0].data), ['binding', 'receipt']);
  assert.doesNotMatch(JSON.stringify(w.shown), /private|evil\.example/i);
  assert.deepEqual(JSON.parse(JSON.stringify(w.requests)), [{ url: '/api/v1/push/session', credentials: 'same-origin', cache: 'no-store', redirect: 'error', headers: {'X-TaskService-Push': receipt} }]);
});

test('missing, malformed and unsupported push envelopes are ignored', async () => {
  const w = worker();
  for (const data of [undefined, { json() { throw new Error('invalid JSON'); } },
    {json: () => null}, {json: () => ({ version: 2, type: 'account-update' })},
    {json: () => ({ ...envelope, version: 1 })}, {json: () => ({ ...envelope, type: 'unknown' })}]) {
    await w.fire('push', { data });
  }
  assert.equal(w.shown.length, 0);
  assert.equal(w.requests.length, 0);
});

test('logged-out, switched and offline browsers ignore delayed push events', async () => {
  const w = worker();
  for (const session of [null, 'cd'.repeat(32), undefined]) {
    w.setSession(session);
    await w.fire('push', { data: { json: () => envelope } });
  }
  assert.equal(w.shown.length, 0);
});

test('notification opens the canonical application only for the current browser session', async () => {
  const w = worker();
  let closed = 0;
  await w.fire('notificationclick', { notification: { tag: 'unrelated', close() { closed++; } } });
  assert.equal(closed, 0);
  const notification = { tag: 'taskservice-account-update',
    data: { binding, receipt, url: 'https://evil.example/private', requestId: 'private' }, close() { closed++; } };
  await w.fire('notificationclick', { notification });
  assert.equal(closed, 1);
  assert.deepEqual(w.opened, ['https://taskservice.example/service']);
  w.setSession('cd'.repeat(32));
  await w.fire('notificationclick', { notification });
  assert.equal(closed, 2);
  assert.equal(w.opened.length, 1);
});
