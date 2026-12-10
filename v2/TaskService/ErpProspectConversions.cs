using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static void MapErpProspectConversions(RouteGroupBuilder requests)
    {
        var conversion = requests.MapGroup("/{requestId:guid}/prospect-conversion")
            .RequireAuthorization(ErpAuthentication.UserScope);
        conversion.MapGet("", ReadApprovedProspectConversion);
        conversion.MapPost("", CompleteProspectConversion).WithMetadata(new RequestSizeLimitAttribute(2048));
    }

    private static async Task<IResult?> ApproveProspectConversion(ServiceDb db, Tenant tenant, ServiceRequest request,
        ProspectCommand command, IConfiguration config, DateTimeOffset now, CancellationToken ct)
    {
        if (command.Role is not ("primary" or "contact") || command.CustomerNumber is not { } number || !ValidExternalId(number) ||
            command.ContactReference is not { } reference || !ValidExternalId(reference))
            return InvalidErpInput("Supply a synchronized customer, contact and explicit role.");
        if (!await db.Set<ErpRequestReceipt>().AnyAsync(r => r.TenantId == tenant.Id && r.RequestId == request.Id, ct))
            return ErpExchangeConflict("prospect_not_acknowledged", "Das ERP muss den Vorgang zuerst bestätigen.");
        var contact = await (
            from customer in db.Set<ErpCustomer>().AsNoTracking()
            join contact in db.Set<ErpContact>().AsNoTracking() on new { customer.TenantId, CustomerId = customer.Id }
                equals new { contact.TenantId, contact.CustomerId }
            where customer.TenantId == tenant.Id && customer.ExternalNumber == number && contact.ExternalId == reference &&
                customer.Active && customer.SourceRevision > 0 && contact.Active && contact.SourceRevision > 0
            select contact).SingleOrDefaultAsync(ct);
        var primary = command.Role == "primary";
        if (contact is null || !await VerifiedProspectMatches(db, request, contact, ct))
            return ErpExchangeConflict("prospect_contact_mismatch", "Kundenkonto und synchronisierter Kontakt müssen geprüft werden.");
        if (!primary && !ErpOnboarding.CompanyOption(config, tenant.CompanyId, "AllowAdditionalContacts")) return ApiProblem.Denied();
        if (await ProspectGrantConflict(db, request, contact, primary, ct))
            return ErpExchangeConflict("prospect_grant_conflict", "Für dieses Konto oder diesen Kontakt besteht bereits eine andere Zuordnung.");

        var conversions = db.Set<ErpProspectConversion>();
        var approval = await conversions.FindAsync([tenant.Id, request.Id], ct);
        if (approval is null)
        {
            approval = new(tenant.Id, request.Id);
            conversions.Add(approval);
        }
        approval.ApprovalId = Guid.NewGuid();
        approval.CustomerId = contact.CustomerId;
        approval.ContactId = contact.Id;
        approval.IsPrimary = primary;
        approval.ApprovedAt = now;
        return null;
    }

    private static Task<IResult> ReadApprovedProspectConversion(ServiceDb db, Guid tenantId, Guid requestId, HttpContext http,
        CancellationToken ct) => UseErpExchange(db, tenantId, requestId, http, ct, async caller =>
    {
        var approval = await ReadProspectApproval(db, tenantId, requestId, caller.InstallationId, ct);
        return approval is null ? ApiProblem.NotFound() : Results.Ok(new
        {
            approval.Approval.ApprovalId,
            approval.CustomerNumber,
            approval.ContactReference,
            role = approval.Approval.IsPrimary ? "primary" : "contact",
            disposition = approval.Approval.CompletedAt is null ? "approved" : "converted"
        });
    }, recordSynchronization: false);

    private static Task<IResult> CompleteProspectConversion(ServiceDb db, Guid tenantId, Guid requestId, ProspectConversionCommand body,
        HttpContext http, IConfiguration config, CancellationToken ct) =>
        UseErpExchange(db, tenantId, requestId, http, ct, async caller =>
        {
            if (body.ApprovalId == Guid.Empty || body.ExternalReference is not { } reference || !ValidExternalId(reference))
                return InvalidErpInput("Supply the company approval ID and acknowledged request reference.");
            var approved = await ReadProspectApproval(db, tenantId, requestId, caller.InstallationId, ct);
            if (approved is null) return ApiProblem.NotFound();
            var approval = approved.Approval;
            if (approval.ApprovalId != body.ApprovalId || approved.RequestReference != reference)
                return ErpExchangeConflict("prospect_approval_conflict", "The approval or request reference is no longer current.");
            if (approval.CompletedAt is not null) return Results.Ok(new { requestId, disposition = "duplicate" });

            var request = await db.Requests.SingleAsync(r => r.TenantId == tenantId && r.Id == requestId, ct);
            var contact = await db.Set<ErpContact>().FindAsync([tenantId, approval.CustomerId, approval.ContactId], ct);
            if (request is not { ProspectState: "accepted", ProspectForwardedAt: not null } ||
                !approved.CustomerActive || contact is not { Active: true, SourceRevision: > 0 } ||
                !await VerifiedProspectMatches(db, request, contact, ct) ||
                !approval.IsPrimary && !ErpOnboarding.CompanyOption(config, caller.CompanyId, "AllowAdditionalContacts") ||
                await ProspectGrantConflict(db, request, contact, approval.IsPrimary, ct))
                return ErpExchangeConflict("prospect_grant_conflict", "The approved customer contact is no longer eligible.");

            var grants = db.Set<ErpCustomerGrant>();
            if (!await grants.AnyAsync(g => g.TenantId == tenantId && g.CustomerId == approval.CustomerId &&
                g.SubjectKey == request.CustomerKey && g.RevokedAt == null, ct))
                grants.Add(new(caller.CompanyId, tenantId, approval.CustomerId, request.CustomerKey!, approval.ContactId, null)
                    { IsPrimary = approval.IsPrimary });

            approval.CompletedAt = DateTimeOffset.UtcNow;
            request.ProspectState = "converted";
            request.Revision++;
            Workflow.Record(db, request, new(ErpInstallationActor(caller.InstallationId), null), "erp.prospect.converted");
            return Results.Ok(new { requestId, disposition = "converted" });
        }, recordSynchronization: false);

    private static Task<ProspectApproval?> ReadProspectApproval(ServiceDb db, Guid tenant, Guid request, Guid installation,
        CancellationToken ct) => (
        from approval in db.Set<ErpProspectConversion>()
        join receipt in db.Set<ErpRequestReceipt>().AsNoTracking() on new { approval.TenantId, approval.RequestId }
            equals new { receipt.TenantId, receipt.RequestId }
        join customer in db.Set<ErpCustomer>().AsNoTracking() on new { approval.TenantId, approval.CustomerId }
            equals new { customer.TenantId, CustomerId = customer.Id }
        join contact in db.Set<ErpContact>().AsNoTracking() on new { approval.TenantId, approval.CustomerId, approval.ContactId }
            equals new { contact.TenantId, contact.CustomerId, ContactId = contact.Id }
        where approval.TenantId == tenant && approval.RequestId == request && receipt.InstallationId == installation
        select new ProspectApproval(approval, receipt.ExternalReference, customer.ExternalNumber, contact.ExternalId,
            customer.Active && customer.SourceRevision > 0)).SingleOrDefaultAsync(ct);

    private static async Task<bool> VerifiedProspectMatches(ServiceDb db, ServiceRequest request, ErpContact contact, CancellationToken ct)
    {
        if (request.CustomerKey is null || NativeIdentity.NormalizeEmail(contact.Email) != request.ContactEmail) return false;
        var id = await db.NativeAccounts.AsNoTracking().Where(a => a.Email == request.ContactEmail && !a.Workforce && a.VerifiedAt != null)
            .Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
        return id is { } account && Actor.SubjectKey(NativeIdentity.Issuer, account.ToString("D")) == request.CustomerKey;
    }

    private static Task<bool> ProspectGrantConflict(ServiceDb db, ServiceRequest request, ErpContact contact, bool primary, CancellationToken ct)
        => db.Set<ErpCustomerGrant>().AnyAsync(g => g.TenantId == request.TenantId &&
            (g.SubjectKey == request.CustomerKey && (g.CustomerId == contact.CustomerId &&
                (g.RevokedAt != null || g.ContactId != contact.Id || g.IsPrimary != primary) ||
                g.CustomerId != contact.CustomerId && g.RevokedAt == null) ||
             g.SubjectKey != request.CustomerKey && g.RevokedAt == null && g.CustomerId == contact.CustomerId &&
                (g.ContactId == contact.Id || primary && g.IsPrimary)), ct);

    private sealed record ProspectApproval(ErpProspectConversion Approval, string RequestReference, string CustomerNumber,
        string ContactReference, bool CustomerActive);
    private sealed record ProspectConversionCommand(Guid ApprovalId, string? ExternalReference);
}
