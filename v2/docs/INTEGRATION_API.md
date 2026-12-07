# TaskService integration API

Use `/api/openapi/v1.json` for the HTTP contract. The browser APIs use TaskService sessions and CSRF protection. Machine integrations use their own tenant-bound webhook identifiers and shared signing keys. Browser sessions, request IDs and platform roles do not authorize a machine connection. Use only synthetic records and approved destinations in integration testing.

## Signed inbox

| Interface | Contract |
| --- | --- |
| `POST /api/v1/inbound/{connectionId}` | Configured machine connection. Send JSON, `webhook-id`, `webhook-timestamp` and `webhook-signature`. The event must match the configured tenant and an allowed event type. |
| `GET /api/v1/tenants/{slug}/integrations/inbox` | Company administrator view of the latest 50 accepted events. The response includes event ID, event type, revision and receipt time. It omits the raw payload and signing credentials. |

Sign the exact request bytes with HMAC-SHA256. Concatenate the UUID event ID, an ASCII period, the Unix timestamp in seconds, another ASCII period, and the original JSON bytes. Base64-encode the MAC and prefix it with `v1,`. The secret is configured as `whsec_` followed by a Base64-encoded key. The server requires the timestamp to be within five minutes and rejects a body larger than 128 KiB. See the [runnable .NET signing example](../samples/InboundWebhook/README.md).

The v1 envelope includes `id`, `type`, `schemaVersion`, `occurredAt`, `tenant`, `resourceId`, `revision` and object-valued `data`. Delivery returns `202` for a new receipt and `200` for an exact retry. Conflicting bytes under the same ID or an obsolete resource revision return `409`. Use a fresh timestamp and the same event ID and body when retrying. The inbox records the event for reconciliation. It delegates changes to the service workflow to a separate authorized operation.

## Signed completion event

TaskService can queue a `request.completed` event in the same transaction that finishes the service request. The event includes its tenant, internal request identifier, revision and completion state. Names, contact details, messages and documents remain in TaskService. Transport authorization uses a separate destination and signing secret per connection. The destination must be explicitly verified by the operator and enabled for the company through the `integrations.outbound` feature. The provider receives the same event ID and body across retries. The request timestamp and signature are refreshed on each attempt.

An operator can configure an isolated environment with `Integration:Outbound:Enabled` and a connection under `Integration:Outbound:Destinations:{connectionId}`. Each test connection requires `TenantSlug`, `Verified`, `Endpoint`, `Secret` and a list `AllowedEventTypes` containing `request.completed`. Configure a recipient with permission to process the synthetic tenant’s events. The worker accepts only the confirmed HTTPS endpoint, checks public addresses at connection time and disables redirects. Changing or removing a destination ends queued delivery to that binding. Keep credentials in the environment secret store. The public demo holds outbound delivery.

Successful delivery, a retired destination, and terminal failure record an audit entry. The worker applies bounded retry backoff with `Retry-After` for temporary errors. Treat a network interruption after submission as an unknown outcome and deduplicate on the event ID. The isolated automated recipient verifies signatures and retries without an external delivery. Mapping and a hosted recipient need separate acceptance.

## Delivery recovery

Company administrators can review terminal deliveries in **Integrations**. `GET /api/v1/tenants/{slug}/integrations/outbound/failures` returns only the event ID, terminal timestamp, attempt count and replay eligibility. The listing omits signing secrets, payloads and endpoint URLs. Pass the returned `nextCursor` for another page.

Branch, role and membership denials for outbound delivery apply to the operator workspace, status, failure list and recovery commands. The tenant-wide outbound delivery setting and the verified destination govern background processing.

Use the browser session, CSRF token and an idempotency key with `POST /api/v1/tenants/{slug}/integrations/outbound/failures/{eventId}/commands`. Submit `action` as `acknowledge` or `retry` with the listed `deadAt` timestamp. Acknowledgment records the reviewed failure without delivering it. An operator can enable `Integration:Outbound:AllowManualReplay` in the authorized integration environment. An active approved connection can replay a failure within seven days once. The worker rechecks the tenant feature, approved destination, and original binding, and it signs the original body with the same event ID. The public demo holds retries.

## Request mappings and reconciliation

An approved synthetic connection can correlate its signed envelope `resourceId` with a TaskService request. Enable `AllowRequestMapping` on that tenant-bound inbound connection and configure explicit `AllowedEventTypes`. This setting authorizes company administrators to maintain those links. It does not grant machine credentials access to the browser API or apply received data to the service request.

| Interface | Contract |
| --- | --- |
| `GET /api/v1/tenants/{slug}/integrations/connections` | Company administrator view of configured inbound connection IDs and effective mapping write availability. Does not expose signing material or another company's configuration. |
| `GET /api/v1/tenants/{slug}/integrations/connections/{connectionId}/mappings` | Company administrator view of the connection's mappings. Returns the local request ID, external UUID, status, mapping revision and latest accepted receipt matching the external UUID and connection. The optional `cursor` paginates results. Raw payloads and credentials are excluded. |
| `POST /api/v1/tenants/{slug}/integrations/connections/{connectionId}/mappings/{externalId}/commands` | With a company administrator session and CSRF token, use `If-Match: "r0"` and an idempotency key with `{"action":"bind","requestId":"<request UUID>"}`. To retire a binding, submit `{"action":"retire"}` with the current mapping revision. |

A connection can have one active mapping for each local request. A retired external UUID remains reserved to preserve receipt history. Signed inbox acceptance continues independently of whether a mapping exists. Compare the latest accepted receipt revision with the partner system and resolve status discrepancies through the authorized service workflow. Partner-specific field ownership and automated application of incoming events require separate approval.

In the Company portal, open **Integrations** and **External request mappings**. Select the connection, search for the internal request, and bind its external UUID. The list shows the latest signed receipt metadata and provides a link to the request. Retirement is audited and requires explicit confirmation. When writes are held, the editing form and retirement actions are unavailable. A missing connection is shown as an empty state; the company administrator cannot create machine credentials in this view.

Run the signed inbox acceptance in the V2 validation workflow to exercise the editable mapping against disposable PostgreSQL and a loopback browser. It uses generated signing keys, a synthetic request and a signed receipt. The browser binds the external identifier, opens the local request link and retires the mapping while retaining its receipt metadata. The public demo keeps mapping changes held.

## SCC

SCC remains dependent on official documentation, approved test access and agreed data ownership. The platform-neutral contract above can be exercised independently.
