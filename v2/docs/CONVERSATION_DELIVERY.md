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
