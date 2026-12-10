# ERP onboarding and authentication v1.2

This contract is provisional. It extends the existing native customer and workforce session realms and the [ERP API contract](erp-api-v1.yaml). Launch and customer enrollment use the canonical HTTPS origin. Sensitive values appear in URL fragments, and the browser explicitly posts them with current CSRF protection. Do not log or forward full links.

## Policies

| Configuration | Effect |
| --- | --- |
| `Erp__Onboarding__Enabled` | Enables enrollment for mapped ERP tenants in native identity mode. New native requests in these tenants require one active ERP customer grant and retain the ERP customer ID. |
| `Erp__Onboarding__AllowAdditionalContacts` | Allows invitations for additional contacts. A primary can read organization requests. Additional members can submit and view their own requests and conversations. |
| `Erp__Onboarding__AllowDelegation` | Lets the primary invite and revoke additional contacts for their organization. Primary designation remains with the authorized administrator or installation. An outstanding delegated invitation requires the inviter’s active primary grant at acceptance. |
| `Erp__Onboarding__AllowTenantSwitching` | Shows only active, explicitly granted portals in the current company. Existing accounts must separately accept an invitation for each tenant. |
| `Identity__CustomerLinksEnabled` | Allows passwordless links and password recovery for verified native customer accounts. |
| `Erp__Onboarding__StaffLaunch` | Enables administrator launch and session verification for ERP workforce. |
| `Erp__Onboarding__AllowStaffProvisioning` | Allows just-in-time creation of a dedicated tenant workforce identity. An installation supplies a stable subject, which is never bound by email. |
| `Erp__Onboarding__StaffRoles__<partner-role>` | Maps an approved external role to `admin` or `dispatcher`. Platform administration stays in the existing native MFA realm. |

Additional contacts, delegation, switching and staff provisioning can be overridden at `Erp__Onboarding__Companies__<company-uuid>__<policy>`. The rollout starts with one primary contact. Existing standalone sessions, ERP request history, and operator/OIDC workforce account invitations stay usable. Native workforce invitation recipients still need an operator-provisioned account and applicable MFA. New-recipient native MFA enrollment from PR #60 is a separate integration decision.

## Customer invitation and session lifecycle

ERP bearer scope `users:manage` authorizes issuance and revocation for the installation's mapped tenant. Tenant administrators use the existing team area. An invitation binds the synchronized customer, active contact and approved email for 48 hours. A controlled resend supersedes the unused link after two minutes. Existing accounts must authenticate as the invited customer and present the link. A new customer must present the link and set a password. Mailbox proof and the one-time token are required before an explicit grant is recorded. Deactivation and grant revocation remove access to ERP-bound requests. Existing unbound requests retain their original owner and history.

Magic and recovery links have separate purposes and ten-minute lifetimes. Issuance returns the same accepted response for known and unknown addresses and applies both request throttling and a per-account send cooldown. Consumption locks the account and checks the hashed, unused credential. A recovery replaces the password and revokes existing customer sessions and outstanding links. It then requires a normal sign-in. Customer sessions can be inspected and revoked from the account screen. Workforce accounts retain their existing recovery and MFA protections.

## ERP workforce launch proof

First obtain the existing installation access token with `users:manage`. For `/api/erp/v1/tenants/{tenantId}/staff-launches`, sign the following UTF-8 lines joined with LF, with no trailing LF. Use ECDSA P-256 and SHA-256 with 64-byte IEEE P1363 output encoded as unpadded Base64url. UUIDs are canonical lowercase and numeric values are decimal.

```text
taskservice-erp-staff-v1
<Erp issuer HTTPS origin>
<installation UUID>
<authorized tenant UUID>
<stable ERP user identifier>
<approved external role>
<positive role/profile revision>
<unpadded Base64url of the UTF-8 display name, exactly as sent>
<UTC Unix seconds>
<32 random bytes, unpadded Base64url>
```

Proof freshness follows the installation contract. The API returns a single-use two-minute launch URL. Acceptance rechecks the installation key, company revision, tenant and role mapping before creating a 15-minute workforce session. Role and profile changes require a greater revision and revoke older sessions for the binding. The dedicated identity has no native password login and cannot be reused in another tenant. The installation can revoke the binding and active sessions. A fresh launch requires new approved ERP authorization.

## Synthetic smoke and coverage

Run the existing connector with `TASKSERVICE_ERP_ONBOARDING=1` in an isolated native environment. Set `TASKSERVICE_ERP_CUSTOMER_EMAIL`, `TASKSERVICE_ERP_CUSTOMER_PASSWORD`, `TASKSERVICE_ERP_ADDITIONAL_EMAIL`, `TASKSERVICE_ERP_CAPTURE_URL` and `TASKSERVICE_ERP_CAPTURE_KEY`. The disposable capture endpoint takes `email` and `purpose` query parameters and returns `{ "url": "…" }` for captured synthetic email. CI reads held mail through a loopback fixture. The connector checks explicit grants, native and passwordless authentication, scoped ERP administration, replay, role changes and revocation.

| Requirement | Coverage | Pending partner decision |
| --- | --- | --- |
| E-01, E-02 | Native password login, verified native Magic Link, recovery and session revocation | Selected production IAM and mail channel |
| E-08, E-09 | One primary and optional limited contacts with explicit invitation grants | Pilot organization access policy and who may read shared cases |
| E-10, E-11 | Optional primary delegation and switcher based on active same-company grants | Enablement per company and approved delegation limits |
| H-05 | Scoped ERP and portal invitations, resend and revocation | ERP contact verification, ownership and identifier conventions |
| H-06, H-08, H-09 | Signed administrator launch, separately gated provisioning and revisioned role updates | ERP assurance and stable subject/role mapping approval |
| H-07 | Existing workforce invitation and MFA method continues alongside ERP launch | New native recipient enrollment and production workforce IAM |

Onboarding data is introduced by migration `20261209007000_ErpOnboarding`. Preserve enrollment and account verification state before a downgrade.
