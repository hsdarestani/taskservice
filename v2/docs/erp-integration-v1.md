# ERP integration v1

The [OpenAPI contract](erp-api-v1.yaml) and [synthetic connector](../samples/ErpConnector/smoke.mjs) cover S-01 through S-04. The contract is provisional pending ZIEMER approval. Use an isolated environment for the connector. It creates a company, installation and portal with synthetic identifiers and leaves them available for inspection.

## Configuration and signing

| Setting | Value |
| --- | --- |
| `Erp__Enabled` | Set to `true` to enable ERP integration routes and Super Admin registration controls. |
| `Erp__Issuer` | Canonical HTTPS origin, with no trailing slash. It defines the audience that the ERP signs and the resulting bearer audience. |
| `Erp__AccessTokenKey` | Unpadded Base64url encoding of 32 random bytes, provisioned through the secret store. Use the same key on every API replica. Replacing it invalidates issued ERP bearer tokens. |
| `Erp__Management__Credentials__<keyId>__Scope` | Case-sensitive management scope. Up to 64 ASCII letters, digits, underscores or hyphens. The case-insensitive key ID follows the same syntax. |
| `Erp__Management__Credentials__<keyId>__SecretSha256` | Unpadded Base64url encoding of the SHA-256 digest of a separately generated 32-byte random secret. The client sends `Authorization: Bearer <keyId>.<base64url(secret)>`. Rotate by overlapping credential IDs in the same scope and removing the retired ID. |

Super Admin controls use the existing privileged workforce session, CSRF check and platform audit log. The Management API uses its own authentication scheme. Company references are scoped to the credential's configured scope. Installation references belong to a company and tenant references belong to an installation. References preserve case and leading zeros and accept 1–160 ASCII characters in `!` through `~`. Portal slugs are globally unique.

A company created through the Management API starts suspended. Activation uses its current revision. Enrollment generates a code bound to the selected company and installation reference. The API returns the code once and stores its digest. The code expires after 15 minutes. Regeneration supersedes the current code. An administrator can issue a replacement code for a registered installation by setting `replaceKey: true`. The current key works until replacement succeeds. Installation revocation removes the current key and pending code permanently. Key replacement and company suspension invalidate existing tokens through revision checks.

The ERP generates a P-256 key pair and submits the Base64url-encoded DER SubjectPublicKeyInfo. Keep the private key in the ERP. For each token request, generate a fresh 32-byte random nonce and sign these five UTF-8 lines joined with LF, with no trailing LF.

```text
taskservice-erp-proof-v1
<issuer>/api/erp/v1/token
<installationId in lowercase canonical UUID form>
<timestamp in UTC Unix seconds>
<nonce in unpadded Base64url>
```

Sign with ECDSA SHA-256 and encode the 64-byte IEEE P1363 `r || s` signature as unpadded Base64url. Proofs may be up to 60 seconds old or 30 seconds ahead. A database uniqueness constraint records accepted nonces across API replicas. Send a newly signed proof after a timeout. The response is a five-minute HS256 JWT with type `taskservice-erp-at+jwt`, issuer `Erp__Issuer`, audience `<issuer>/api/erp/v1`, scope `tenants:manage` and the installation as the subject. It also binds the company ID, company revision and key version. ERP tenant operations verify current authorization on each request. Request throttling applies per source IP and API process, with trusted proxy headers handled by the existing proxy configuration.

Provisioning is idempotent on installation and external tenant reference. Reusing the same reference and slug returns the current mapping. A different slug for the same reference or a slug already in use returns `409`. Use the mapped tenant UUID and current revision to update branding. The mapping's external identity and owning installation remain fixed. Authentication and registration denials use generic problem codes. Use a fresh proof for replay or clock errors and reissue a code when the enrollment state calls for it.

## Smoke test

With settings supplied through the integration environment, run `node v2/samples/ErpConnector/smoke.mjs` using Node 22 or later. Set `TASKSERVICE_ERP_BASE_URL` to the target HTTPS origin and `TASKSERVICE_ERP_MANAGEMENT_TOKEN` to the scoped credential. `TASKSERVICE_ERP_ISSUER` defaults to the base URL. For an isolated fixture with a private trust anchor, supply that certificate through `NODE_EXTRA_CA_CERTS`. The program prints synthetic resource IDs after confirming registration, authentication, rejected proof replay and idempotent tenant provisioning.

## Requirement coverage

| Requirement | Implemented and exercised | Partner decision |
| --- | --- | --- |
| S-01 | Scoped company creation and lifecycle, code issuance and revocation, key replacement authorization and audit | Final management identity, credential lifecycle and company scope ownership |
| S-02 | Company-bound atomic enrollment and single use, P-256 public-key registration, key replacement and installation revocation | Installation identifier profile and key custody requirements |
| S-03 | Signed proof, bounded time and durable replay protection, rate limits, scoped JWT and live authorization checks | Final proof format, signing algorithms, time window and bearer contract |
| S-04 | Idempotent mapped provisioning, tenant reads and guarded branding changes through the shared portal provisioning path | Tenant identifier profile and operator-versus-ERP ownership of portal fields |

Migration `20261209005000_ErpRegistration` follows the Phase 2 edition migration. Preserve registration and ERP company audit data before database downgrade. Customer synchronization, exchange, Relay and document retrieval remain scheduled for later sessions.
