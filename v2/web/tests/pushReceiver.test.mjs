import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';

const code = readFileSync(new URL('../public/sw.js', import.meta.url), 'utf8');
function worker() {
  const handlers = new Map(), shown = [], opened = [];
  runInNewContext(code, { URL, self: {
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
  return { fire, shown, opened };
}

test('recognized push contains only generic fixed notification content', async () => {
  const w = worker();
  await w.fire('push', { data: { json: () => ({ version: 1, type: 'account-update',
    body: 'private inspection evidence', title: 'Private customer', url: 'https://evil.example/',
    requestId: 'private-request-id', tenant: 'private-tenant' }) } });
  assert.equal(w.shown.length, 1);
  assert.equal(w.shown[0].title, 'TaskService');
  assert.equal(w.shown[0].body, 'Es gibt Neuigkeiten. Öffne TaskService, um sie anzusehen.');
  assert.equal(w.shown[0].tag, 'taskservice-account-update');
  assert.equal(w.shown[0].icon, '/icons/taskservice-192.png');
  assert.equal(w.shown[0].data, undefined);
  assert.doesNotMatch(JSON.stringify(w.shown), /private|evil\.example/i);
});

test('missing, malformed and unsupported push envelopes are ignored', async () => {
  const w = worker();
  for (const data of [undefined, { json() { throw new Error('invalid JSON'); } },
    {json: () => null}, {json: () => ({ version: 2, type: 'account-update' })},
    {json: () => ({ version: 1, type: 'unknown' })}]) {
    await w.fire('push', { data });
  }
  assert.equal(w.shown.length, 0);
});

test('notification opens only canonical application, not supplied URLs or IDs', async () => {
  const w = worker();
  let closed = 0;
  await w.fire('notificationclick', { notification: { tag: 'unrelated', close() { closed++; } } });
  assert.equal(closed, 0);
  assert.equal(w.opened.length, 0);
  await w.fire('notificationclick', { notification: { tag: 'taskservice-account-update',
    data: { url: 'https://evil.example/private', requestId: 'private' }, close() { closed++; } } });
  assert.equal(closed, 1);
  assert.deepEqual(w.opened, ['https://taskservice.example/']);
});
