using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static void MapErpSelfRegistration(RouteGroupBuilder portal)
    {
        var registration = portal.MapGroup("/erp-self-registration")
            .WithMetadata(new RequestSizeLimitAttribute(2048));
        registration.MapPost("", StartErpSelfRegistration).RequireRateLimiting("erp-self-registration");
        registration.MapPost("/{id:guid}/verify", VerifyErpSelfRegistration).RequireRateLimiting("erp-self-registration");
        registration.MapGet("/pending", ReadErpSelfRegistrations).RequireRateLimiting("invitations");
        registration.MapPost("/{id:guid}/decision", DecideErpSelfRegistration).RequireRateLimiting("invitations");
    }

    private static async Task<Tenant?> FindRegistrationTenant(ServiceDb db, string slug, HttpContext http,
        IConfiguration config, CancellationToken ct)
    {
        PrivateErpResponse(http);
        return http.Request.IsHttps && await FindTenant(db, slug, ct) is { } tenant && RegistrationAvailable(config, tenant)
            ? tenant : null;
    }

    private static async Task<bool> RegistrationIsOpen(ServiceDb db, Tenant tenant, IConfiguration config, CancellationToken ct) =>
        RegistrationAvailable(config, tenant) && (await ReadVisibility(db, tenant, ct)).SelfRegistration &&
        await db.Set<ErpTenantLink>().AnyAsync(link => link.TenantId == tenant.Id && link.CompanyId == tenant.CompanyId, ct);

    private static async Task<IResult> StartErpSelfRegistration(ServiceDb db, string slug, RegistrationStart body, HttpContext http,
        IConfiguration config, IDataProtectionProvider protection, CancellationToken ct)
    {
        if (await FindRegistrationTenant(db, slug, http, config, ct) is not { } tenant) return ApiProblem.NotFound();
        if (body.CustomerNumber is not { } number || !ValidExternalId(number) || NativeIdentity.NormalizeEmail(body.Email) is not { } email)
            return ApiProblem.Error(422, "invalid_self_registration", "Gib eine gültige Kundennummer und E-Mail-Adresse ein.");

        await using var tx = await db.ForTenant(tenant.Id, ct);
        await LockRegistration(db, tenant, ct);
        if (await FindTenant(db, slug, ct) is not { } current || current.Id != tenant.Id ||
            !await RegistrationIsOpen(db, current, config, ct) || ErpOnboarding.MailBase(config) is not { } publicBase)
            return ApiProblem.NotFound();

        var now = DateTimeOffset.UtcNow;
        var requests = db.Set<ErpSelfRegistration>().Where(r => r.TenantId == tenant.Id);
        var expired = await requests.Where(r => r.ExpiresAt < now.AddDays(-30)).OrderBy(r => r.ExpiresAt)
            .Select(r => r.Id).Take(100).ToArrayAsync(ct);
        if (expired.Length != 0) await requests.Where(r => expired.Contains(r.Id)).ExecuteDeleteAsync(ct);

        var matches = await (
            from customer in db.Set<ErpCustomer>().AsNoTracking()
            join contact in db.Set<ErpContact>().AsNoTracking() on new { customer.TenantId, CustomerId = customer.Id }
                equals new { contact.TenantId, contact.CustomerId }
            where customer.TenantId == tenant.Id && customer.ExternalNumber == number && customer.Active &&
                customer.SourceRevision > 0 && contact.Active && contact.SourceRevision > 0 &&
                contact.Email != null && contact.Email.ToLower() == email
            select new { CustomerId = customer.Id, ContactId = contact.Id }).Take(2).ToArrayAsync(ct);
        if (matches.Length == 1)
        {
            var match = matches[0];
            var recent = requests.Where(r => r.IssuedAt > now.AddDays(-1));
            var alreadyGranted = await db.Set<ErpCustomerGrant>().AnyAsync(g => g.TenantId == tenant.Id &&
                g.CustomerId == match.CustomerId && g.ContactId == match.ContactId && g.RevokedAt == null, ct);
            if (!alreadyGranted && await recent.CountAsync(ct) < 100 &&
                await recent.CountAsync(r => r.Email == email, ct) < 3 &&
                !await requests.AnyAsync(r => r.ContactId == match.ContactId && r.DecidedAt == null &&
                    (r.IssuedAt > now.AddMinutes(-30) || r.VerifiedAt != null && r.ExpiresAt > now), ct))
            {
                var secret = RandomNumberGenerator.GetBytes(32);
                var request = new ErpSelfRegistration(tenant.Id, Guid.NewGuid(), match.CustomerId, match.ContactId,
                    email, SHA256.HashData(secret), now, now.AddDays(7));
                db.Add(request);
                var url = new Uri(publicBase, $"/unternehmen/{tenant.Slug}/kundenregistrierung/{request.Id:D}#{Convert.ToHexStringLower(secret)}");
                Workflow.QueueMail(db, tenant.Id, protection, email, "E-Mail-Adresse für das Kundenportal bestätigen",
                    $"Bestätigen Sie Ihre Anfrage innerhalb von 30 Minuten: {url}", NativeIdentity.MailHeld(config));
                await db.SaveChangesAsync(ct);
            }
        }
        await tx.CommitAsync(ct);
        return Results.Accepted();
    }

    private static async Task<IResult> VerifyErpSelfRegistration(ServiceDb db, string slug, Guid id, RegistrationProof proof,
        HttpContext http, IConfiguration config, CancellationToken ct)
    {
        if (await FindRegistrationTenant(db, slug, http, config, ct) is not { } tenant ||
            ErpOnboarding.LinkDigest(proof.Token) is not { } digest) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await LockRegistration(db, tenant, ct);
        if (await FindTenant(db, slug, ct) is not { } current || current.Id != tenant.Id ||
            !await RegistrationIsOpen(db, current, config, ct)) return ApiProblem.NotFound();
        var request = await db.Set<ErpSelfRegistration>().FindAsync([tenant.Id, id], ct);
        var now = DateTimeOffset.UtcNow;
        if (request is not { VerifiedAt: null, DecidedAt: null } || request.IssuedAt.AddMinutes(30) <= now ||
            !CryptographicOperations.FixedTimeEquals(request.Digest, digest)) return ApiProblem.NotFound();

        request.VerifiedAt = now;
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), "erp-self-registration", "erp.registration.email_verified", id, now));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task LockRegistration(ServiceDb db, Tenant tenant, CancellationToken ct)
    {
        await LockFeaturePolicy(db, tenant.Slug, ct);
        await LockCompanyForOperation(db, tenant.CompanyId, ct);
        await Lock(db, $"{tenant.Id}:erp-exchange", ct);
    }

    private static async Task<IResult> ReadErpSelfRegistrations(ServiceDb db, string slug, HttpContext http, IConfiguration config,
        CancellationToken ct)
    {
        PrivateErpResponse(http);
        if (!http.Request.IsHttps) return ApiProblem.NotFound();
        return await UseCustomerOnboarding(db, slug, http, config, ct, async (tenant, actor, _) =>
        {
            if (!CanEditErpPortal(config, tenant, actor)) return ApiProblem.Denied();
            if (!await RegistrationIsOpen(db, tenant, config, ct)) return ApiProblem.NotFound();
            var now = DateTimeOffset.UtcNow;
            var rows = await (
                from request in db.Set<ErpSelfRegistration>().AsNoTracking()
                join customer in db.Set<ErpCustomer>().AsNoTracking() on new { request.TenantId, request.CustomerId }
                    equals new { customer.TenantId, CustomerId = customer.Id }
                join contact in db.Set<ErpContact>().AsNoTracking() on new { request.TenantId, request.CustomerId, request.ContactId }
                    equals new { contact.TenantId, contact.CustomerId, ContactId = contact.Id }
                where request.TenantId == tenant.Id && request.VerifiedAt != null && request.DecidedAt == null && request.ExpiresAt > now
                orderby request.VerifiedAt, request.Id
                select new { request.Id, request.Email, request.VerifiedAt, customer.ExternalNumber,
                    customerName = customer.Name, contactName = contact.Name }).Take(100).ToArrayAsync(ct);
            return Results.Ok(rows);
        });
    }

    private static async Task<IResult> DecideErpSelfRegistration(ServiceDb db, string slug, Guid id, RegistrationDecision body,
        HttpContext http, IConfiguration config, IDataProtectionProvider protection, CancellationToken ct)
    {
        PrivateErpResponse(http);
        if (!http.Request.IsHttps) return ApiProblem.NotFound();
        if (body.Decision is not ("primary" or "contact" or "decline"))
            return ApiProblem.Error(422, "invalid_registration_decision", "Wähle die freizugebende Rolle oder lehne die Anfrage ab.");
        return await UseCustomerOnboarding(db, slug, http, config, ct, async (tenant, actor, _) =>
        {
            if (!CanEditErpPortal(config, tenant, actor)) return ApiProblem.Denied();
            if (!await RegistrationIsOpen(db, tenant, config, ct)) return ApiProblem.NotFound();
            var request = await db.Set<ErpSelfRegistration>().FindAsync([tenant.Id, id], ct);
            var now = DateTimeOffset.UtcNow;
            if (request is not { VerifiedAt: not null, DecidedAt: null } || request.ExpiresAt <= now)
                return ApiProblem.NotFound();
            if (body.Decision != "decline")
            {
                var customer = await db.Set<ErpCustomer>().FindAsync([tenant.Id, request.CustomerId], ct);
                var contact = await db.Set<ErpContact>().FindAsync([tenant.Id, request.CustomerId, request.ContactId], ct);
                if (customer is not { Active: true, SourceRevision: > 0 } || contact is not { Active: true, SourceRevision: > 0 } ||
                    NativeIdentity.NormalizeEmail(contact.Email) != request.Email) return ApiProblem.NotFound();
                var result = await CreateErpCustomerInvite(db, tenant,
                    new(customer.ExternalNumber, contact.ExternalId, body.Decision == "primary"),
                    actor.Key, null, config, protection, ct, request);
                if (result is not IStatusCodeHttpResult { StatusCode: 201 }) return result;
            }
            request.DecidedAt = now;
            db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor.Key, body.Decision == "decline"
                ? "erp.registration.declined" : "erp.registration.approved", id, now));
            return Results.NoContent();
        });
    }

    private sealed record RegistrationStart(string? CustomerNumber, string? Email);
    private sealed record RegistrationProof(string? Token);
    private sealed record RegistrationDecision(string? Decision);
}
