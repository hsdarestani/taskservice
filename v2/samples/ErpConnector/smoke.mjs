#!/usr/bin/env node
import { generateKeyPairSync, randomBytes, randomUUID, sign } from 'node:crypto';

const origin = process.env.TASKSERVICE_ERP_BASE_URL;
const issuer = process.env.TASKSERVICE_ERP_ISSUER ?? origin;
const managementToken = process.env.TASKSERVICE_ERP_MANAGEMENT_TOKEN;
const companyReference = process.env.TASKSERVICE_ERP_COMPANY_REFERENCE ?? `synthetic-${randomUUID()}`;
const installationReference = 'synthetic-erp';
const slug = `erp-smoke-${randomUUID().slice(0, 12)}`;
const registrationOnly = process.env.TASKSERVICE_ERP_REGISTRATION_ONLY === '1';
const email = process.env.TASKSERVICE_ERP_CUSTOMER_EMAIL;
const password = process.env.TASKSERVICE_ERP_CUSTOMER_PASSWORD;

function httpsOrigin(value) {
  try { return value === new URL(value).origin && value.startsWith('https://'); }
  catch { return false; }
}

async function json(method, path, body, token, accepted, { cookies, headers = {} } = {}) {
  const response = await fetch(origin + path, {
    method, redirect: 'error', signal: AbortSignal.timeout(15000),
    headers: {
      ...(body === undefined ? {} : { 'Content-Type': 'application/json' }),
      ...(token ? { Authorization: `Bearer ${token}` } : {}),
      ...(cookies?.size ? { Cookie: [...cookies.values()].join('; ') } : {}),
      ...headers,
    },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  if (cookies) {
    for (const header of response.headers.getSetCookie()) {
      const cookie = header.split(';', 1)[0];
      cookies.set(cookie.split('=', 1)[0], cookie);
    }
  }
  const data = await response.json().catch(() => undefined);
  if (!accepted.includes(response.status)) {
    throw new Error(`${method} ${path} returned ${response.status}${data?.code ? ` (${data.code})` : ''}`);
  }
  return data;
}

async function run() {
  if (!httpsOrigin(origin) || !httpsOrigin(issuer) || !managementToken) {
    throw new Error('Supply TASKSERVICE_ERP_BASE_URL (HTTPS origin) and TASKSERVICE_ERP_MANAGEMENT_TOKEN. Set TASKSERVICE_ERP_ISSUER if it differs from the base URL.');
  }
  if (!registrationOnly && (!email || !password)) {
    throw new Error('Supply TASKSERVICE_ERP_CUSTOMER_EMAIL and TASKSERVICE_ERP_CUSTOMER_PASSWORD for a synthetic native customer.');
  }
  const management = '/api/management/v1/companies';
  const erp = '/api/erp/v1';
  const company = await json('POST', management, { externalReference: companyReference }, managementToken, [201]);
  const companyPath = `${management}/${company.id}`;
  await json('POST', `${companyPath}/state`, { active: true, revision: company.revision, reason: 'Synthetic connector smoke test' }, managementToken, [200]);
  const enrollment = await json('POST', `${companyPath}/enrollments`, { installationReference, replaceKey: false }, managementToken, [200]);

  const { publicKey, privateKey } = generateKeyPairSync('ec', { namedCurve: 'prime256v1' });
  const registration = await json('POST', erp + '/register', {
    companyId: company.id, installationReference, code: enrollment.code,
    publicKey: publicKey.export({ format: 'der', type: 'spki' }).toString('base64url'),
  }, undefined, [200]);
  if (registration.installationId !== enrollment.installationId || registration.companyId !== company.id) {
    throw new Error('Registration returned an unexpected binding.');
  }

  async function connect(checkReplay = false) {
    const timestamp = Math.floor(Date.now() / 1000);
    const nonce = randomBytes(32).toString('base64url');
    const message = ['taskservice-erp-proof-v1', issuer + erp + '/token', registration.installationId, timestamp, nonce].join('\n');
    const signature = sign('sha256', Buffer.from(message), { key: privateKey, dsaEncoding: 'ieee-p1363' }).toString('base64url');
    const proof = { installationId: registration.installationId, timestamp, nonce, signature };
    const token = await json('POST', erp + '/token', proof, undefined, [200]);
    const scopes = token.scope.split(' ');
    if (token.tokenType !== 'Bearer' || token.expiresIn !== 300 ||
        !['tenants:manage', 'customers:sync', 'requests:exchange'].every(scope => scopes.includes(scope))) {
      throw new Error('Authentication returned an unexpected token policy.');
    }
    if (checkReplay) await json('POST', erp + '/token', proof, undefined, [401]);
    return token.accessToken;
  }
  let accessToken = await connect(true);
  const tenantPayload = { externalReference: '001', slug, name: 'Synthetic ERP Portal', accent: '#075aca' };
  const tenant = await json('POST', erp + '/tenants', tenantPayload, accessToken, [201]);
  const replay = await json('POST', erp + '/tenants', tenantPayload, accessToken, [200]);
  if (tenant.id !== replay.id || tenant.externalReference !== tenantPayload.externalReference) {
    throw new Error('Provisioning returned an unexpected mapping.');
  }
  const result = { result: 'passed', companyId: company.id, companyReference, installationId: registration.installationId,
    tenantId: tenant.id, slug };
  if (!registrationOnly) {
    const exchange = `${erp}/tenants/${tenant.id}`;
    const customers = { customers: [{ customerNumber: '00042', revision: 1, name: 'Synthetic Service Customer', active: true,
      contacts: [{ contactReference: 'contact-01', revision: 1, name: 'Synthetic Contact', email, active: true }] }] };
    const synced = await json('POST', exchange + '/customers/sync', customers, accessToken, [200]);
    const repeated = await json('POST', exchange + '/customers/sync', customers, accessToken, [200]);
    if (synced.customersApplied !== 1 || synced.contactsApplied !== 1 || repeated.customersApplied || repeated.contactsApplied) {
      throw new Error('Customer synchronization did not apply exactly once.');
    }
    const pending = await json('POST', exchange + '/requests/pull', {}, accessToken, [200]);
    if (pending.items.length) throw new Error('The new ERP portal has unexpected requests.');

    accessToken = undefined;
    const cookies = new Map();
    const session = await json('GET', '/api/v1/session', undefined, undefined, [200], { cookies });
    await json('POST', '/api/v1/auth/login', { email, password }, undefined, [204], {
      cookies, headers: { Origin: origin, 'X-CSRF-Token': session.csrfToken },
    });
    const customer = await json('GET', '/api/v1/session', undefined, undefined, [200], { cookies });
    if (!customer.signedIn) throw new Error('Synthetic customer sign-in failed.');
    const portal = `/api/v1/tenants/${slug}`;
    const title = 'Synthetische Serviceanfrage';
    const intake = { title, description: 'Die Anfrage wurde bei getrennter ERP-Verbindung erfasst.', email };
    const intakeHeaders = { Origin: origin, 'X-CSRF-Token': customer.csrfToken, 'Idempotency-Key': randomUUID() };
    const request = await json('POST', portal + '/requests', intake, undefined, [201], { cookies, headers: intakeHeaders });
    const repeatedIntake = await json('POST', portal + '/requests', intake, undefined, [201], { cookies, headers: intakeHeaders });
    if (request.id !== repeatedIntake.id) throw new Error('The portal created a duplicate request.');

    accessToken = await connect();
    const pulled = await json('POST', exchange + '/requests/pull', { limit: 10 }, accessToken, [200]);
    const delivery = pulled.items[0];
    if (pulled.items.length !== 1 || delivery.id !== request.id || delivery.title !== title || delivery.attempt !== 1) {
      throw new Error('The queued request was not delivered exactly once in the first lease.');
    }
    const concurrent = await json('POST', exchange + '/requests/pull', {}, accessToken, [200]);
    if (concurrent.items.length) throw new Error('The active lease did not protect the request from another pull.');
    const exchangeRequest = `${exchange}/requests/${delivery.id}`;
    const externalReference = 'ERP-REQUEST-0001';
    const ack = { leaseId: delivery.leaseId, externalReference };
    const received = await json('POST', exchangeRequest + '/acknowledge', ack, accessToken, [200]);
    const repeatedAck = await json('POST', exchangeRequest + '/acknowledge', ack, accessToken, [200]);
    if (received.acknowledgedAt !== repeatedAck.acknowledgedAt || received.externalReference !== externalReference) {
      throw new Error('Acknowledgement replay was inconsistent.');
    }
    const message = 'Wir haben Ihre Anfrage übernommen und melden uns mit einem Terminvorschlag.';
    const update = { eventId: randomUUID(), externalReference, revision: 2, status: 'in_progress', customerResponse: message };
    const applied = await json('POST', exchangeRequest + '/updates', update, accessToken, [200]);
    const duplicate = await json('POST', exchangeRequest + '/updates', update, accessToken, [200]);
    await json('POST', exchangeRequest + '/updates', { ...update, eventId: randomUUID(), revision: 1 }, accessToken, [409]);
    const afterAck = await json('POST', exchange + '/requests/pull', {}, accessToken, [200]);
    const detail = await json('GET', `${portal}/requests/${request.id}`, undefined, undefined, [200], { cookies });
    const room = `${portal}/rooms/customer?requestId=${request.id}`;
    const conversation = await json('GET', room, undefined, undefined, [200], { cookies });
    if (afterAck.items.length || detail.state !== 'in_progress' || applied.disposition !== 'applied' || duplicate.disposition !== 'duplicate' ||
        conversation.items.length !== 1 || conversation.items[0].body !== message) {
      throw new Error('The expected ERP status and single response were not visible in the customer portal.');
    }
    const reply = 'Danke, ich bin vormittags erreichbar.';
    await json('POST', room, { body: reply }, undefined, [201], { cookies, headers: { ...intakeHeaders, 'Idempotency-Key': randomUUID() } });
    const replies = await json('GET', exchangeRequest + '/replies', undefined, accessToken, [200]);
    if (replies.items.length !== 1 || replies.items[0].body !== reply) throw new Error('Customer reply was not scoped to the ERP conversation.');
    Object.assign(result, { requestId: request.id, externalReference, customerResponse: message });
  }
  console.log(JSON.stringify(result));
}

run().catch(error => { console.error(error.message); process.exitCode = 1; });
