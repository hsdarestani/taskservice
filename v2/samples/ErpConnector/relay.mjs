import { createHmac, timingSafeEqual } from 'node:crypto';
import { existsSync } from 'node:fs';
import { readFile } from 'node:fs/promises';
import { createServer } from 'node:https';

// A complete one-page PDF. The fixture keeps it on the ERP side throughout the journey.
function syntheticPdf() {
  const page = 'BT /F1 18 Tf 55 720 Td (TaskService Synthetic ERP Document) Tj ET\n';
  const objects = [
    '<< /Type /Catalog /Pages 2 0 R >>',
    '<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>',
    '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>',
    `<< /Length ${page.length} >>\nstream\n${page}endstream`,
  ];
  let pdf = '%PDF-1.4\n';
  const offsets = objects.map((object, index) => {
    const offset = pdf.length;
    pdf += `${index + 1} 0 obj\n${object}\nendobj\n`;
    return offset.toString().padStart(10, '0') + ' 00000 n \n';
  });
  const start = pdf.length;
  pdf += `xref\n0 6\n0000000000 65535 f \n${offsets.join('')}trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n${start}\n%%EOF\n`;
  return Buffer.from(pdf);
}

const pdf = syntheticPdf();
const id = '[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}';
const path = new RegExp(`^/synthetic-relay/v1/installations/(${id})/tenants/(${id})/documents/(list|download)$`);
const categoryOptions = ['invoice', 'quote', 'report', 'service-information'];

function readClaims(authorization, binding, operation) {
  const token = /^Bearer ([A-Za-z0-9_-]{1,2048})\.([A-Za-z0-9_-]{43})$/.exec(authorization ?? '');
  if (!token) return null;
  const tag = Buffer.from(token[2], 'base64url');
  const expected = createHmac('sha256', Buffer.from(binding.secret, 'base64url')).update(token[1], 'ascii').digest();
  if (tag.length !== expected.length || !timingSafeEqual(tag, expected)) return null;
  let claims;
  try { claims = JSON.parse(Buffer.from(token[1], 'base64url')); } catch { return null; }
  const now = Math.floor(Date.now() / 1000);
  if (!claims || claims.audience !== 'erp-relay-synthetic-v1' || claims.installation !== binding.installation ||
      claims.tenant !== binding.tenant || claims.tenantReference !== binding.tenantReference ||
      claims.operation !== operation || !Number.isInteger(claims.expires) || claims.expires <= now || claims.expires > now + 35 ||
      !['primary', 'contact'].includes(claims.role) || !Array.isArray(claims.categories) ||
      claims.categories.length < 1 || claims.categories.length > categoryOptions.length ||
      claims.categories.some(category => !categoryOptions.includes(category)) ||
      (operation === 'list' ? claims.document !== null : !new RegExp(`^${id}$`).test(claims.document))) return null;
  return claims;
}

export async function serveRelay() {
  const port = Number(process.env.TASKSERVICE_RELAY_PORT ?? 0);
  const fixture = JSON.parse(await readFile(process.env.TASKSERVICE_RELAY_FIXTURE, 'utf8'));
  const server = createServer({
    cert: await readFile(process.env.TASKSERVICE_RELAY_CERT),
    key: await readFile(process.env.TASKSERVICE_RELAY_KEY),
    maxHeaderSize: 8192,
  }, (request, response) => {
    const reply = (status, type, body = Buffer.alloc(0)) => response.writeHead(status, {
      'Content-Type': type, 'Content-Length': body.length, 'Cache-Control': 'private, no-store',
      'X-Content-Type-Options': 'nosniff',
    }).end(body);
    const match = path.exec(request.url ?? '');
    if (request.method !== 'POST' || !match || request.headers['transfer-encoding'] ||
        Number(request.headers['content-length'] ?? 0) !== 0) return reply(404, 'text/plain');
    const [, installation, tenant, operation] = match;
    const binding = fixture.bindings.find(item => item.installation === installation && item.tenant === tenant);
    if (!binding) return reply(404, 'text/plain');
    const claims = readClaims(request.headers.authorization, binding, operation);
    if (!claims) return reply(404, 'text/plain');
    if (fixture.offlineFlag && existsSync(fixture.offlineFlag)) return reply(503, 'text/plain');

    const permitted = binding.documents.filter(document => document.customerNumber === claims.customerNumber &&
      document.contacts.some(contact => contact.reference === claims.contactReference && contact.role === claims.role) &&
      claims.categories.includes(document.category));
    if (operation === 'list') {
      const metadata = permitted.slice(0, 50).map(({id, title, category, issuedOn}) => ({id, title, category, issuedOn}));
      return reply(200, 'application/json', Buffer.from(JSON.stringify(metadata)));
    }
    return permitted.some(document => document.id === claims.document)
      ? reply(200, 'application/pdf', pdf) : reply(404, 'text/plain');
  });
  server.listen(port, '127.0.0.1', () => console.log(`https://127.0.0.1:${server.address().port}`));
}
