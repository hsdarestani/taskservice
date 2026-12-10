#!/usr/bin/env node
import { createPrivateKey, generateKeyPairSync, randomBytes, randomUUID, sign } from 'node:crypto';
import { lstat, readFile, writeFile } from 'node:fs/promises';
import { dirname, isAbsolute } from 'node:path';
import { serveRelay } from './relay.mjs';
import { verifyStageTwo } from './stage-two.mjs';
import { verifyProspects } from './prospects.mjs';
import { verifyRelease } from './release.mjs';

const origin = process.env.TASKSERVICE_ERP_BASE_URL;
const issuer = process.env.TASKSERVICE_ERP_ISSUER ?? origin;
const managementToken = process.env.TASKSERVICE_ERP_MANAGEMENT_TOKEN;
const companyReference = process.env.TASKSERVICE_ERP_COMPANY_REFERENCE ?? `synthetic-${randomUUID()}`;
const installationReference = 'synthetic-erp';
const slug = `erp-smoke-${randomUUID().slice(0, 12)}`;
const onboarding = process.env.TASKSERVICE_ERP_ONBOARDING === '1';
const demo = onboarding && process.env.TASKSERVICE_ERP_DEMO === '1';
const stateFile = process.env.TASKSERVICE_ERP_DEMO_STATE;
const registrationOnly = process.env.TASKSERVICE_ERP_REGISTRATION_ONLY === '1';
const email = process.env.TASKSERVICE_ERP_CUSTOMER_EMAIL;
const password = process.env.TASKSERVICE_ERP_CUSTOMER_PASSWORD;
const demoReply = 'Vielen Dank für Ihre Anfrage. Wir prüfen den Vorgang und melden uns hier mit dem nächsten Schritt.';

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

async function connect(erp, installationId, privateKey, checkReplay = false) {
  const timestamp = Math.floor(Date.now() / 1000);
  const nonce = randomBytes(32).toString('base64url');
  const message = ['taskservice-erp-proof-v1', issuer + erp + '/token', installationId, timestamp, nonce].join('\n');
  const signature = sign('sha256', Buffer.from(message), { key: privateKey, dsaEncoding: 'ieee-p1363' }).toString('base64url');
  const proof = { installationId: installationId, timestamp, nonce, signature };
  const token = await json('POST', erp + '/token', proof, undefined, [200]);
  const scopes = token.scope.split(' ');
  if (token.tokenType !== 'Bearer' || token.expiresIn !== 300 ||
      !['tenants:manage', 'customers:sync', 'requests:exchange'].every(scope => scopes.includes(scope))) {
    throw new Error('Authentication returned an unexpected token policy.');
  }
  if (checkReplay) await json('POST', erp + '/token', proof, undefined, [401]);
  return token.accessToken;
}

async function readDemoState() {
  if (!stateFile) return null;
  if (!demo || registrationOnly || !isAbsolute(stateFile) ||
      !process.env.TASKSERVICE_ERP_COMPANY_REFERENCE?.startsWith('synthetic-') ||
      !['127.0.0.1', 'taskservice.smarbiz.sbs'].includes(new URL(origin).hostname)) {
    throw new Error('Persistent demo setup requires an authorized synthetic origin, reference and absolute private state path.');
  }
  const folder = await lstat(dirname(stateFile));
  if (!folder.isDirectory() || folder.uid !== process.getuid() || (folder.mode & 0o077)) {
    throw new Error('The demo state directory must be private and owned by the connector user.');
  }
  const file = await lstat(stateFile).catch(error => {
    if (error.code === 'ENOENT') return null;
    throw error;
  });
  if (!file) return null;
  if (!file.isFile() || file.uid !== process.getuid() || (file.mode & 0o077)) {
    throw new Error('The demo state must be a private regular file owned by the connector user.');
  }
  const state = JSON.parse(await readFile(stateFile, 'utf8'));
  if (state.origin !== origin || state.issuer !== issuer || state.result.companyReference !== companyReference) {
    throw new Error('The saved demo identity belongs to a different origin, issuer or company reference.');
  }
  return state;
}

async function verifyDemo(erp, state) {
  const {result} = state;
  const key = createPrivateKey({key: Buffer.from(state.privateKey, 'base64'), format: 'der', type: 'pkcs8'});
  const accessToken = await connect(erp, result.installationId, key);
  await json('GET', `${erp}/tenants/${result.tenantId}`, undefined, accessToken, [200]);
  const cookies = new Map();
  const session = await json('GET', '/api/v1/session', undefined, undefined, [200], {cookies});
  if (!session.demo || session.mailEnabled !== false) throw new Error('Persistent demo requires synthetic mode and held mail.');
  await json('POST', '/api/v1/auth/login', {email, password}, undefined, [204],
    {cookies, headers: {Origin: origin, 'X-CSRF-Token': session.csrfToken}});
  const path = `/api/v1/tenants/${result.slug}`;
  const detail = await json('GET', `${path}/requests/${result.requestId}`, undefined, undefined, [200], {cookies});
  const room = await json('GET', `${path}/rooms/customer?requestId=${result.requestId}`, undefined, undefined, [200], {cookies});
  if (detail.state !== 'in_progress' || !room.items.some(message => message.body === demoReply))
    throw new Error('The persisted synthetic request and ERP response could not be verified.');
  return result;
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
  const persisted = await readDemoState();
  if (persisted) {
    console.log(JSON.stringify(await verifyDemo(erp, persisted)));
    return;
  }
  if (stateFile) {
    const session = await json('GET', '/api/v1/session', undefined, undefined, [200]);
    if (!session.demo || session.mailEnabled !== false) throw new Error('Persistent demo requires synthetic mode and held mail.');
  }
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

  let accessToken = await connect(erp, registration.installationId, privateKey, true);
  const tenantPayload = { externalReference: '001', slug, name: demo ? 'Muster Service · ERP-Demo' : 'Synthetic ERP Portal', accent: '#075aca' };
  const tenant = await json('POST', erp + '/tenants', tenantPayload, accessToken, [201]);
  const replay = await json('POST', erp + '/tenants', tenantPayload, accessToken, [200]);
  if (tenant.id !== replay.id || tenant.externalReference !== tenantPayload.externalReference) {
    throw new Error('Provisioning returned an unexpected mapping.');
  }
  const result = { result: 'passed', companyId: company.id, companyReference, installationId: registration.installationId,
    tenantId: tenant.id, slug };
  if (onboarding) {
    Object.assign(result, await onboard(erp, tenant, accessToken, registration.installationId, privateKey));
  } else if (!registrationOnly) {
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

    accessToken = await connect(erp, registration.installationId, privateKey);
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
  if (stateFile) {
    const state = {origin, issuer, result, privateKey: privateKey.export({format: 'der', type: 'pkcs8'}).toString('base64')};
    await writeFile(stateFile, JSON.stringify(state), {mode: 0o600, flag: 'wx'});
  }
  console.log(JSON.stringify(result));
}

async function onboard(erp, tenant, accessToken, installationId, privateKey) {
  const additionalEmail = process.env.TASKSERVICE_ERP_ADDITIONAL_EMAIL;
  const captureUrl = process.env.TASKSERVICE_ERP_CAPTURE_URL;
  const captureKey = process.env.TASKSERVICE_ERP_CAPTURE_KEY;
  const browserOutput = process.env.TASKSERVICE_ERP_BROWSER_OUTPUT;
  const previewEmail = process.env.TASKSERVICE_ERP_PREVIEW_EMAIL;
  if (!additionalEmail || !captureUrl || !captureKey) throw new Error('Supply a disposable email capture and an additional synthetic contact.');
  const capture = new URL(captureUrl);
  if (capture.protocol !== 'https:' && !(capture.protocol === 'http:' && capture.hostname === '127.0.0.1')) {
    throw new Error('Email capture must use HTTPS or a loopback fixture.');
  }
  async function capturedLink(recipient, purpose) {
    capture.search = new URLSearchParams({email: recipient, purpose});
    const response = await fetch(capture, {headers: {Authorization: `Bearer ${captureKey}`}, redirect: 'error', signal: AbortSignal.timeout(10000)});
    if (!response.ok) throw new Error(`Disposable email capture returned ${response.status} for ${purpose}.`);
    const link = new URL((await response.json()).url);
    if (link.origin !== origin || !link.hash) throw new Error('Unexpected origin or missing token in captured link.');
    return link;
  }
  const primary = new Map(), additional = new Map(), staff = new Map();
  async function portal(method, path, body, jar, accepted, workforce = false) {
    const headers = workforce ? {'X-TaskService-Session': 'workforce'} : {};
    if (method !== 'GET') {
      const session = await json('GET', '/api/v1/session', undefined, undefined, [200], {cookies: jar, headers});
      Object.assign(headers, {Origin: origin, 'X-CSRF-Token': session.csrfToken, 'Idempotency-Key': randomUUID()});
    }
    return json(method, path, body, undefined, accepted, {cookies: jar, headers});
  }
  function redeemInvite(link, slug, jar, expected = [204]) {
    const id = link.pathname.split('/').at(-1);
    return portal('POST', `/api/v1/tenants/${slug}/erp-customers/invitations/${id}/accept`,
      {token: link.hash.slice(1), password}, jar, expected);
  }
  const sibling = await json('POST', erp + '/tenants', {externalReference: '002', slug: `${slug}-branch`,
    name: 'Synthetic Branch', accent: '#075aca'}, accessToken, [201]);
  const tenantPath = `${erp}/tenants/${tenant.id}`;
  const siblingPath = `${erp}/tenants/${sibling.id}`;
  const nativePath = `/api/v1/tenants/${slug}`;
  const contacts = [{contactReference: 'owner', revision: 1, name: 'Synthetic Owner', email, active: true},
    {contactReference: 'additional', revision: 1, name: 'Synthetic Additional Contact', email: additionalEmail, active: true}];
  if (previewEmail) contacts.push({contactReference: 'preview', revision: 1, name: 'Synthetic Browser Contact', email: previewEmail, active: true});
  const batch = {customers: [{customerNumber: '00042', revision: 1, name: 'Synthetic Organization', active: true, contacts}]};
  await json('POST', tenantPath + '/customers/sync', batch, accessToken, [200]);
  await json('POST', siblingPath + '/customers/sync', batch, accessToken, [200]);
  const invite = {customerNumber: '00042', contactReference: 'owner', isPrimary: true};
  await json('POST', tenantPath + '/customer-invitations', invite, accessToken, [201]);
  const invitation = await capturedLink(email, 'invite');
  await redeemInvite(invitation, sibling.slug, primary, [404]);
  await redeemInvite(invitation, slug, primary);
  await redeemInvite(invitation, slug, primary, [404]);
  const request = await portal('POST', nativePath + '/requests', {
    title: 'Synthetische Kundenanfrage', description: 'Diese Anfrage gehört zum freigegebenen ERP-Kundenkonto.', email,
  }, primary, [201]);
  await portal('GET', `${nativePath}/requests/${request.id}`, undefined, primary, [200]);
  if (demo) {
    const pending = await json('POST', tenantPath + '/requests/pull', { limit: 10 }, accessToken, [200]);
    const delivery = pending.items.find(item => item.id === request.id);
    if (!delivery) throw new Error('The offline demo request did not reach the ERP queue.');
    const path = `${tenantPath}/requests/${request.id}`;
    const externalReference = 'ERP-DEMO-0001';
    await json('POST', path + '/acknowledge', {leaseId: delivery.leaseId, externalReference}, accessToken, [200]);
    const update = { eventId: randomUUID(), externalReference, revision: 1, status: 'in_progress', customerResponse: demoReply };
    await json('POST', path + '/updates', update, accessToken, [200]);
    const detail = await portal('GET', `${nativePath}/requests/${request.id}`, undefined, primary, [200]);
    const room = await portal('GET', `${nativePath}/rooms/customer?requestId=${request.id}`, undefined, primary, [200]);
    if (detail.state !== 'in_progress' || room.items.filter(message => message.body === demoReply).length !== 1)
      throw new Error('The ERP response was missing from the customer portal.');
  }
  await portal('POST', nativePath + '/erp-customers/invitations', {...invite, contactReference: 'additional', isPrimary: false}, primary, [201]);
  await redeemInvite(await capturedLink(additionalEmail, 'invite'), slug, additional);
  await portal('GET', `${nativePath}/requests/${request.id}`, undefined, additional, [404]);
  await portal('POST', nativePath + '/erp-customers/invitations', {...invite, contactReference: 'preview', isPrimary: false}, additional, [403]);
  await portal('POST', nativePath + '/requests', {title: 'Anfrage des Zusatzkontakts', description: 'Synthetischer zweiter Portalzugang.', email: additionalEmail}, additional, [201]);

  const beforeSwitch = await portal('GET', nativePath + '/erp-customers/tenants', undefined, primary, [200]);
  if (beforeSwitch.length !== 1 || beforeSwitch[0].slug !== slug) throw new Error('The portal offered a tenant without an explicit grant.');
  await json('POST', siblingPath + '/customer-invitations', invite, accessToken, [201]);
  await redeemInvite(await capturedLink(email, 'invite'), sibling.slug, primary);
  const afterSwitch = await portal('GET', nativePath + '/erp-customers/tenants', undefined, primary, [200]);
  if (afterSwitch.length !== 2 || !afterSwitch.some(item => item.slug === sibling.slug)) throw new Error('Explicit sibling access was not available.');

  await portal('POST', '/api/v1/auth/customer-links/magic', {email}, primary, [202]);
  const magic = await capturedLink(email, 'magic');
  const [id, token] = magic.hash.slice(1).split('.');
  const passwordless = new Map();
  await portal('POST', '/api/v1/auth/customer-links/magic/consume', {id, token}, passwordless, [204]);
  await portal('POST', '/api/v1/auth/customer-links/magic/consume', {id, token}, passwordless, [404]);
  await portal('GET', `${nativePath}/requests/${request.id}`, undefined, passwordless, [200]);

  const staffExternal = 'synthetic-erp-admin';
  function prove({externalId = staffExternal, role = 'service_admin', revision = 1, skew = 0} = {}) {
    const data = { externalId, name: 'Synthetic ERP Administrator', role, revision,
      timestamp: Math.floor(Date.now() / 1000) + skew, nonce: randomBytes(32).toString('base64url') };
    const signed = ['taskservice-erp-staff-v1', issuer, installationId, tenant.id, data.externalId, data.role,
      data.revision, Buffer.from(data.name).toString('base64url'), data.timestamp, data.nonce].join('\n');
    return {...data, signature: sign('sha256', Buffer.from(signed), {key: privateKey, dsaEncoding: 'ieee-p1363'}).toString('base64url')};
  }
  const proof = prove();
  await json('POST', tenantPath + '/staff-launches', prove({skew: -90}), accessToken, [401]);
  await json('POST', tenantPath + '/staff-launches', prove({role: 'platform_admin'}), accessToken, [401]);
  await json('POST', siblingPath + '/staff-launches', proof, accessToken, [401]);
  const launch = await json('POST', tenantPath + '/staff-launches', proof, accessToken, [201]);
  await json('POST', tenantPath + '/staff-launches', proof, accessToken, [401]);
  const launchToken = new URL(launch.url).hash.slice(1);
  await portal('POST', `${nativePath}/erp-launch/${launch.id}/accept`, {token: launchToken}, staff, [200], true);
  await portal('POST', `${nativePath}/erp-launch/${launch.id}/accept`, {token: launchToken}, staff, [404], true);
  const access = await portal('GET', nativePath, undefined, staff, [200], true);
  const denied = await portal('GET', `/api/v1/tenants/${sibling.slug}`, undefined, staff, [200], true);
  if (access.role !== 'admin' || denied.role) throw new Error('ERP workforce privileges crossed a tenant boundary.');
  await portal('GET', '/api/v1/platform/overview', undefined, staff, [403], true);
  const revised = await json('POST', tenantPath + '/staff-launches', prove({role: 'service_clerk', revision: 2}), accessToken, [201]);
  const clerk = new Map();
  await portal('POST', `${nativePath}/erp-launch/${revised.id}/accept`,
    {token: new URL(revised.url).hash.slice(1)}, clerk, [200], true);
  if ((await portal('GET', nativePath, undefined, clerk, [200], true)).role !== 'dispatcher' ||
      (await portal('GET', '/api/v1/session', undefined, staff, [200], true)).signedIn) {
    throw new Error('ERP role revision did not replace the previous privileges.');
  }
  await json('POST', tenantPath + '/staff-users/revoke', {externalId: staffExternal}, accessToken, [204]);
  if ((await portal('GET', '/api/v1/session', undefined, clerk, [200], true)).signedIn) throw new Error('Revoked ERP workforce session remained active.');

  if (browserOutput && previewEmail) {
    await portal('POST', nativePath + '/erp-customers/invitations', {...invite, contactReference: 'preview', isPrimary: false}, primary, [201]);
    const preview = await capturedLink(previewEmail, 'invite');
    const browserLaunch = await json('POST', tenantPath + '/staff-launches', prove({externalId: staffExternal + '-browser'}), accessToken, [201]);
    await writeFile(browserOutput, JSON.stringify({invite: preview.href, launch: browserLaunch.url, ...(demo ? {accessToken} : {})}), {mode: 0o600});
  }
  return {requestId: request.id, siblingSlug: sibling.slug, onboarding: 'passed', ...(demo ? {customerToErp: 'passed'} : {})};
}

const command = process.argv[2];
const work = command === '--relay-simulator' ? serveRelay()
  : command === '--stage-two' ? verifyStageTwo(origin, json).then(print)
  : command === '--prospects' ? verifyProspects(origin, json).then(print)
  : command === '--release-acceptance' ? verifyRelease(origin, json).then(print) : run();
function print(result) { console.log(JSON.stringify(result)); }
work.catch(error => { console.error(error.message); process.exitCode = 1; });
