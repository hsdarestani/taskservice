#!/usr/bin/env node
import { generateKeyPairSync, randomBytes, randomUUID, sign } from 'node:crypto';

const origin = process.env.TASKSERVICE_ERP_BASE_URL;
const issuer = process.env.TASKSERVICE_ERP_ISSUER ?? origin;
const managementToken = process.env.TASKSERVICE_ERP_MANAGEMENT_TOKEN;
const companyReference = process.env.TASKSERVICE_ERP_COMPANY_REFERENCE ?? `synthetic-${randomUUID()}`;
const installationReference = 'synthetic-erp';
const slug = `erp-smoke-${randomUUID().slice(0, 12)}`;

function httpsOrigin(value) {
  try { return value === new URL(value).origin && value.startsWith('https://'); }
  catch { return false; }
}

async function json(method, path, body, token, accepted) {
  const response = await fetch(origin + path, {
    method, redirect: 'error', signal: AbortSignal.timeout(15000),
    headers: {
      ...(body === undefined ? {} : { 'Content-Type': 'application/json' }),
      ...(token ? { Authorization: `Bearer ${token}` } : {}),
    },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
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

  const timestamp = Math.floor(Date.now() / 1000);
  const nonce = randomBytes(32).toString('base64url');
  const message = ['taskservice-erp-proof-v1', issuer + erp + '/token', registration.installationId, timestamp, nonce].join('\n');
  const signature = sign('sha256', Buffer.from(message), { key: privateKey, dsaEncoding: 'ieee-p1363' }).toString('base64url');
  const proof = { installationId: registration.installationId, timestamp, nonce, signature };
  const token = await json('POST', erp + '/token', proof, undefined, [200]);
  if (token.tokenType !== 'Bearer' || token.scope !== 'tenants:manage' || token.expiresIn !== 300) {
    throw new Error('Authentication returned an unexpected token policy.');
  }
  await json('POST', erp + '/token', proof, undefined, [401]);
  const tenantPayload = { externalReference: '001', slug, name: 'Synthetic ERP Portal', accent: '#075aca' };
  const tenant = await json('POST', erp + '/tenants', tenantPayload, token.accessToken, [201]);
  const replay = await json('POST', erp + '/tenants', tenantPayload, token.accessToken, [200]);
  if (tenant.id !== replay.id || tenant.externalReference !== tenantPayload.externalReference) {
    throw new Error('Provisioning returned an unexpected mapping.');
  }
  console.log(JSON.stringify({ result: 'passed', companyId: company.id, companyReference,
    installationId: registration.installationId, tenantId: tenant.id, slug }));
}

run().catch(error => { console.error(error.message); process.exitCode = 1; });
