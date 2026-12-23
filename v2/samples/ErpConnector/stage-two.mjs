import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { unlink, writeFile } from 'node:fs/promises';

export async function verifyStageTwo(origin, json, {afterEnable} = {}) {
  const {
    TASKSERVICE_STAGE_TWO_SLUG: slug, TASKSERVICE_STAGE_TWO_FOREIGN_SLUG: foreign,
    TASKSERVICE_STAGE_TWO_STANDALONE_SLUG: standalone, TASKSERVICE_STAGE_TWO_OFFLINE: offline,
    TASKSERVICE_STAGE_TWO_CUSTOMER: email, TASKSERVICE_STAGE_TWO_EXISTING: existingEmail,
    TASKSERVICE_STAGE_TWO_PREVIEW: preview, TASKSERVICE_STAGE_TWO_ADMIN: adminEmail,
    TASKSERVICE_ERP_CUSTOMER_PASSWORD: password,
    TASKSERVICE_ERP_CAPTURE_URL: mailUrl, TASKSERVICE_ERP_CAPTURE_KEY: mailKey,
  } = process.env;
  if (new URL(origin).hostname !== '127.0.0.1' || !origin.startsWith('https://') ||
      new URL(mailUrl).hostname !== '127.0.0.1') throw new Error('Stage 2 uses disposable loopback fixtures.');
  const portal = `/api/v1/tenants/${slug}`;
  const docs = portal + '/erp-documents';
  const registration = portal + '/erp-self-registration';
  const admin = new Map(), customer = new Map(), existing = new Map(), anonymous = new Map();
  async function call(method, path, body, jar, status, workforce = false, revision) {
    const headers = workforce ? { 'X-TaskService-Session': 'workforce' } : {};
    if (method !== 'GET') {
      const session = await json('GET', '/api/v1/session', undefined, undefined, [200], {cookies: jar, headers});
      Object.assign(headers, { Origin: origin, 'X-CSRF-Token': session.csrfToken, 'Idempotency-Key': randomUUID() });
    }
    if (revision !== undefined) headers['If-Match'] = `"r${revision}"`;
    return json(method, path, body, undefined, [status], {cookies: jar, headers});
  }
  async function mail(recipient, purpose) {
    const url = new URL(mailUrl);
    url.search = new URLSearchParams({email: recipient, purpose});
    const response = await fetch(url, {headers: {Authorization: 'Bearer ' + mailKey},
      redirect: 'error', signal: AbortSignal.timeout(10000)});
    assert.equal(response.status, 200);
    const link = new URL((await response.json()).url);
    assert.equal(link.origin, origin);
    assert.match(link.hash, /^#[a-f0-9]{64}$/);
    return {id: link.pathname.split('/').at(-1), token: link.hash.slice(1)};
  }
  function login(email, jar, workforce = false) {
    return call('POST', '/api/v1/auth/login', {email, password, workforce}, jar, 204, workforce);
  }
  function start(email, number = '00042', status = 202) {
    return call('POST', registration, {email, customerNumber: number}, anonymous, status);
  }
  async function decision(id, value, jar = admin, status = 204) {
    return call('POST', registration + '/' + id + '/decision', {decision: value}, jar, status, jar === admin);
  }
  async function setVisibility(policy) {
    const {revision} = await call('GET', portal + '/erp-visibility', undefined, admin, 200, true);
    await call('POST', portal + '/erp-visibility', policy, admin, 204, true, revision);
  }

  await login(adminEmail, admin, true);
  await call('GET', docs, undefined, anonymous, 404);
  await start(email, '00042', 404);
  const initial = await call('GET', portal + '/erp-visibility', undefined, admin, 200, true);
  assert.equal(initial.policy.documents, false);
  assert.equal(initial.policy.selfRegistration, false);
  const policy = {documents: true, categories: ['invoice', 'service-information'], roles: ['primary'], selfRegistration: true};
  await setVisibility(policy);
  await call('POST', portal + '/erp-visibility', policy, admin, 412, true, initial.revision);
  await call('GET', '/api/v1/tenants/' + standalone + '/erp-documents', undefined, anonymous, 404);
  assert.equal((await call('GET', '/api/v1/tenants/' + standalone, undefined, anonymous, 200)).edition, 'standalone');
  const exchange = afterEnable ? await afterEnable({portal, docs, offline, call, mail, login}) : undefined;

  await start(email, 'missing-record');
  await start(email);
  const verified = await mail(email, 'self-registration');
  assert.deepEqual(await call('GET', registration + '/pending', undefined, admin, 200, true), []);
  await decision(verified.id, 'primary', admin, 404);
  await call('POST', `/api/v1/tenants/${foreign}/erp-self-registration/${verified.id}/verify`, {token: verified.token}, anonymous, 404);
  await call('POST', registration + '/' + verified.id + '/verify', {token: verified.token}, anonymous, 204);
  await call('POST', registration + '/' + verified.id + '/verify', {token: verified.token}, anonymous, 404);
  assert.equal((await call('GET', registration + '/pending', undefined, admin, 200, true)).length, 1);
  await decision(verified.id, 'primary', anonymous, 403);
  await decision(verified.id, 'primary');
  await decision(verified.id, 'primary', admin, 404);
  const invite = await mail(email, 'invite');
  const accept = portal + '/erp-customers/invitations/' + invite.id + '/accept';
  await setVisibility({...policy, selfRegistration: false});
  await call('POST', accept, {token: invite.token, password}, customer, 404);
  await setVisibility(policy);
  await call('POST', accept, {token: invite.token, password}, customer, 204);
  await call('POST', accept, {token: invite.token, password}, customer, 404);

  const items = (await call('GET', docs, undefined, customer, 200)).items;
  assert.deepEqual(items.map(item => item.category).sort(), ['invoice', 'service-information']);
  const document = docs + '/' + items.find(item => item.category === 'invoice').reference;
  const response = await fetch(origin + document + '?download=true', {headers: {Cookie: [...customer.values()].join('; ')},
    redirect: 'error', signal: AbortSignal.timeout(15000)});
  assert.equal(response.status, 200);
  assert.equal(response.headers.get('content-type'), 'application/pdf');
  assert.match(response.headers.get('cache-control'), /no-store/);
  assert.match(response.headers.get('content-disposition'), /^attachment/);
  assert.equal(Buffer.from(await response.arrayBuffer()).subarray(0, 5).toString(), '%PDF-');
  await call('GET', document, undefined, anonymous, 404);
  await call('GET', document + 'extra', undefined, customer, 404);
  await call('GET', document.replace('/' + slug + '/', '/' + foreign + '/'), undefined, customer, 404);
  await setVisibility({...policy, categories: ['service-information']});
  await call('GET', document, undefined, customer, 404);
  await setVisibility(policy);
  if (!afterEnable) {
    await writeFile(offline, '', {mode: 0o600});
    try {
      await call('GET', docs, undefined, customer, 503);
      await call('GET', portal + '/requests?view=mine', undefined, customer, 200);
    } finally { await unlink(offline); }
    assert.equal((await call('GET', docs, undefined, customer, 200)).items.length, 2);
  }

  await start(existingEmail);
  const existingProof = await mail(existingEmail, 'self-registration');
  await call('POST', registration + '/' + existingProof.id + '/verify', {token: existingProof.token}, anonymous, 204);
  await decision(existingProof.id, 'contact');
  const existingInvite = await mail(existingEmail, 'invite');
  const existingAccept = portal + '/erp-customers/invitations/' + existingInvite.id + '/accept';
  await call('POST', existingAccept, {token: existingInvite.token, password}, anonymous, 409);
  await call('POST', existingAccept, {token: existingInvite.token}, customer, 409);
  await login(existingEmail, existing);
  await call('POST', existingAccept, {token: existingInvite.token}, existing, 204);
  await call('GET', docs, undefined, existing, 404);
  await call('GET', document, undefined, existing, 404);

  await start(preview);
  const review = await mail(preview, 'self-registration');
  await call('POST', registration + '/' + review.id + '/verify', {token: review.token}, anonymous, 204);
  assert.equal((await call('GET', registration + '/pending', undefined, admin, 200, true)).length, 1);
  return {relay: 'passed', customerIsolation: 'passed', downtimeRecovery: 'passed', selfRegistration: 'passed', ...(exchange ? {exchange} : {})};
}
