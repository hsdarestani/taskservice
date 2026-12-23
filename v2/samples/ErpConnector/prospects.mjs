import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';

export async function verifyProspects(origin, json, {release = false, customerNumber = '00042', pendingEmail} = {}) {
  const {
    TASKSERVICE_PROSPECT_SLUG: slug, TASKSERVICE_PROSPECT_FOREIGN_SLUG: foreignSlug,
    TASKSERVICE_PROSPECT_TENANT: tenantId, TASKSERVICE_PROSPECT_FOREIGN_TENANT: foreignTenant,
    TASKSERVICE_PROSPECT_TOKEN: accessToken, TASKSERVICE_PROSPECT_FOREIGN_TOKEN: foreignToken,
    TASKSERVICE_PROSPECT_ADMIN: adminEmail, TASKSERVICE_PROSPECT_EMAIL: email,
    TASKSERVICE_PROSPECT_KNOWN: knownEmail, TASKSERVICE_PROSPECT_EXPIRED: expiredEmail,
    TASKSERVICE_ERP_CUSTOMER_PASSWORD: password, TASKSERVICE_PROSPECT_PHOTO: photoPath,
    TASKSERVICE_ERP_CAPTURE_URL: mailUrl, TASKSERVICE_ERP_CAPTURE_KEY: mailKey,
  } = process.env;
  if (new URL(origin).hostname !== '127.0.0.1' || !origin.startsWith('https://') ||
      new URL(mailUrl).hostname !== '127.0.0.1') throw new Error('Prospect acceptance uses a disposable loopback fixture.');

  const portal = `/api/v1/tenants/${slug}`, foreignPortal = `/api/v1/tenants/${foreignSlug}`;
  const erp = `/api/erp/v1/tenants/${tenantId}`;
  const publicSession = new Map(), customer = new Map(), known = new Map(), staff = new Map();
  async function call(method, path, body, jar, status, revision) {
    const headers = jar === staff ? {'X-TaskService-Session': 'workforce'} : {};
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
    return link;
  }
  const login = (email, jar) => call('POST', '/api/v1/auth/login', {email, password, workforce: jar === staff}, jar, 204);
  const request = id => `${portal}/requests/${id}`;
  const machine = (method, path, data, status) => json(method, erp + path, data, accessToken, [status]);
  const pull = async () => (await machine('POST', '/requests/pull', {limit: 50}, 200)).items;
  const photo = {mime: 'image/webp', content: (await readFile(photoPath)).toString('base64')};
  const catalog = await call('GET', portal + '/catalog', undefined, publicSession, 200);
  assert.ok(catalog.some(category => category.id === 'installation'));
  const initialPolicy = {enabled: true, forwarding: 'manual', reviewers: 'administrators', retentionDays: 2};
  async function settings(path, policy) {
    const current = await call('GET', portal + path, undefined, staff, 200);
    await call('POST', portal + path, policy, staff, 204, current.revision);
  }
  async function submit(email, title, status = 201, photos = []) {
    const service = catalog.find(category => category.id === 'installation');
    const body = {title, description: 'Synthetische Anfrage zur Wartung einer Anlage.',
      name: 'Mara Beispiel', phone: '+49 1234567', email, category: 'installation', photos, prospect: true};
    if (service.formVersion) body.formVersion = service.formVersion;
    return call('POST', portal + '/requests', body, publicSession, status);
  }
  async function redeem(email, id, jar, status = 204) {
    const link = await mail(email, 'prospect');
    assert.match(link.pathname, new RegExp(`/anfragen/${id}/bestaetigen$`));
    assert.equal(link.searchParams.get('interessent'), '1');
    return call('POST', request(id) + '/prospect-claim', {token: link.hash.slice(1), password}, jar, status);
  }
  async function review(id, action, body = {}, status = 204) {
    const current = await call('GET', request(id), undefined, staff, 200);
    return call('POST', request(id) + '/prospect', {...body, action}, staff, status, current.revision);
  }
  async function acknowledge(id, externalReference) {
    const delivery = (await pull()).find(item => item.id === id);
    assert.equal(delivery?.origin, 'prospect');
    return machine('POST', `/requests/${id}/acknowledge`, {leaseId: delivery.leaseId, externalReference}, 200);
  }
  const sync = (customers) => machine('POST', '/customers/sync', {customers}, 200);
  const customerRecord = (customerNumber, contactReference, email) => ({customerNumber, revision: 1,
    name: 'Synthetischer ERP-Kunde', active: true,
    contacts: [{contactReference, revision: 1, name: 'Mara Beispiel', email, active: true}]});
  async function convert(id, target, externalReference) {
    const path = `/requests/${id}/prospect-conversion`;
    await review(id, 'approve_conversion', {...target, contactReference: 'wrong-contact', role: 'primary'}, 409);
    await review(id, 'approve_conversion', {...target, role: 'primary'});
    const approval = await machine('GET', path, undefined, 200);
    assert.equal(approval.customerNumber, target.customerNumber);
    assert.equal(approval.contactReference, target.contactReference);
    const command = {approvalId: approval.approvalId, externalReference};
    await machine('POST', path, {...command, approvalId: randomUUID()}, 409);
    await json('POST', `/api/erp/v1/tenants/${foreignTenant}${path}`, command, accessToken, [404]);
    await json('POST', erp + path, command, foreignToken, [404]);
    assert.equal((await machine('POST', path, command, 200)).disposition, 'converted');
    assert.equal((await machine('POST', path, command, 200)).disposition, 'duplicate');
  }

  await login(adminEmail, staff);
  assert.equal((await call('GET', portal + '/erp-prospects', undefined, staff, 200)).policy.enabled, false);
  if (!release) await submit(email, 'Disabled prospect', 404);
  await settings('/erp-prospects', initialPolicy);
  if (!release) await settings('/erp-visibility', {documents: true, categories: ['invoice'], roles: ['primary'], selfRegistration: false});

  const primary = await submit(email, 'Wartung am neuen Standort', 201, [photo]);
  assert.equal(primary.status, 'received');
  await call('GET', request(primary.id), undefined, staff, 404);
  assert.equal((await pull()).length, 0);
  await redeem(email, primary.id, customer);
  await redeem(email, primary.id, customer, 404);
  assert.equal((await call('GET', request(primary.id), undefined, customer, 200)).prospect.state, 'review');
  await call('GET', portal + '/erp-documents', undefined, customer, 404);
  await call('GET', foreignPortal + '/requests/' + primary.id, undefined, customer, 404);
  await call('GET', portal + '/requests?view=staff&origin=prospect', undefined, customer, 403);
  const prior = await call('GET', request(primary.id), undefined, staff, 200);
  await call('POST', request(primary.id) + '/prospect', {action: 'accept'}, customer, 403, prior.revision);
  await call('POST', portal + '/rooms/customer?requestId=' + primary.id,
    {body: 'Bitte prüfen Sie die Angaben zur Anlage.'}, staff, 201);
  await call('POST', portal + '/rooms/customer?requestId=' + primary.id,
    {body: 'Die Anlage ist für die Wartung zugänglich.'}, customer, 201);
  await machine('GET', `/requests/${primary.id}/prospect-conversion`, undefined, 404);
  await review(primary.id, 'accept');
  assert.equal((await pull()).length, 0);
  await review(primary.id, 'forward');
  await acknowledge(primary.id, 'prospect-service-42');
  const target = {customerNumber, contactReference: 'prospect-main'};
  const created = customerRecord(target.customerNumber, target.contactReference, email);
  assert.equal((await sync([created])).customersApplied, 1);
  assert.equal((await sync([created])).customersApplied, 0);
  await machine('POST', `/requests/${primary.id}/prospect-conversion`,
    {approvalId: randomUUID(), externalReference: 'prospect-service-42'}, 404);
  await convert(primary.id, target, 'prospect-service-42');
  const convertedDocs = await call('GET', portal + '/erp-documents', undefined, customer, release ? 200 : 503);
  if (release) assert.deepEqual(convertedDocs.items, []);
  const after = await call('GET', request(primary.id), undefined, customer, 200);
  assert.equal(after.id, primary.id);
  assert.equal(after.prospect.state, 'converted');
  assert.equal(after.photos.length, 1);
  assert.ok(after.history.length > prior.history.length);
  assert.equal((await call('GET', portal + '/rooms/customer?requestId=' + primary.id, undefined, customer, 200)).items.length, 2);
  assert.ok((await call('GET', portal + '/requests?view=mine', undefined, customer, 200)).items.some(item => item.id === primary.id));

  const knownTarget = {customerNumber: '00043', contactReference: 'existing'};
  await sync([customerRecord(knownTarget.customerNumber, knownTarget.contactReference, knownEmail)]);
  const invitation = await machine('POST', '/customer-invitations', {...knownTarget, isPrimary: true}, 201);
  const invitationLink = await mail(knownEmail, 'invite');
  await login(knownEmail, known);
  await call('POST', portal + '/erp-customers/invitations/' + invitation.id + '/accept',
    {token: invitationLink.hash.slice(1)}, known, 204);
  const duplicate = await submit(knownEmail, 'Bestehender Kontakt', 201);
  assert.deepEqual(Object.keys(duplicate).sort(), Object.keys(primary).sort());
  await redeem(knownEmail, duplicate.id, publicSession, 409);
  await redeem(knownEmail, duplicate.id, customer, 409);
  await redeem(knownEmail, duplicate.id, known);
  await call('GET', request(duplicate.id), undefined, customer, 404);
  await settings('/erp-prospects', {...initialPolicy, forwarding: 'on_acceptance'});
  await review(duplicate.id, 'accept');
  await acknowledge(duplicate.id, 'prospect-service-43');
  await convert(duplicate.id, knownTarget, 'prospect-service-43');

  const pending = await submit(pendingEmail ?? email, 'Anfrage zur Prüfung');
  await redeem(pendingEmail ?? email, pending.id, pendingEmail ? new Map() : customer);
  const spam = await submit(email, 'Spam-Testanfrage', 201, [photo]);
  await redeem(email, spam.id, customer);
  await call('POST', portal + '/rooms/customer?requestId=' + spam.id, {body: 'Beispieltext vor der Prüfung.'}, customer, 201);
  await review(spam.id, 'spam');
  await call('POST', portal + '/rooms/customer?requestId=' + spam.id, {body: 'Nach der Einstufung.'}, customer, 409);
  const held = await submit(knownEmail, 'Aufbewahrungstest');
  await redeem(knownEmail, held.id, known);
  await review(held.id, 'reject');
  await review(held.id, 'hold');
  const expired = await submit(expiredEmail, 'Unbestätigte Anfrage');
  await settings('/erp-prospects', {...initialPolicy, enabled: false});
  await submit(expiredEmail, 'Disabled again', 404);
  await redeem(expiredEmail, expired.id, publicSession, 404);
  await settings('/erp-prospects', initialPolicy);
  assert.equal((await pull()).length, 0);
  const inbox = await call('GET', portal + '/requests?view=staff&origin=prospect&prospectState=review', undefined, staff, 200);
  assert.equal(inbox.items.length, 1);
  assert.equal(inbox.items[0].id, pending.id);

  return {result: 'passed', converted: primary.id, linkedExisting: duplicate.id,
    pending: pending.id, spam: spam.id, held: held.id, expired: expired.id};
}
