# Web Push — phased delivery contract

## Current increment

The existing root-scope PWA worker receives the version-1 account-update envelope and displays fixed German generic text, a fixed icon and a fixed tag. Clicks open the same-origin application root, never a payload-supplied link. The worker does not persist payloads, cache private records or request permission. Unknown envelopes are ignored. Unit tests cover untrusted text, invalid payloads, foreign navigation and unrelated notifications.

This increment is a receiver only. No subscription UI, server-side Web Push transport, VAPID credentials or live delivery is implemented or enabled.

## Next increments, before enabling any sender

- Require deliberate customer opt-in from an authenticated customer account, with a clear disable option. Never request notification permission automatically or from the workforce realm. Preserve web access when push is unsupported or permission is denied.
- Keep endpoints and encryption keys private, validate them and bind each subscription to the exact authenticated customer identity. Enforce CSRF, tenant/recipient isolation, bounded input and registration limits. Prevent arbitrary outbound URLs and internal network access; constrain transport destinations and reject redirects.
- Handle shared devices, sign-out, account switching, expired subscriptions, permission changes and explicit unsubscribe. A subscription cannot be silently transferred to another account. Provide account-level management/revocation. Store only the minimum necessary subscription data.
- Enqueue a generic event transactionally with a successful publication. Idempotent publication replay must not duplicate events. Recheck current recipient binding and publication state before delivery; do not send on denial or revocation. Keep retries bounded and remove expired subscriptions.
- Keep private VAPID credentials outside source control, separately configured per environment. Default transport off, including the public demo. Never deliver to real recipients from synthetic tests.
- Test no-permission, denied permission, logout, account switching, duplicate and concurrent publication, revoked/replaced publication, cross-tenant access, transport failures, payload privacy, desktop/mobile browser support and an isolated end-to-end delivery. No delivery claim until a real authorized subscription receives a notification.

The notification is a convenience signal, not proof of receipt or legal service. The authenticated customer portal remains the authoritative source of documents.
