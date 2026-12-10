using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

internal static class ErpOnboarding
{
    public static bool Enabled(IConfiguration config) =>
        ErpAuthentication.Enabled(config) && NativeIdentity.Enabled(config) && config.GetValue<bool>("Erp:Onboarding:Enabled");
    public static bool StaffEnabled(IConfiguration config) => Enabled(config) && config.GetValue<bool>("Erp:Onboarding:StaffLaunch");
    public static bool CompanyOption(IConfiguration config, Guid company, string option) =>
        config.GetValue<bool?>($"Erp:Onboarding:Companies:{company:D}:{option}") ?? config.GetValue<bool>($"Erp:Onboarding:{option}");
    public static Uri? MailBase(IConfiguration config) =>
        Uri.TryCreate(config["PublicBaseUrl"], UriKind.Absolute, out var url) && url.Scheme == "https" &&
        url.UserInfo.Length == 0 && (NativeIdentity.MailHeld(config) || !string.IsNullOrWhiteSpace(config["Mail:Host"])) ? url : null;
    public static byte[]? LinkDigest(string? code) => code is { Length: 64 } && code.All(Uri.IsHexDigit)
        ? SHA256.HashData(Convert.FromHexString(code)) : null;
}

public static partial class Endpoints
{
    private static void MapErpCustomerOnboarding(RouteGroupBuilder portal)
    {
        var customers = portal.MapGroup("/erp-customers").RequireRateLimiting("invitations")
            .WithMetadata(new RequestSizeLimitAttribute(4096));
        customers.MapGet("", ReadCustomerOnboarding);
        customers.MapGet("/tenants", ReadCustomerTenants);
        customers.MapPost("/invitations", InviteErpCustomerFromPortal);
        customers.MapPost("/invitations/{id:guid}/revoke", RevokeErpCustomerFromPortal);
        customers.MapPost("/invitations/{id:guid}/accept", AcceptErpCustomerInvite);
        customers.MapPost("/{customerId:guid}/contacts/{contactId:guid}/revoke", RevokeCustomerGrant);
        portal.MapPost("/erp-launch/{id:guid}/accept", AcceptErpStaffLaunch).RequireRateLimiting("invitations")
            .WithMetadata(new RequestSizeLimitAttribute(1024));
    }

    private static void MapErpOnboardingMachine(RouteGroupBuilder tenant)
    {
        var users = tenant.MapGroup("").RequireAuthorization(ErpAuthentication.UserScope);
        users.MapPost("/customer-invitations", InviteErpCustomerFromInstallation);
        users.MapPost("/customer-invitations/{id:guid}/revoke", RevokeErpCustomerFromInstallation);
        users.MapPost("/staff-launches", IssueErpStaffLaunch);
        users.MapPost("/staff-users/revoke", RevokeErpStaffUser);
    }

    private static Task<IResult> InviteErpCustomerFromInstallation(ServiceDb db, Guid tenantId, CustomerInvitation body,
        HttpContext http, IConfiguration config, IDataProtectionProvider protection, CancellationToken ct) => !ErpOnboarding.Enabled(config)
        ? Task.FromResult(ApiProblem.NotFound())
        : UseErpExchange(db, tenantId, null, http, ct, async caller =>
            await CreateErpCustomerInvite(db, await db.Tenants.SingleAsync(x => x.Id == tenantId, ct), body,
                ErpInstallationActor(caller.InstallationId), null, config, protection, ct), recordSynchronization: false);

    private static Task<IResult> RevokeErpCustomerFromInstallation(ServiceDb db, Guid tenantId, Guid id, HttpContext http,
        IConfiguration config, CancellationToken ct) => !ErpOnboarding.Enabled(config) ? Task.FromResult(ApiProblem.NotFound())
        : UseErpExchange(db, tenantId, null, http, ct, caller => RevokeErpCustomerInvite(db, tenantId, id,
            ErpInstallationActor(caller.InstallationId), null, ct), recordSynchronization: false);

    private static Task<IResult> InviteErpCustomerFromPortal(ServiceDb db, string slug, CustomerInvitation body, HttpContext http,
        IConfiguration config, IDataProtectionProvider protection, CancellationToken ct) => UseCustomerOnboarding(db, slug, http, config, ct,
        (tenant, actor, primary) => CreateErpCustomerInvite(db, tenant, body, actor.Key, primary, config, protection, ct));

    private static Task<IResult> RevokeErpCustomerFromPortal(ServiceDb db, string slug, Guid id, HttpContext http,
        IConfiguration config, CancellationToken ct) => UseCustomerOnboarding(db, slug, http, config, ct,
        (tenant, actor, primary) => RevokeErpCustomerInvite(db, tenant.Id, id, actor.Key, primary, ct));

    private static Task<IResult> RevokeCustomerGrant(ServiceDb db, string slug, Guid customerId, Guid contactId, HttpContext http,
        IConfiguration config, CancellationToken ct) => UseCustomerOnboarding(db, slug, http, config, ct, async (tenant, actor, primary) =>
    {
        if (primary is not null && primary != customerId) return ApiProblem.NotFound();
        var grants = await db.Set<ErpCustomerGrant>().Where(x => x.TenantId == tenant.Id && x.CustomerId == customerId &&
            x.ContactId == contactId && x.RevokedAt == null && (primary == null || !x.IsPrimary)).ToArrayAsync(ct);
        foreach (var grant in grants) grant.RevokedAt = DateTimeOffset.UtcNow;
        if (grants.Length != 0) db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor.Key, "erp.customer.grant.revoked", contactId, DateTimeOffset.UtcNow));
        return Results.NoContent();
    });

    private static async Task<IResult> UseCustomerOnboarding(ServiceDb db, string slug, HttpContext http, IConfiguration config,
        CancellationToken ct, Func<Tenant, Actor, Guid?, Task<IResult>> workflow)
    {
        if (!ErpOnboarding.Enabled(config) || await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } tenant)
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await LockFeaturePolicy(db, slug, ct);
        await LockCompanyForOperation(db, tenant.CompanyId, ct);
        await Lock(db, $"{tenant.Id}:erp-exchange", ct);
        if (await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } current ||
            !await db.Set<ErpTenantLink>().AnyAsync(x => x.TenantId == tenant.Id, ct)) return ApiProblem.NotFound();
        var actor = await Actor.Read(db, current, http, ct);
        var primary = actor.Membership?.Role == "admin" ? null : actor.PrimaryCustomer;
        if (actor.Membership?.Role != "admin" && (primary is null ||
            !ErpOnboarding.CompanyOption(config, current.CompanyId, "AllowDelegation"))) return ApiProblem.Denied();
        var result = await workflow(current, actor, primary);
        if (result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 })
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        return result;
    }

    private static async Task<IResult> CreateErpCustomerInvite(ServiceDb db, Tenant tenant, CustomerInvitation body, string actor,
        Guid? primary, IConfiguration config, IDataProtectionProvider protection, CancellationToken ct, ErpSelfRegistration? registration = null)
    {
        if (body.IsPrimary is not { } invitePrimary || body.CustomerNumber is not { } number || !ValidExternalId(number) ||
            body.ContactReference is not { } reference || !ValidExternalId(reference)) return InvalidErpInput("Supply a customer, contact and explicit access level.");
        if (!invitePrimary && !ErpOnboarding.CompanyOption(config, tenant.CompanyId, "AllowAdditionalContacts")) return ApiProblem.Denied();
        if (ErpOnboarding.MailBase(config) is not { } publicBase) return ApiProblem.Error(503, "mail_unavailable", "Einladungen per E-Mail sind derzeit nicht verfügbar.");
        var customer = await db.Set<ErpCustomer>().AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == tenant.Id &&
            x.ExternalNumber == number && x.Active && x.SourceRevision > 0, ct);
        if (customer is null || primary is not null && (primary != customer.Id || invitePrimary)) return ApiProblem.NotFound();
        var contact = await db.Set<ErpContact>().AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == tenant.Id &&
            x.CustomerId == customer.Id && x.ExternalId == reference && x.Active && x.SourceRevision > 0, ct);
        if (contact is null || NativeIdentity.NormalizeEmail(contact.Email) is not { } email) return ApiProblem.NotFound();
        var grants = db.Set<ErpCustomerGrant>();
        if (await grants.AnyAsync(x => x.TenantId == tenant.Id && x.CustomerId == customer.Id && x.RevokedAt == null &&
            (x.ContactId == contact.Id || invitePrimary && x.IsPrimary), ct))
            return ErpExchangeConflict("customer_grant_exists", "This contact or primary position already has a grant.");
        var now = DateTimeOffset.UtcNow;
        var invites = db.Set<ErpCustomerInvite>();
        var previous = await invites.SingleOrDefaultAsync(x => x.TenantId == tenant.Id && x.CustomerId == customer.Id &&
            x.ContactId == contact.Id && x.UsedAt == null && x.RevokedAt == null, ct);
        if (previous is not null)
        {
            if (previous.ExpiresAt > now && (!body.Resend || previous.IssuedAt > now.AddMinutes(-2)))
                return ErpExchangeConflict("customer_invite_pending", "An invitation is already pending or was sent recently.");
            if (primary is not null && previous.IsPrimary) return ApiProblem.NotFound();
            previous.RevokedAt = now;
            await db.SaveChangesAsync(ct);
        }
        var secret = RandomNumberGenerator.GetBytes(32);
        var invite = new ErpCustomerInvite(tenant.Id, Guid.NewGuid(), tenant.CompanyId, customer.Id, contact.Id, email,
            invitePrimary, primary is null ? null : actor, SHA256.HashData(secret), now, now.AddHours(48));
        invites.Add(invite);
        if (registration is not null) registration.InvitationId = invite.Id;
        var url = new Uri(publicBase, $"/unternehmen/{tenant.Slug}/kundeneinladung/{invite.Id:D}#{Convert.ToHexStringLower(secret)}");
        Workflow.QueueMail(db, tenant.Id, protection, email, "Einladung zum TaskService-Kundenportal",
            $"Öffnen Sie diesen einmaligen Link: {url}", NativeIdentity.MailHeld(config));
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor, previous is null ? "erp.customer.invite.created" : "erp.customer.invite.resent", invite.Id, now));
        return Results.Json(new { invite.Id, invite.ExpiresAt }, statusCode: 201);
    }

    private static async Task<IResult> RevokeErpCustomerInvite(ServiceDb db, Guid tenant, Guid id, string actor,
        Guid? primary, CancellationToken ct)
    {
        var invite = await db.Set<ErpCustomerInvite>().FindAsync([tenant, id], ct);
        if (invite is null || invite.UsedAt is not null || primary is not null && (invite.CustomerId != primary || invite.IsPrimary))
            return ApiProblem.NotFound();
        if (invite.RevokedAt is null)
        {
            invite.RevokedAt = DateTimeOffset.UtcNow;
            db.Audit.Add(new(tenant, Guid.NewGuid(), actor, "erp.customer.invite.revoked", id, invite.RevokedAt.Value));
        }
        return Results.NoContent();
    }

    private static async Task<IResult> AcceptErpCustomerInvite(ServiceDb db, string slug, Guid id, CustomerInviteAcceptance body,
        HttpContext http, IConfiguration config, CancellationToken ct)
    {
        if (!ErpOnboarding.Enabled(config) || !http.Request.IsHttps || ErpOnboarding.LinkDigest(body.Token) is not { } digest ||
            await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await LockFeaturePolicy(db, slug, ct);
        await LockCompanyForOperation(db, tenant.CompanyId, ct);
        await Lock(db, $"{tenant.Id}:erp-exchange", ct);
        if (await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } current || current.Id != tenant.Id)
            return ApiProblem.NotFound();
        var invite = await db.Set<ErpCustomerInvite>().FindAsync([tenant.Id, id], ct);
        var now = DateTimeOffset.UtcNow;
        if (invite is not { UsedAt: null, RevokedAt: null } || invite.ExpiresAt <= now || invite.CompanyId != current.CompanyId ||
            !CryptographicOperations.FixedTimeEquals(invite.Digest, digest) ||
            !invite.IsPrimary && !ErpOnboarding.CompanyOption(config, tenant.CompanyId, "AllowAdditionalContacts")) return ApiProblem.NotFound();
        if (await db.Set<ErpSelfRegistration>().AnyAsync(r => r.TenantId == tenant.Id && r.InvitationId == id, ct) &&
            !await RegistrationIsOpen(db, current, config, ct)) return ApiProblem.NotFound();
        if (invite.DelegatedBy is { } delegator && (!ErpOnboarding.CompanyOption(config, tenant.CompanyId, "AllowDelegation") ||
            !await ErpCustomerAccess.ActiveGrants(db, current, delegator).AnyAsync(x => x.CustomerId == invite.CustomerId && x.IsPrimary, ct)))
            return ApiProblem.NotFound();
        var contact = await db.Set<ErpContact>().AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == tenant.Id &&
            x.CustomerId == invite.CustomerId && x.Id == invite.ContactId && x.Active && x.SourceRevision > 0, ct);
        if (contact is null || NativeIdentity.NormalizeEmail(contact.Email) != invite.Email ||
            !await db.Set<ErpCustomer>().AnyAsync(x => x.TenantId == tenant.Id && x.Id == invite.CustomerId && x.Active && x.SourceRevision > 0, ct))
            return ApiProblem.NotFound();
        await Lock(db, $"erp-email:{invite.Email}", ct);
        var accounts = await db.NativeAccounts.FromSqlInterpolated($"SELECT * FROM ts.native_accounts WHERE email={invite.Email} FOR UPDATE").ToListAsync(ct);
        var account = accounts.SingleOrDefault();
        var signedIn = NativeIdentity.CustomerSubject(http.User);
        if (account is not null && (account.Workforce || account.Id != signedIn) || account is null && signedIn is not null)
            return ErpExchangeConflict("customer_invite_sign_in", "Melden Sie sich mit dem eingeladenen Kundenkonto an.");
        var grants = db.Set<ErpCustomerGrant>();
        var subject = Actor.SubjectKey(NativeIdentity.Issuer, (account?.Id ?? Guid.NewGuid()).ToString("D"));
        var existingGrant = account is null ? null : await grants.FindAsync([tenant.Id, invite.CustomerId, subject], ct);
        if (existingGrant is not null && (existingGrant.ContactId != contact.Id || existingGrant.IsPrimary != invite.IsPrimary) ||
            await grants.AnyAsync(x => x.TenantId == tenant.Id && x.RevokedAt == null && (x.SubjectKey == subject ||
                x.CustomerId == invite.CustomerId && (x.ContactId == contact.Id || invite.IsPrimary && x.IsPrimary)), ct))
            return ErpExchangeConflict("customer_grant_exists", "Für dieses Konto oder diesen Kontakt besteht bereits eine Zuordnung.");
        if (account is null)
        {
            if (!NativeIdentity.ValidPassword(body.Password)) return ApiProblem.Error(422, "customer_invite_password", "Lege ein Passwort mit 12 bis 128 Zeichen fest.");
            if (!NativeIdentity.TryHashCustomerPassword(invite.Email, body.Password!, out account)) return Results.StatusCode(429);
            var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO ts.native_accounts (id,email,password_hash) VALUES ({account.Id},{account.Email},{account.PasswordHash})
                ON CONFLICT (email) DO NOTHING
                """, ct);
            if (inserted != 1) return ErpExchangeConflict("customer_invite_sign_in", "Melden Sie sich mit dem eingeladenen Kundenkonto an.");
            subject = Actor.SubjectKey(NativeIdentity.Issuer, account.Id.ToString("D"));
        }
        var session = new NativeSession(Guid.NewGuid(), account.Id, false, now.AddHours(4));
        await db.NativeAccounts.Where(x => x.Id == account.Id && x.VerifiedAt == null).ExecuteUpdateAsync(set => set
            .SetProperty(x => x.VerifiedAt, now).SetProperty(x => x.MailTenantId, tenant.Id), ct);
        db.NativeSessions.Add(session);
        if (existingGrant is null)
            grants.Add(new(tenant.CompanyId, tenant.Id, invite.CustomerId, subject, contact.Id, null) { IsPrimary = invite.IsPrimary });
        else existingGrant.RevokedAt = null;
        invite.UsedAt = now;
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), subject, "erp.customer.invite.accepted", invite.Id, now));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        account.VerifiedAt ??= now;
        await NativeIdentity.SignIn(http, account, session);
        return Results.NoContent();
    }

    private static Task<IResult> ReadCustomerOnboarding(ServiceDb db, string slug, HttpContext http, IConfiguration config,
        CancellationToken ct) => UseCustomerOnboarding(db, slug, http, config, ct, async (tenant, _, primary) =>
    {
        var customers = await db.Set<ErpCustomer>().AsNoTracking().Where(x => x.TenantId == tenant.Id && x.Active &&
            x.SourceRevision > 0 && (primary == null || x.Id == primary)).OrderBy(x => x.ExternalNumber).Take(50)
            .Select(x => new { x.Id, x.ExternalNumber, x.Name }).ToArrayAsync(ct);
        var ids = customers.Select(x => x.Id).ToArray();
        var contacts = await db.Set<ErpContact>().AsNoTracking().Where(x => x.TenantId == tenant.Id && ids.Contains(x.CustomerId) &&
            x.Active && x.SourceRevision > 0 && x.Email != null).OrderBy(x => x.ExternalId).Take(200)
            .Select(x => new { x.Id, x.CustomerId, x.ExternalId, x.Name }).ToArrayAsync(ct);
        var invites = await db.Set<ErpCustomerInvite>().AsNoTracking().Where(x => x.TenantId == tenant.Id && ids.Contains(x.CustomerId) &&
            x.UsedAt == null && x.RevokedAt == null && (primary == null || !x.IsPrimary)).OrderByDescending(x => x.IssuedAt).Take(100)
            .Select(x => new { x.Id, x.ContactId, x.ExpiresAt, x.IsPrimary }).ToArrayAsync(ct);
        var grants = await db.Set<ErpCustomerGrant>().AsNoTracking().Where(x => x.TenantId == tenant.Id && ids.Contains(x.CustomerId) &&
            x.RevokedAt == null && x.ContactId != null).Select(x => new { x.ContactId, x.IsPrimary }).ToArrayAsync(ct);
        return Results.Ok(new { customers, contacts, invitations = invites, grants, canSetPrimary = primary is null,
            additionalContacts = ErpOnboarding.CompanyOption(config, tenant.CompanyId, "AllowAdditionalContacts") });
    });

    private static async Task<IResult> ReadCustomerTenants(ServiceDb db, string slug, HttpContext http, IConfiguration config, CancellationToken ct)
    {
        if (http.User.HasClaim(claim => claim.Type == DemoPresentation.TenantClaim) ||
            !ErpOnboarding.Enabled(config) || NativeIdentity.CustomerSubject(http.User) is null || Actor.Subject(http.User) is not { } subject ||
            await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } current ||
            !ErpOnboarding.CompanyOption(config, current.CompanyId, "AllowTenantSwitching")) return ApiProblem.NotFound();
        await using (var tx = await db.ForTenant(current.Id, ct))
            if (!await ErpCustomerAccess.ActiveGrants(db, current, subject).AnyAsync(ct)) return ApiProblem.NotFound();
        var candidates = await db.ActiveTenants.AsNoTracking().Where(x => x.CompanyId == current.CompanyId)
            .OrderBy(x => x.Slug).ToArrayAsync(ct);
        var allowed = new List<object>();
        foreach (var tenant in candidates)
        {
            await using var tx = await db.ForTenant(tenant.Id, ct);
            if (await ErpCustomerAccess.ActiveGrants(db, tenant, subject).AnyAsync(ct))
                allowed.Add(new { tenant.Slug, tenant.Name });
        }
        return Results.Ok(allowed);
    }

    private sealed record CustomerInvitation(string? CustomerNumber, string? ContactReference, bool? IsPrimary, bool Resend = false);
    private sealed record CustomerInviteAcceptance(string? Token, string? Password);
}
