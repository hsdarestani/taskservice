# TaskService V2 staging and production operations

Use these files for one isolated TaskService project under `/opt/taskservice`. Its API listens on a configurable loopback-only port. PostgreSQL and ClamAV expose no host ports. Keep production identity, email and backup material outside the repository.

## Before starting containers

1. Verify the Publisher SSH host key against an independently trusted source. Run the capacity audit and review representative peaks, disk, backups and a recovery rehearsal. For the existing Publisher pilot, use both `compose.yaml` and `compose-lowmem.experimental.yaml` under the existing `taskservice.slice`. See the [measured pilot](../docs/Publisher-lowmem-pilot-2026-11-21.md). The base-only `start-isolated.sh` uses sizing for the standard profile and is for a fresh installation.
2. Build the approved revision off-host. Record the immutable digest for the API, PostgreSQL 18 and supported official ClamAV image. Copy the contents of this directory to the deployment directory, keeping the non-secret `postgres/initialize.sh` readable and executable by the container user, alongside `TaskService/Database/grants.sql` from the same commit at `postgres/grants.sql`.
3. Set the Compose interpolation file `.env` with `TASKSERVICE_IMAGE`, `TASKSERVICE_POSTGRES_IMAGE`, `TASKSERVICE_CLAMAV_IMAGE` and a free `TASKSERVICE_HTTP_PORT`. Protect `.env` and all `secrets/*.env` files with mode 0600. Use an approved secret store to provision them.

| File | Settings |
| --- | --- |
| `secrets/db.env` | `POSTGRES_PASSWORD` and independent `TASKSERVICE_MIGRATOR_PASSWORD`, `TASKSERVICE_API_PASSWORD`, `TASKSERVICE_WORKER_PASSWORD`, `TASKSERVICE_PLATFORM_PASSWORD` for the initial volume. |
| `secrets/migrate.env` | `ConnectionStrings__Migration` using `taskservice_migrator`. |
| `secrets/api.env` | `ConnectionStrings__Runtime` using `taskservice_api`; `ConnectionStrings__Platform` using `taskservice_platform`. Set `PublicBaseUrl`, `AllowedHosts`, `TASKSERVICE_HEALTH_HOST`, `Routing__DefaultTenantSlug`, `Privacy__NoticeUrl`, `Identity__Authority`, `Identity__ClientId`, `Identity__ClientSecret`, the privileged assurance policy below, `Mail__Host` and `Mail__From`. Configure the actual proxy IP through `Operations__TrustedProxies__0`. |
| `secrets/worker.env` | `ConnectionStrings__Worker` using `taskservice_worker`, plus real `Mail__Host`, `Mail__Port`, `Mail__From` and any SMTP authentication. |

Point connection strings at host `db`, database `taskservice`, using the corresponding role and its matching password. Register both OIDC callbacks on the actual staging or production hostname. Configure approved HTTPS privacy information and real administrative assurance and role claims. Keep optional integrations disabled unless explicitly authorized.

Register a confidential OIDC web application using Authorization Code and PKCE with
`/signin-oidc` and `/signin-oidc-workforce` on the verified HTTPS hostname.
Enable customer self-registration, email verification and recovery at the provider.
Choose a provider-enforced MFA policy and configure `Identity__PrivilegedAcr` to
its demonstrated ACR or set `Identity__PrivilegedAmr=mfa` when the provider attests
MFA in the signed ID token. When both are set, both proofs are required.
Grant `taskservice_role=platform_admin` only to authorized operators. For initial
operator provisioning, `Identity__PlatformAdminSubject` may contain the exact
provider subject of one authorized operator. That subject also requires the
workforce session and configured MFA. Use the approved secret store for the OIDC
client secret and the worker's real SMTP username and password.

## Isolated start

Use `start-isolated.sh` for the first start on the audited host. The script initializes only the dedicated database, applies migrations with the dedicated migrator role, and starts the API, worker and scanner. Before readiness can pass, a real platform operator needs to establish the configured default tenant. Supply a protected HTTPS staging entry point for that work. Route a new hostname using a minimal dedicated proxy rule and keep the existing Worker domain untouched.

Stage and verify customer/workforce sign-in and MFA, real mail delivery, the claim flow, both tenant boundaries, reports, invoice and photo scanning, SignalR and the new tenant landing page. Check that the Cloudflare edge rejects unauthorized access to any pilot and that the origin is unreachable from outside expected paths. Validate liveness, readiness and the state of the workers independently. Readiness checks the configured tenant, OIDC metadata, and ClamAV response. A delivery test is still required for SMTP.

In the low-memory profile, API readiness and the file worker additionally verify
that ClamAV has a loaded database built in the past 72 hours. A failed signature
check preserves the upload's non-downloadable state and triggers scan retries.
Watch scanner health, file-scan retries and dead-letter counts through a complete
FreshClam update and reload during the capacity rehearsal.

## Production capacity preflight

On 6 December the Publisher host successfully persisted a 2,048 MiB TaskService slice with a 1,856 MiB soft threshold. The [Publisher trial](https://github.com/hsdarestani/publisher/actions/runs/47687288414) records baseline settings, the rollback snapshot, host and slice pressure, unchanged OOM counters, co-host status, and zero swap. The [standard preflight retry](https://github.com/hsdarestani/publisher/actions/runs/47687288415/attempts/2) then cleared the memory and database disk gates and stopped at the production-mode readiness check on the synthetic demo. Its standard synthetic cutover supplies the relevant backup, migration and hosted acceptance evidence. The earlier capacity estimates below describe the historical 1,536 MiB baseline.

The [5 December preflight](https://github.com/hsdarestani/publisher/actions/runs/47538585514) measured 1,465.64 MiB slice usage and 70.36 MiB headroom. The fixed floor requires more than 256 MiB; the observed deficit was over 185.64 MiB. Host available memory was 668.59 MiB and database disk availability was 57.53 GiB. The database was 23.16 MiB (up from the earlier 13.4 MiB measurement). The scanner consumed 969.24 MiB of its 1,344 MiB cap; API 213.06/256 MiB, worker 107.25/256 MiB, and database 133.60/320 MiB. The service group recorded six cumulative OOM kills, while these individual container samples reported zero. The [subsequent rollout](https://github.com/hsdarestani/publisher/actions/runs/47538585554) reached the migration rehearsal but failed the existing 192 MiB fixture provisioning gate at 190 MiB. Publisher verified the rollback. Do not retry deployment until capacity is demonstrably sufficient.

At this measured group usage, a 1,792 MiB cap would have about 326 MiB free and a 2,048 MiB cap about 582 MiB free. Neither is an authorization to change the host: reserve must remain available to co-hosted applications throughout the representative scanner reload, migration, restore and load rehearsals. Consider 2,048 MiB as the candidate allocation for a measured trial, or a dedicated host with at least 4 GiB RAM (prefer 8 GiB for growth and recovery headroom, subject to measured workload). No release floor, scanner or unrelated application is to be weakened or interrupted. [Publisher PR #180](https://github.com/hsdarestani/publisher/pull/180) adds a separate read-only snapshot of host total/swap/pressure, cgroup peaks, service limits, I/O, disk and isolated fixture growth. The snapshot is measurement only and cannot authorize a capacity change.

The [standard preflight on 4 December 2026](https://github.com/hsdarestani/publisher/actions/runs/47220684036)
recorded 690 MiB of host memory available, 91 MiB of headroom inside
`taskservice.slice`, a 13.4 MiB database and 58.4 GiB free on the database
volume. The release requires more than 256 MiB in both memory checks, so the
TaskService slice was short by about 165 MiB at that point. A
[subsequent preflight](https://github.com/hsdarestani/publisher/actions/runs/47323981474)
identified the same blocker at 88 MiB of slice headroom. The
[next preflight](https://github.com/hsdarestani/publisher/actions/runs/47325834463)
recorded 124 MiB of slice headroom while host memory and database disk passed.

The [read-only preflight on 4 December 2026](https://github.com/hsdarestani/publisher/actions/runs/47418185476)
recorded 121 MiB of headroom under the 1,536 MiB slice limit, 657 MiB available on
the host and 57.8 GiB free on the database volume. The slice needed approximately
135 MiB more headroom to exceed 256 MiB at that point.

| Scope | Used | Anonymous | File-backed | Inactive file |
| --- | ---: | ---: | ---: | ---: |
| TaskService slice | 1,415 MiB | 1,127 MiB | 272 MiB | 79 MiB |
| ClamAV scanner | 959 MiB | 947 MiB | 9 MiB | 8 MiB |
| API | 204 MiB | 94 MiB | 107 MiB | 23 MiB |
| Worker | 147 MiB | 77 MiB | 68 MiB | 25 MiB |
| Database | 103 MiB | 9 MiB | 89 MiB | 23 MiB |

The scanner accounted for approximately 84% of anonymous slice memory in that
sample. The slice's file-backed count included 162 MiB of shared memory. The
79 MiB inactive file measurement is smaller than the 135 MiB shortfall. Memory
pressure averages were zero during the snapshot. The slice had six cumulative
OOM kills, with no event rate established by the snapshot. These measurements
cover the synthetic dataset. Representative restore, reload and peak-load
headroom still need a rehearsal.

The [next standard preflight](https://github.com/hsdarestani/publisher/actions/runs/47422112433)
recorded 57 MiB of slice headroom, 727 MiB available on the host and 57.9 GiB
free on the database volume. The slice was short by 199 MiB against the fixed
gate. The scanner used 968 MiB, of which 947 MiB was anonymous. The slice had
165 MiB of inactive file memory and 165 MiB of shared memory. The entire inactive
file measurement was smaller than the shortfall. Cumulative OOM kills stayed at
six across the two preflights. The samples show operating conditions at two
release checks. Representative load, scanner reload and restore still need
separate measurements.

The [following standard preflight](https://github.com/hsdarestani/publisher/actions/runs/47535546431)
measured 93 MiB of slice headroom at the same 1,536 MiB limit, 710 MiB available
on the host, and 57.7 GiB free on the database volume. The slice needed about
163 MiB more headroom. It held 93 MiB of inactive file memory and the scanner
used about 969 MiB. The cumulative OOM-kill count stayed at six. Under this
measured load, a 1,792 MiB slice would have provided approximately 349 MiB of
headroom and a 2,048 MiB slice approximately 605 MiB. These estimates hold the
observed load constant and require an authorized peak-load, scanner-reload and
restore rehearsal before selection.

The [preflight for the customer export release](https://github.com/hsdarestani/publisher/actions/runs/47536523941)
measured 117 MiB of slice headroom and 694 MiB available on the host. It still
needed about 139 MiB of headroom to exceed 256 MiB. The scanner used about
966 MiB and the slice had 73 MiB of inactive file memory. The cumulative OOM-kill
count remained six.

Collect the slice's `memory.current`, `memory.max`, `memory.stat`, `memory.events`
and `memory.pressure` through normal activity, scanner reload and a representative
restore rehearsal. Review anonymous and file-backed memory separately to see
whether sustained working memory or reclaimable cache accounts for the gap.
Record host pressure during the same periods and retain API/worker availability
checks. [Linux cgroup memory controls](https://docs.kernel.org/admin-guide/cgroup-v2.html#memory-interface-files)

| Option requiring infrastructure authorization | Measurement and acceptance |
| --- | --- |
| Reserve a maintenance window with the existing allocation | Measure at idle, under representative workloads and across ClamAV reload. Proceed only if host and slice both stay above the existing 256 MiB floor through the complete release and recovery rehearsal. |
| Test a larger TaskService slice on the current host | A 1,792 MiB cap would have left about 313 MiB of headroom at the 57 MiB sample. A 2,048 MiB cap would have left about 569 MiB. Verify host-wide reserve and co-hosted service health through peak traffic, scanner reload and representative restore before selecting an allocation. |
| Move TaskService to a dedicated host | Current service memory caps plus the 256 MiB migration budget total 2,432 MiB. Size the host above that sum with room for the OS, deployment overhead and measured growth, then repeat representative workload and independent off-host recovery. |

Keep the hard release gates and co-hosted services operational during any rehearsal.

## Synthetic operational read load

The `SyntheticOperationsRetainTenantBoundariesDuringConcurrentReads` test seeds
1,024 requests in two disposable companies. Eighteen concurrent sessions
exercise a filtered company queue, technician assignments, linked customer
detail and denied cross-tenant access for 72 role cycles. The first local run
reported 1.17 seconds elapsed, a 41.4 ms median and a 1,061.5 ms p95 per role
cycle, including initial request warmup. These figures come from an in-process
API and disposable PostgreSQL. Hosted edge, image scanning, writes and recovery
need their own measurements before selecting commercial capacity.

## Backups and rollback

Run `backup.sh` with the configured secure backup location and public age recipient. Transfer the encrypted directory to the approved off-host destination with retention. Preserve the recovery identity and necessary deployment configuration separately, and verify the encrypted checksums before attempting recovery. Restore the PostgreSQL backup into a separate test system with the expected roles provisioned. Recover the Data Protection volume for continuity of protected application state, then repeat tenant and file access verification. The automated smoke tests are for disposable data.

Before cutover, back up D1 and reconcile its ticket, attachment and message ownership with the destination tenant. Capture the active Cloudflare Worker routing and redirect configuration. Keep Worker, D1 and the previous configuration available. To revert the public cutover, restore the original route and verify the Worker, then stop only the TaskService API and worker after preserving its database and the records received since cutover. Reconcile those records before retrying. Production traffic is a separate operation from starting the Compose project.

## Worker metrics

The worker publishes `taskservice.worker.first_attempt_delay` and `taskservice.worker.attempts` on `TaskService.Operations`. The first metric measures seconds from the first scheduled time to the start of processing for report rendering, invoice scanning and photo scanning. These queues schedule their initial attempts when the owning record is saved. The second metric counts completed, quarantined, retried and dead-lettered attempts after the database commits. The metrics include the queue and, for the counter, the outcome. They carry no tenant or record identifiers. A collector attached to the worker needs to subscribe to `TaskService.Operations`. Validate its alert delivery, window and escalation owner before using the metrics as production SLO evidence.

### D1 snapshot rehearsal

Use the official D1 SQL export and store it in the approved private backup
location. Verify the export's digest, SQLite integrity, and source and target
record counts after every rehearsal. Install the approved Psycopg 3 version
on the operator host. Supply the dedicated migrator connection securely via
`TASKSERVICE_IMPORT_DSN`.

```sh
python v2/ops/import-d1.py /secure/taskservice-d1.sql --tenant "$TENANT_ID" --slug "$TENANT_SLUG"
```

The default run rolls back all PostgreSQL writes. Use `--apply` only on the
validated final snapshot after reconciling ownership and stopping source writes.
Use an approved, empty destination tenant. An exact snapshot replay does not
insert duplicates. A different snapshot or a destination with existing requests
requires reconciliation. Legacy request IDs map to deterministic tenant-local IDs;
preserved photos are initially private and queued for scanning. Imported requests
are not linked to accounts by email address. Keep a verified procedure to claim
historical requests before sending customer invitations or switching traffic.
