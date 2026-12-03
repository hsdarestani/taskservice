# TaskService inbound webhook sample

Run this .NET 10 console sample against an authorized tenant-specific sandbox connection. It uses a configured signing key from `TASKSERVICE_SAMPLE_INBOUND_KEY` and sends the original UTF-8 bytes from the event file. It does not configure a connection or require an SCC account.

```sh
dotnet run --project v2/samples/InboundWebhook -- https://sandbox.example/ CONNECTION_UUID event.json
```

Generate your own event and resource UUIDs and substitute the configured tenant slug. Use synthetic data for this sandbox example.

```json
{
  "id": "60b4bfe2-9be5-4db4-b231-b8fb903cc7b1",
  "type": "sample.acceptance",
  "schemaVersion": 1,
  "occurredAt": "2026-12-03T12:00:00Z",
  "tenant": "sandbox",
  "resourceId": "74524b75-1771-4554-b794-769e8bd03924",
  "revision": 1,
  "data": { "synthetic": true }
}
```

The versioned contract is served at `/api/openapi/v1.json`. The client signs `webhook-id.webhook-timestamp.` followed by the unchanged event bytes with HMAC-SHA256. It sends a canonical event UUID, a current Unix timestamp in seconds and a `v1,`-prefixed base64 signature in the three `webhook-*` headers. The server validates the timestamp within a five-minute window, checks the connection's tenant and requires a newer revision for a new event on the same resource.

Set `Integration__Connections__CONNECTION_UUID__AllowedEventTypes__0=sample.acceptance` in the server configuration to restrict the sandbox connection to the sample event. Add numbered entries for other exact, case-sensitive event types. The scope applies equally to both rotation keys and repeats. Existing connections without the setting retain their current event types.

| HTTP status | Meaning |
| --- | --- |
| 202 | New event stored in the company inbox |
| 200 | Identical event already accepted |
| 403 | Connection, tenant availability, timestamp, signature or configured event scope denied |
| 404 | Company integration inbox disabled for new events |
| 409 | The same event ID has different bytes, or a revision is stale |
| 413 or 415 | Body too large or unsupported media type |
| 422 | The authenticated JSON does not match the event contract |
| 429 | Rate-limited |

For an ambiguous transport failure, run the sample again with the same unchanged event file. It computes a fresh timestamp and signature. For a changed event, increment the resource revision and use a new event UUID. Keep signing keys in the approved secret store and remove a rotation key only after the sender has changed credentials. Browser accounts use their own same-origin session and CSRF controls for REST commands.

The automated sandbox exercises the actual sample against a disposable PostgreSQL tenant and verifies acceptance, byte-identical replay and signing-key rotation. The public showcase connection remains subject to deployment and tenant authorization.
