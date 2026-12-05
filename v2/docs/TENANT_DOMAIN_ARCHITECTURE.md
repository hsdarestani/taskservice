# Tenant subdomains and custom domains

The canonical path `/unternehmen/{slug}` stays available throughout onboarding and removal. A hosted alias resolves to one active tenant. Domain activation requires authorization from the tenant and the operator of the DNS zone and edge.

| Stage | Tenant subdomain | Customer-managed hostname |
| --- | --- | --- |
| Reserve | Use the existing company slug under a single approved platform suffix. Reserve platform, administrative and infrastructure labels. | Store the normalized ASCII hostname with a unique constraint across all tenants. Bind each claim to the tenant and company revision. Reject wildcard claims, IP literals and names in reserved platform zones. |
| Verify | Manage the wildcard DNS and certificate within the approved platform zone. The ingress still requires an active exact tenant mapping. | Generate a single-use random ownership token and publish only its digest in the registry. Require the exact TXT proof under `_taskservice-verification.<hostname>` through a configured DNS resolver. Expire unfinished claims. Verify the intended edge target and continue to check ownership after activation. |
| Activate | Apply the exact tenant mapping to the edge allowlist after the HTTPS check. | Request a certificate for the exact hostname only after verification. Require edge confirmation of the correct certificate and route, then enable the registry mapping using the same expected revision. Record and reconcile failed or partially applied changes. |
| Suspend or remove | Disable the edge mapping and the application's tenant binding. Keep the company and its canonical data intact. | Disable application routing first, remove the edge binding and stop certificate renewal. Keep the claim reserved until edge removal is confirmed so another tenant cannot acquire a stale route. |

## Application routing and identity

Trust a host only after it matches the canonical configuration or an active exact alias mapping. At the edge, reject unknown hosts, overwrite forwarding headers and forward to the existing private origin. Keep forwarded-header acceptance restricted to the approved proxies. App middleware must enforce the resolved tenant ID for every tenant API route and portal pathname on an alias. An alias cannot open Platform Admin. Requests without a tenant-scoped target use the configured canonical or tenant entry point. Rate limit verification and never fetch arbitrary URLs from DNS results.

Keep session cookies host-only and each service worker on its own origin. Build absolute links from configured canonical origins or the verified registry and keep return paths relative. Admit identity callback and CSRF origins individually after HTTPS verification. For an identity provider that supports only the canonical callback, require a separately reviewed short-lived, single-use, audience-bound handoff before allowing aliases to sign in.

Treat TLS issuance and tenant ownership as separate checks. Manage certificates and private keys at the edge. Bind issuance to the host claim, make retries idempotent and require a fresh ownership check after a DNS target change. ACME DNS-01 supports platform-managed wildcard TLS. Provision each customer-managed hostname through an authorized edge workflow.

### Public alias routing and canonical sign-in

In an authorized test environment, administrators can enable `TenantDomains:EnforceHostBindings` after the edge and certificate have been verified. Set `PublicBaseUrl` to the canonical HTTPS origin. List each approved exact hostname and company slug as `TenantDomains:VerifiedAliases:{index}:Host` and `TenantDomains:VerifiedAliases:{index}:TenantSlug`. Keep host headers from the trusted edge and restrict forwarded protocol processing to configured proxies. The synthetic demo runs with the existing canonical paths by default.

A bound alias serves the active company's public landing page, catalog, brand and public assets. Customer account entry redirects to the canonical origin. Authentication endpoints, callbacks, private APIs, workspace routes and tenant paths for other companies are denied at the alias. Request cookies and authorization headers are cleared before serving public alias requests. Remove an entry from the application configuration and verify the binding is gone before asking the authorized edge operator to remove its route and certificate. The company's canonical portal and data remain accessible under normal permissions.

The host boundary consumes the verified allowlist. The ownership registry, DNS challenge, certificate issuance and renewal, and automated edge reconciliation still require their own implementation and acceptance.

## Acceptance

Use a platform-controlled test zone and two isolated synthetic tenants. Verify exact host and path isolation on both portal and API requests, duplicate claims, old ownership token replay, absent or expired proof, HTTPS renewal failure, authentication callbacks, cookie separation, and successful removal while the canonical path remains available. Record DNS/HTTPS proofs only after the actual test. The synthetic demo currently serves canonical paths.

- [ASP.NET Core proxy and forwarded-header configuration](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0)
- [Let's Encrypt ACME challenge options](https://letsencrypt.org/docs/challenge-types/)
