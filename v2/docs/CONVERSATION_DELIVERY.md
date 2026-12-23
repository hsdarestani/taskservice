# Conversation history and reconnect behavior

Customer, internal-ticket and company conversations use the same permission-checked room API. An authorized client loads the most recent page and can explicitly load older pages. A SignalR reconnection or message cursor triggers a forward read from the last displayed sequence. The client follows each page until it catches up. If the socket is unavailable, the open room uses periodic authenticated REST refresh and retries the connection. When access is denied, the client clears the conversation and stops reconnecting.

| Query on `GET /api/v1/tenants/{slug}/rooms/{channel}` | Page order and cursor |
| --- | --- |
| No cursor, or `after={sequence}` | Existing ascending page of up to 100. `next` points forward. |
| `recent=true` | Newest page of up to 100, returned in chronological order. `next` points backward when older messages exist. |
| `before={sequence}` | Immediately older page, exclusive of the supplied sequence, returned in chronological order. `next` points backward. |

Use `requestId` for customer and internal ticket rooms. Send with the existing CSRF and idempotency headers. A retry of the same draft retains its key after a transient client failure. The server continues to verify object and room access on every REST read and every SignalR watch iteration.

The browser acceptance uses native customer and workforce sessions, reads a conversation with 105 seeded messages, and simulates a failed initial connection and messages sent during an offline period. The isolation suite verifies denied customer access to staff notes and termination when workforce membership is revoked. Long-running high-volume and physical-device tests remain separate.

The generic push receiver was released via [Publisher](https://github.com/hsdarestani/publisher/actions/runs/47087401971). The working script matched revision `64772c76edae7828063d995c0933a888f28947a9` on a fresh public fetch. A prior response for the unversioned script was still served from the CDN cache. The application registers `/sw.js?version=2` and the origin marks the worker script as `no-store`. This preserves the application scope and avoids the existing cache entry.

## Customer document email preferences

Signed-in customers manage document emails per company from their account. The default preserves existing email behavior. Required guest claim and employee invitation messages follow their existing flows. The preference is independent of permission to read published documents.

Inspection, work report and invoice publication all queue the same generic sign-in notice with the customer account URL only. The encrypted worker metadata carries the publication and recipient binding. Before each delivery attempt, the worker verifies the tenant, current preference, linked customer, intended contact and exact published revision. A stale or opted-out notice is completed without SMTP. Mail already accepted by an external server cannot be recalled.

New document notices use the `mail_document` outbox kind so an older worker will leave them pending during a rollback. Existing legacy messages still use the original delivery contract. In the demo, both kinds of notices are held as `mail_held`; external SMTP remains disabled. A production rollback across this migration requires holding outbound mail while operators verify policy compatibility.

## Email retry and failure review

An SMTP attempt retains the same message identifier across retry. The worker backs off between attempts and records a terminal failure after the eighth attempt. It also closes an expired final lease if the worker stopped before recording the provider outcome. SMTP acceptance can be uncertain when the connection drops after a submission. Use the event identifier to check the authorized provider's logs before initiating another delivery attempt.

A company administrator can open **Team and rights** (*Team und Rechte*) and review delivery failures for that company. The list includes the event identifier, message type, failure time and attempt count. Mark an investigated failure as reviewed to remove it from the open list and record the action in the audit trail.

An authorized operator can explicitly enable `Mail:AllowManualReplay` in a delivery-enabled environment. The feature permits one manual retry for a document notice that entered the dead-letter state in the previous seven days. The worker rechecks the publication and the recipient's current preferences before contacting SMTP. Environment-held delivery stays held. Expired claim invitations and other transactional links use their original issuance or recovery workflow.

## Account-bound Web Push

The account settings offer device opt-in only after the native customer has a request at that company. The customer requests browser permission explicitly. Each browser subscription belongs to a single native sign-in session and tenant, and the same provider endpoint cannot be registered to another account. Signing out revokes the native session. A new sign-in requires new opt-in. Removing the preference revokes the server subscription before the browser cleans up its own endpoint.

Document publication writes a protected job in the same transaction. The worker rechecks the account, device, session and published version, then sends a generic encrypted signal with VAPID. Provider 404 or 410 removes the expired device. Timeouts, 408, 429 and server errors retry with bounded backoff and provider retry delays. Permanent failures and exhausted retries go to the outbox dead-letter state. The browser worker verifies the current session and exact registered device again before display and on click. Worker version 3 uses the same canonical application scope.

The synthetic demo holds external push regardless of configuration. To validate actual delivery in an authorized environment, set `Push:Enabled` on the API and worker, configure the same `Push:PublicKey`, `Push:Subject` and exact HTTPS provider path prefixes in `Push:AllowedEndpoints`, and provide `Push:PrivateKey` to the worker through its secret configuration. Exercise opt-in, arrival, unsubscribe and logout with an authorized synthetic recipient. Keep the private key out of the API, client and logs.
