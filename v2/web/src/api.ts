import type { PortalAppearance } from './ErpPortalEditor';
import { currentLocale } from './locale';
import { ownerText } from './ownerLocale';
const route = location.pathname.split('/').filter(Boolean);
const view = new URLSearchParams(location.search).get('ansicht');
const workforce = route[0] === 'anmelden' && new URLSearchParams(location.search).get('mode') === 'workforce' ||
  route[0] === 'plattform' || ['betrieb', 'technik', 'einladungen', 'anlagen', 'erp-start'].includes(route[2]) ||
  route[2] === 'anfragen' && (view === 'betrieb' || view === 'technik');
function scopeForRoute() {
  const scope = workforce ? 'workforce' : '';
  if (route[0] !== 'unternehmen' || !route[1]) return scope;
  try {
    const demoScope = workforce ? 'demo-workforce' : 'demo-customer';
    return sessionStorage.getItem('ts-' + demoScope) === route[1] ? demoScope : scope;
  } catch {
    return scope;
  }
}
const scope = scopeForRoute();
const sessionHeaders: Record<string, string> = scope ? { 'X-TaskService-Session': scope } : {};

export function sessionUrl(url: string): string {
  return scope ? url + (url.includes('?') ? '&' : '?') + 'session=' + scope : url;
}

export function clearPresentationScope() {
  if (scope.startsWith('demo-')) sessionStorage.removeItem('ts-' + scope);
}

export type Session = { signedIn: boolean; csrfToken: string; native?: boolean; demo?: boolean; canonicalTenantUrl?: string | null;
  mailEnabled?: boolean; customerLinks?: boolean; demoTenant?: string; email?: string; presentationSession?: boolean };
export type Company = { erpProspectAccess?: boolean; erpCustomer?: boolean; erpDocuments?: boolean; erpSelfRegistration?: boolean; erpPortalEditing?: boolean; erpLogoId?: string; portalAppearance?: PortalAppearance; edition?: 'standalone' | 'erp'; erpOnboarding?: boolean; erpManageCustomers?: boolean; erpTenantSwitching?: boolean; technicianAvailable?: boolean; reportsAvailable?: boolean; invoicesAvailable?: boolean; documentQueues?: string[]; inspectionSchedulesAvailable?: boolean; qualificationsAvailable?: boolean; instrumentsAvailable?: boolean; registerAvailable: boolean; integrationsAvailable: boolean; outboundIntegrationsAvailable?: boolean; searchAvailable: boolean; companyRoomAvailable: boolean; dispatchAvailable: boolean; intakeAvailable: boolean; handoverAvailable?: boolean; slug: string; name: string; accent: string; logoVersion?: number | null; role?: string; privacyNoticeUrl?: string };
export type AppointmentView = {
  startsAt: string; endsAt: string; arrivalStatus: string; timeZone: string;
  updatedAt?: string; customerConfirmedAt?: string; customerNote?: string;
};
export type RequestPriority = 'normal' | 'high' | 'urgent';
export type ProspectState = 'review' | 'accepted' | 'rejected' | 'spam' | 'converted';
export type RequestRow = {
  id: string; title: string; state: string; revision: number; createdAt: string;
  prospectState?: ProspectState; serviceLabel?: string; serviceCategory?: string; appointment?: AppointmentView; priority?: RequestPriority | null;
};
export type Detail = RequestRow & {
  prospect?: {state: ProspectState; forwarded: boolean; conversionApproved: boolean; canReview: boolean;
    canApproveConversion: boolean; canSetRetentionHold: boolean; retentionHold: boolean};
  intakeAnswers?: {label: string; value: string}[];
  description: string;
  canReadInternal: boolean;
  canChangePriority?: boolean;
  canCorrectContact?: boolean;
  inspectionAvailable?: boolean;
  inspectionPublicationAvailable?: boolean;
  contactName?: string;
  contactPhone?: string;
  photos: { id: string; ordinal: number; scanStatus: 'pending' | 'clean' | 'quarantined' | 'failed' }[];
  actions: string[];
  history: { state: string; at: string; privateNote?: string }[];
};
export type Message = { sequence: number; author: string; body: string; sentAt: string };
export type ReportView = {
  processingAvailable?: boolean;
  revision?: number;
  published?: { version: number; publishedAt: string };
  publishedVersion?: number;
  pdfReady?: boolean;
  actions?: string[];
  versions?: {
    version: number;
    status: string;
    submittedAt: string;
    reviewReason?: string;
    activities: { description: string; minutes: number }[];
    result: string;
    materials?: string;
  }[];
};

export type InvoiceVersion = {
  version: number;
  originalName: string;
  uploadedAt: string;
  publishedAt?: string;
  size: number;
  status: string;
  scanStatus: string;
  reviewReason?: string;
};
export type InvoiceItem = InvoiceVersion & {
  id: string;
  revision: number | null;
  publishedVersion?: number;
  canDownload: boolean;
  actions: string[];
};

export class ApiError extends Error {
  constructor(message: string, readonly status: number, readonly code?: string) {
    super(message);
    this.name = 'ApiError';
  }
}

export async function uploadInvoice(url: string, file: File, csrfToken: string, invoice?: InvoiceItem) {
  const target = url + '/upload' + (invoice ? '?invoiceId=' + encodeURIComponent(invoice.id) : '');
  return parse(await fetch(target, {
    method: 'POST',
    headers: {
      ...sessionHeaders,
      'Content-Type': file.name.toLowerCase().endsWith('.xml') ? 'application/xml' : 'application/pdf',
      'X-Invoice-Name': encodeURIComponent(file.name),
      'X-CSRF-Token': csrfToken,
      'Idempotency-Key': crypto.randomUUID(),
      'If-Match': `"r${invoice?.revision ?? 0}"`,
    },
    body: file,
  }));
}

export function photoBody(file: File) {
  return new Promise<{ mime: string; content: string }>((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve({ mime: file.type, content: String(reader.result).split(',')[1] });
    reader.onerror = () => reject(new Error('Ein Foto konnte nicht gelesen werden.'));
    reader.readAsDataURL(file);
  });
}

export async function get<T>(url: string, signal?: AbortSignal): Promise<T> {
  return parse<T>(await fetch(url, { signal, headers: { ...sessionHeaders, Accept: 'application/json' } }));
}

export async function send<T>(url: string, body: unknown, csrfToken: string, key = crypto.randomUUID(), revision?: number): Promise<T> {
  const headers: Record<string, string> = {
    ...sessionHeaders,
    'Content-Type': 'application/json',
    'X-CSRF-Token': csrfToken,
    'Idempotency-Key': key,
  };
  if (revision !== undefined) headers['If-Match'] = `"r${revision}"`;
  return parse<T>(await fetch(url, { method: 'POST', headers, body: JSON.stringify(body) }));
}

async function parse<T>(response: Response): Promise<T> {
  if (response.status === 204) return undefined as T;
  const json = await response.json().catch(() => ({}));
  if (!response.ok) {
    const detail = typeof json.detail === 'string' && json.detail ? json.detail : 'Die Anfrage konnte nicht verarbeitet werden.';
    throw new ApiError(ownerText(currentLocale(),detail), response.status, json.code);
  }
  return json as T;
}
