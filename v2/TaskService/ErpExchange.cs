using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static void MapErpExchange(RouteGroupBuilder erp)
    {
        var tenant = erp.MapGroup("/tenants/{tenantId:guid}").RequireRateLimiting("erp-api");
        tenant.MapPost("/customers/sync", SyncErpCustomers).RequireAuthorization(ErpAuthentication.CustomerScope)
            .WithMetadata(new RequestSizeLimitAttribute(131072));
        MapErpOnboardingMachine(tenant);
        var requests = tenant.MapGroup("/requests").RequireAuthorization(ErpAuthentication.RequestScope);
        requests.MapPost("/pull", PullErpRequests);
        requests.MapPost("/{requestId:guid}/acknowledge", AcknowledgeErpRequest);
        requests.MapPost("/{requestId:guid}/updates", ApplyErpRequestUpdate);
        requests.MapGet("/{requestId:guid}/replies", ReadErpCustomerReplies);
        MapErpProspectConversions(requests);
    }

    private static void QueueErpRequest(ServiceDb db, Tenant tenant, ServiceRequest request)
    {
        if (tenant.Company.Edition == Editions.Erp)
            db.Outbox.Add(new(tenant.Id, Guid.NewGuid(), "erp_request", "{}", request.CreatedAt) { ErpRequestId = request.Id });
    }

    private static Task<bool> ErpOwnsRequest(ServiceDb db, Tenant tenant, Guid request, CancellationToken ct) =>
        tenant.Company.Edition == Editions.Erp
            ? db.Set<ErpRequestReceipt>().AnyAsync(x => x.TenantId == tenant.Id && x.RequestId == request, ct)
            : Task.FromResult(false);

    private static async Task<IResult> UseErpExchange(ServiceDb db, Guid tenantId, Guid? requestId, HttpContext http,
        CancellationToken ct, Func<ErpTenantCaller, Task<IResult>> operation, bool recordSynchronization = true)
    {
        if (ReadErpTenantCaller(http) is not { } caller) return ApiProblem.Denied();
        var portal = await db.ActiveTenants.AsNoTracking().Where(t => t.Id == tenantId && t.CompanyId == caller.CompanyId)
            .Select(t => t.Slug).SingleOrDefaultAsync(ct);
        if (portal is null) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenantId, ct);
        if (requestId is { } request) await Lock(db, $"{tenantId}:request:{request}", ct);
        await LockFeaturePolicy(db, portal, ct);
        await LockCompanyForOperation(db, caller.CompanyId, ct);
        var tenant = await FindTenant(db, portal, ct);
        if (tenant is null || tenant.Id != tenantId || tenant.CompanyId != caller.CompanyId || tenant.Company.Edition != Editions.Erp ||
            !await InstallationMappings(db, caller).AnyAsync(link => link.TenantId == tenantId, ct)) return ApiProblem.NotFound();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT set_config('taskservice.erp_installation', {caller.InstallationId.ToString("D")}, true)", ct);
        if (caller.CompanyRevision != tenant.Company.Revision || caller.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT ts.erp_current_key({tenantId}, {caller.InstallationId}, {caller.KeyVersion}) AS "Value"
                """).SingleAsync(ct)) return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).Available(ElectricalFeatures.IntegrationInbox, true))
            return ApiProblem.NotFound();
        await Lock(db, $"{tenantId}:erp-exchange", ct);
        if (caller.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return ApiProblem.Denied();

        var result = await operation(caller);
        var success = result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 };
        if (!recordSynchronization)
        {
            if (success) { await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); }
            return result;
        }
        if (!success) db.ChangeTracker.Clear();
        var states = db.Set<ErpSyncStatus>();
        var state = await states.FindAsync([tenantId], ct);
        if (state is null)
        {
            state = new(tenantId, caller.InstallationId);
            states.Add(state);
        }
        var now = DateTimeOffset.UtcNow;
        if (success) state.LastSuccessAt = now;
        else
        {
            state.FailedOperations++;
            state.LastFailureCode = (result as IValueHttpResult)?.Value is ProblemDetails problem &&
                problem.Extensions.TryGetValue("code", out var code) ? code as string : "exchange_failed";
            state.LastFailureAt = now;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private static Task<IResult> PullErpRequests(ServiceDb db, Guid tenantId, ErpRequestPull body, HttpContext http,
        CancellationToken ct) => UseErpExchange(db, tenantId, null, http, ct, async caller =>
    {
        if (body.Limit is < 1 or > 50) return InvalidErpInput("The delivery limit must be between 1 and 50.");
        var lease = Guid.NewGuid();
        var deliveries = await db.Database.SqlQuery<ErpDeliveryLease>($"""
            SELECT request_id AS "RequestId", attempt AS "Attempt", lease_until AS "LeaseUntil"
            FROM ts.erp_lease_requests({tenantId}, {caller.InstallationId}, {lease}, {body.Limit ?? 20})
            """).ToArrayAsync(ct);
        var byRequest = deliveries.ToDictionary(item => item.RequestId);
        var ids = byRequest.Keys.ToArray();
        var requests = await db.Requests.AsNoTracking().Where(r => r.TenantId == tenantId && ids.Contains(r.Id))
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
            .Select(r => new { r.Id, r.Title, r.Description, r.CreatedAt, r.ServiceCategory, r.IntakeAnswersJson, r.ProspectState,
                Contact = new { r.ContactName, r.ContactEmail, r.ContactPhone } }).ToArrayAsync(ct);
        return Results.Ok(new { items = requests.Select(r => new { r.Id, r.Title, r.Description, r.CreatedAt, r.ServiceCategory, r.IntakeAnswersJson,
            r.Contact, origin = r.ProspectState == null ? null : "prospect", intakeAnswers = JsonSerializer.Deserialize<RecordedAnswer[]>(r.IntakeAnswersJson, Json) ?? [],
            leaseId = lease, byRequest[r.Id].Attempt, byRequest[r.Id].LeaseUntil }) });
    });

    private static Task<IResult> AcknowledgeErpRequest(ServiceDb db, Guid tenantId, Guid requestId, ErpRequestAck body,
        HttpContext http, CancellationToken ct) => UseErpExchange(db, tenantId, requestId, http, ct, async caller =>
    {
        if (body.LeaseId == Guid.Empty || body.ExternalReference is not { } reference || !ValidExternalId(reference))
            return InvalidErpInput("Supply a lease ID and an external ERP request reference.");
        var receipts = db.Set<ErpRequestReceipt>();
        var previous = await receipts.FindAsync([tenantId, requestId], ct);
        if (previous is not null)
            return previous.InstallationId == caller.InstallationId && previous.ExternalReference == reference && previous.LeaseId == body.LeaseId
                ? Results.Ok(ErpAckView(previous)) : ErpExchangeConflict("erp_ack_conflict", "The request has a different acknowledgement.");
        if (await receipts.AnyAsync(x => x.TenantId == tenantId && x.InstallationId == caller.InstallationId && x.ExternalReference == reference, ct))
            return ErpExchangeConflict("erp_reference_conflict", "The ERP request reference is already bound in this tenant.");
        var acknowledgedAt = await db.Database.SqlQuery<DateTimeOffset?>($"""
            SELECT ts.erp_ack_request({tenantId}, {caller.InstallationId}, {requestId}, {body.LeaseId}) AS "Value"
            """).SingleAsync(ct);
        if (acknowledgedAt is null)
            return ErpExchangeConflict("erp_lease_conflict", "The delivery lease is unavailable or has been superseded.");
        var receipt = new ErpRequestReceipt(tenantId, caller.InstallationId, requestId, body.LeaseId, reference, acknowledgedAt.Value);
        receipts.Add(receipt);
        db.Audit.Add(new(tenantId, Guid.NewGuid(), ErpInstallationActor(caller.InstallationId), "erp.request.acknowledged", requestId, receipt.AcknowledgedAt));
        return Results.Ok(ErpAckView(receipt));
    });

    private static object ErpAckView(ErpRequestReceipt receipt) => new { receipt.RequestId, receipt.ExternalReference, receipt.AcknowledgedAt };

    private static Task<IResult> ApplyErpRequestUpdate(ServiceDb db, Guid tenantId, Guid requestId, ErpRequestUpdate body,
        HttpContext http, IConfiguration config, CancellationToken ct) => UseErpExchange(db, tenantId, requestId, http, ct, async caller =>
    {
        if (body.EventId == Guid.Empty || body.Revision < 1 || body.ExternalReference is not { } reference || !ValidExternalId(reference) ||
            body.Status is null && body.CustomerResponse is null || body.CustomerResponse is { } response && !ValidMultilineText(response, 2000))
            return InvalidErpInput("Supply a revision, event ID, ERP reference and a status or customer response.");
        var registration = await db.Set<ErpRequestReceipt>().FindAsync([tenantId, requestId], ct);
        if (registration is null || registration.InstallationId != caller.InstallationId) return ApiProblem.NotFound();
        if (registration.ExternalReference != reference)
            return ErpExchangeConflict("erp_reference_conflict", "The ERP request reference does not match the acknowledgement.");

        const string eventType = "erp.request.updated";
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { requestId, body }, Json));
        if (await db.IntegrationInbox.FindAsync([tenantId, caller.InstallationId, body.EventId], ct) is { } previous)
            return previous.EventType == eventType && CryptographicOperations.FixedTimeEquals(previous.Checksum, fingerprint)
                ? Results.Ok(new { body.EventId, disposition = "duplicate" })
                : ErpExchangeConflict("erp_event_conflict", "This event ID belongs to another delivery.");
        if (registration.SourceRevision >= body.Revision || await db.IntegrationInbox.AnyAsync(x => x.TenantId == tenantId &&
            x.ConnectionId == caller.InstallationId && x.ResourceId == requestId && x.Revision == body.Revision, ct))
            return ErpExchangeConflict("erp_stale_update", "A revision at least this recent has already been processed.");
        var request = await db.Requests.SingleAsync(x => x.TenantId == tenantId && x.Id == requestId, ct);
        var next = body.Status is { } supplied ? ErpPublicState(config, supplied) : request.State;
        if (next is null) return InvalidErpInput("The ERP status is not mapped to a customer-visible state.");
        if (request.State is "completed" or "cancelled" && request.State != next)
            return ErpExchangeConflict("erp_closed_request", "A terminal request status cannot be reopened by the exchange.");

        var now = DateTimeOffset.UtcNow;
        var actor = new Actor(ErpInstallationActor(caller.InstallationId), null);
        if (request.State != next)
        {
            request.State = next;
            request.ResumeState = null;
            request.Revision++;
            Workflow.Record(db, request, actor, "erp.request.status");
        }
        if (body.CustomerResponse is { } message)
        {
            db.Messages.Add(new(tenantId, requestId, "customer", "Service Desk", message.Trim(), now));
            db.Audit.Add(new(tenantId, Guid.NewGuid(), actor.Key, "erp.request.customer_response", requestId, now));
        }
        registration.SourceRevision = body.Revision;
        db.IntegrationInbox.Add(new(tenantId, caller.InstallationId, body.EventId, eventType, 1, requestId, body.Revision,
            now, now, fingerprint, "{}"u8.ToArray()));
        return Results.Ok(new { body.EventId, disposition = "applied" });
    });

    private static Task<IResult> ReadErpCustomerReplies(ServiceDb db, Guid tenantId, Guid requestId, long? after,
        HttpContext http, CancellationToken ct) => UseErpExchange(db, tenantId, requestId, http, ct, async caller =>
    {
        if (after is < 0) return InvalidErpInput("The reply cursor is invalid.");
        if (!await db.Set<ErpRequestReceipt>().AnyAsync(x => x.TenantId == tenantId && x.RequestId == requestId &&
            x.InstallationId == caller.InstallationId, ct)) return ApiProblem.NotFound();
        var rows = await db.Messages.AsNoTracking().Where(x => x.TenantId == tenantId && x.RequestId == requestId &&
            x.Channel == "customer" && x.CustomerOrigin && x.Sequence > (after ?? 0))
            .OrderBy(x => x.Sequence).Take(51).Select(x => new { x.Sequence, x.Body, x.SentAt }).ToArrayAsync(ct);
        return Results.Ok(new { items = rows.Take(50), next = rows.Length == 51 ? rows[49].Sequence : (long?)null });
    });

    private static string? ErpPublicState(IConfiguration config, string supplied)
    {
        if (!ErpAuthentication.ValidScope(supplied)) return null;
        var mapped = config[$"Erp:Exchange:StatusMap:{supplied}"] ?? (supplied == "under_review" ? "triage" : supplied);
        return mapped is "triage" or "awaiting_customer" or "in_progress" or "completed" or "cancelled" ? mapped : null;
    }

    private static async Task<IResult> ReadErpSyncStatus(ServiceDb db, string slug, HttpContext http, IConfiguration config,
        CancellationToken ct)
    {
        if (!ErpAuthentication.Enabled(config) || await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } tenant)
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.IntegrationInbox, true))
            return ApiProblem.NotFound();
        var installed = await db.Set<ErpTenantLink>().AnyAsync(link => link.TenantId == tenant.Id, ct);
        var state = await db.Set<ErpSyncStatus>().AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == tenant.Id, ct);
        var deliveries = await db.Database.SqlQuery<ErpDeliveryStatus>($"""
            SELECT pending AS "Pending", acknowledged AS "Acknowledged", failed AS "Failed"
            FROM ts.erp_delivery_status({tenant.Id}, {actor.Key})
            """).SingleOrDefaultAsync(ct);
        if (deliveries is null) return ApiProblem.Denied();
        return Results.Ok(new
        {
            mapped = installed, lastSuccessAt = state?.LastSuccessAt,
            customers = await db.Set<ErpCustomer>().CountAsync(x => x.TenantId == tenant.Id && x.SourceRevision > 0, ct),
            contacts = await db.Set<ErpContact>().CountAsync(x => x.TenantId == tenant.Id && x.SourceRevision > 0, ct),
            deliveries.Pending, deliveries.Acknowledged, failedDeliveries = deliveries.Failed,
            failedOperations = state?.FailedOperations ?? 0, lastFailureCode = state?.LastFailureCode, lastFailureAt = state?.LastFailureAt
        });
    }

    private static IResult ErpExchangeConflict(string code, string detail) => ApiProblem.Error(409, code, detail);

    private sealed record ErpRequestPull(int? Limit);
    private sealed record ErpRequestAck(Guid LeaseId, string? ExternalReference);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record ErpRequestUpdate(Guid EventId, int Revision, string? ExternalReference, string? Status, string? CustomerResponse);
    private sealed record ErpDeliveryLease(Guid RequestId, int Attempt, DateTimeOffset LeaseUntil);
    private sealed record ErpDeliveryStatus(long Pending, long Acknowledged, long Failed);
}
