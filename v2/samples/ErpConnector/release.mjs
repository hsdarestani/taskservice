import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { unlink, writeFile } from 'node:fs/promises';
import { performance } from 'node:perf_hooks';
import { verifyStageTwo } from './stage-two.mjs';
import { verifyProspects } from './prospects.mjs';

export const exchangeTitle = 'Wartung am neuen Anlagenstandort';
const reply = 'Der ERP-Service hat die Wartungsanfrage übernommen.';

export async function verifyRelease(origin, json) {
  const {
    TASKSERVICE_PROSPECT_TOKEN: bearer,
    TASKSERVICE_PROSPECT_TENANT: tenant,
    TASKSERVICE_RELEASE_LOAD_TENANT: loadTenant,
    TASKSERVICE_RELEASE_INVITED: email,
    TASKSERVICE_RELEASE_PENDING_EMAIL: pendingEmail,
  } = process.env;
  const path = `/api/erp/v1/tenants/${tenant}`;
  const machine = (method, target, body, expected) => json(method, path + target, body, bearer, expected);
  const stageTwo = await verifyStageTwo(origin, json, {afterEnable: async ({portal, docs, offline, call, mail, login}) => {
    const customer = new Map();
    const customerNumber = '00040', contactReference = 'release-owner';
    const created = await machine('POST', '/customers/sync', {customers: [{
      customerNumber, revision: 1, name: 'Synthetischer Bestandskunde', active: true,
      contacts: [{contactReference, revision: 1, name: 'Mara Beispiel', email, active: true}],
    }]}, [200]);
    assert.equal(created.customersApplied, 1);
    const invitation = await machine('POST', '/customer-invitations', {customerNumber, contactReference, isPrimary: true}, [201]);
    const proof = await mail(email, 'invite');
    assert.equal(proof.id, invitation.id);
    await login(email, customer);
    const accept = portal + '/erp-customers/invitations/' + invitation.id + '/accept';
    await call('POST', accept, {token: proof.token}, customer, 204);
    await call('POST', accept, {token: proof.token}, customer, 404);

    await writeFile(offline, '', {mode: 0o600});
    let request;
    try {
      await call('GET', docs, undefined, customer, 503);
      request = await call('POST', portal + '/requests', {
        title: exchangeTitle, description: 'Synthetischer Auftrag für die Prüfung des ERP-Austauschs.', email,
      }, customer, 201);
      assert.equal((await call('GET', portal + '/requests/' + request.id, undefined, customer, 200)).id, request.id);
    } finally { await unlink(offline); }
    const delivery = (await machine('POST', '/requests/pull', {limit: 5}, [200])).items.find(item => item.id === request.id);
    assert.ok(delivery, 'The request submitted during Relay downtime was not delivered.');
    const resource = '/requests/' + request.id;
    const externalReference = 'ERP-RC-REQUEST';
    await machine('POST', resource + '/acknowledge', {leaseId: delivery.leaseId, externalReference}, [200]);
    const update = {eventId: randomUUID(), externalReference, revision: 1, status: 'in_progress', customerResponse: reply};
    assert.equal((await machine('POST', resource + '/updates', update, [200])).disposition, 'applied');
    assert.equal((await machine('POST', resource + '/updates', update, [200])).disposition, 'duplicate');
    assert.equal((await call('GET', portal + resource, undefined, customer, 200)).state, 'in_progress');
    const room = await call('GET', portal + '/rooms/customer?requestId=' + request.id, undefined, customer, 200);
    assert.equal(room.items.filter(message => message.body === reply).length, 1);

    const list = await call('GET', docs, undefined, customer, 200);
    assert.equal(list.items.length, 1);
    const download = await fetch(origin + docs + '/' + encodeURIComponent(list.items[0].reference) + '?download=true', {
      headers: {Cookie: [...customer.values()].join('; ')}, redirect: 'error', signal: AbortSignal.timeout(10000),
    });
    assert.equal(download.status, 200);
    assert.equal(Buffer.from(await download.arrayBuffer()).subarray(0, 5).toString(), '%PDF-');

    const workload = await measureWorkload(json, bearer, loadTenant, portal, request.id, customer);
    return {requestId: request.id, workload};
  }});
  const prospects = await verifyProspects(origin, json, {release: true, customerNumber: '00044', pendingEmail});
  return {stageTwo, prospects};
}

async function measureWorkload(json, token, tenant, portal, requestId, session) {
  const results = {customerSync: [], requestPull: [], customerPortal: []};
  let failures = 0;
  async function measure(bucket, operation) {
    const start = performance.now();
    try { return await operation(); }
    catch (error) { failures++; throw error; }
    finally { results[bucket].push(performance.now() - start); }
  }
  const route = `/api/erp/v1/tenants/${tenant}`;
  const delivered = new Set();
  for (let batch = 0; batch < 6; batch++) {
    const customers = Array.from({length: 20}, (_, i) => {
      const customerNumber = `rc-load-${batch * 20 + i}`;
      return {customerNumber, revision: 1, name: 'Synthetic capacity contact', active: true,
        contacts: [{contactReference: 'fixture', revision: 1, name: 'Synthetic contact', active: true}]};
    });
    const impact = await measure('customerSync', () =>
      json('POST', route + '/customers/sync', {customers}, token, [200]));
    assert.equal(impact.customersApplied, 20);
    assert.equal(impact.contactsApplied, 20);
    const pull = await measure('requestPull', () => json('POST', route + '/requests/pull', {limit: 2}, token, [200]));
    assert.equal(pull.items.length, 2);
    for (const item of pull.items) delivered.add(item.id);
    for (let i = 0; i < 6; i++) {
      const detail = await measure('customerPortal', () =>
        json('GET', `${portal}/requests/${requestId}`, undefined, undefined, [200], {cookies: session}));
      assert.equal(detail.state, 'in_progress');
    }
  }
  assert.equal(delivered.size, 12);
  return {failed: failures, organizations: 120, contacts: 120, leasedRequests: delivered.size,
    latencyMs: Object.fromEntries(Object.entries(results).map(([name, time]) => {
      time.sort((a, b) => a - b);
      const percentile = p => Number(time[Math.ceil(time.length * p) - 1].toFixed(2));
      return [name, {requests: time.length, p50: percentile(0.5), p95: percentile(0.95), max: percentile(1)}];
    }))};
}
