using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static void MapErpAdministration(RouteGroupBuilder platform) =>
        MapErpCompanyAdministration(platform.MapGroup("/erp/companies"));

    private static void MapErpCompanyAdministration(RouteGroupBuilder companies)
    {
        companies.WithMetadata(new RequestSizeLimitAttribute(4096));
        companies.MapGet("", ListErpCompanies);
        companies.MapGet("/{id:guid}", ReadErpCompany);
        companies.MapPost("/{id:guid}/state", SetErpCompanyState);
        companies.MapPost("/{id:guid}/enrollments", IssueErpRegistrationCode);
        companies.MapPost("/{id:guid}/installations/{installationId:guid}/revoke-code", RevokeErpRegistrationCode);
        companies.MapPost("/{id:guid}/installations/{installationId:guid}/revoke", RevokeErpInstallation);
    }

    private static (string Actor, string? Scope)? ErpOperator(HttpContext http, IConfiguration config) =>
        http.User.Identity?.AuthenticationType == ErpAuthentication.Management &&
        http.User.FindFirst("management_scope")?.Value is { } scope && http.User.FindFirst("sub")?.Value is { } subject
            ? (Actor.SubjectKey("taskservice-erp-management", subject), scope)
            : Operator(http, config) is { } actor ? (actor, null) : null;

    private static IQueryable<Company> ErpCompanies(ServiceDb db, string? scope) =>
        db.Set<Company>().Where(company => (company.Edition == Editions.Erp || company.ExternalScope != null) &&
            (scope == null || company.ExternalScope == scope));

    private static ErpCompanySummary ErpCompanyView(Company company) =>
        new(company.Id, company.ExternalScope, company.ExternalReference, company.Edition, company.Active, company.Revision);

    private static async Task<IResult> ListErpCompanies(Guid? after, HttpContext http, IConfiguration config, CancellationToken ct)
    {
        if (!ErpAuthentication.Enabled(config)) return ApiProblem.NotFound();
        if (ErpOperator(http, config) is not { } caller) return ApiProblem.Denied();
        await using var db = OpenPlatform(config);
        if (db is null) return PlatformUnavailable();
        var query = ErpCompanies(db, caller.Scope).AsNoTracking();
        if (after is { } cursor) query = query.Where(company => company.Id.CompareTo(cursor) > 0);
        var companies = await query.OrderBy(company => company.Id).Take(51).Select(company => new
        {
            Company = company,
            PortalName = db.Tenants.IgnoreAutoIncludes().Where(tenant => tenant.CompanyId == company.Id)
                .OrderBy(tenant => tenant.Slug).Select(tenant => tenant.Name).FirstOrDefault()
        }).ToArrayAsync(ct);
        return Results.Ok(new
        {
            items = companies.Take(50).Select(row => ErpCompanyView(row.Company) with { PortalName = row.PortalName }),
            next = companies.Length == 51 ? companies[49].Company.Id : (Guid?)null
        });
    }

    private static async Task<IResult> CreateErpCompany(ErpCompanyCreation body, HttpContext http, IConfiguration config,
        CancellationToken ct)
    {
        if (ErpOperator(http, config) is not { Scope: { } scope } caller) return ApiProblem.Denied();
        if (body.ExternalReference is not { } reference || !ValidExternalId(reference))
            return InvalidErpInput("Supply a valid external company reference.");
        await using var db = OpenPlatform(config);
        if (db is null) return PlatformUnavailable();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await Lock(db, $"erp-external-company:{scope}:{reference}", ct);
        var existing = await ErpCompanies(db, scope).SingleOrDefaultAsync(company => company.ExternalReference == reference, ct);
        if (existing is not null) return Results.Ok(ErpCompanyView(existing));
        var company = new Company(Guid.NewGuid())
        {
            ExternalScope = scope, ExternalReference = reference, Edition = Editions.Erp, Active = false
        };
        db.Set<Company>().Add(company);
        RecordErpAudit(db, company.Id, caller.Actor, "erp.company.create");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/management/v1/companies/{company.Id:D}", ErpCompanyView(company));
    }

    private static async Task<IResult> ReadErpCompany(Guid id, Guid? afterInstallation, Guid? afterMapping,
        HttpContext http, IConfiguration config, CancellationToken ct)
    {
        if (!ErpAuthentication.Enabled(config)) return ApiProblem.NotFound();
        if (ErpOperator(http, config) is not { } caller) return ApiProblem.Denied();
        await using var db = OpenPlatform(config);
        if (db is null) return PlatformUnavailable();
        var company = await ErpCompanies(db, caller.Scope).AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
        if (company is null) return ApiProblem.NotFound();
        var installations = db.Set<ErpInstallation>().AsNoTracking().Where(i => i.CompanyId == id);
        if (afterInstallation is { } installationCursor)
            installations = installations.Where(i => i.Id.CompareTo(installationCursor) > 0);
        var rows = await (from installation in installations
            join credential in db.Set<ErpInstallationCredential>().AsNoTracking() on installation.Id equals credential.InstallationId into credentials
            from credential in credentials.DefaultIfEmpty()
            orderby installation.Id
            select new { installation.Id, installation.ExternalId, credential.RegisteredAt, credential.RevokedAt, credential.CodeExpiresAt })
            .Take(51).ToArrayAsync(ct);
        var links = db.Set<ErpTenantLink>().AsNoTracking().Where(link => link.CompanyId == id);
        if (afterMapping is { } mappingCursor) links = links.Where(link => link.TenantId.CompareTo(mappingCursor) > 0);
        var mappings = await (from link in links
            join tenant in db.Tenants.IgnoreAutoIncludes().AsNoTracking() on link.TenantId equals tenant.Id
            orderby link.TenantId
            select new { tenant.Id, tenant.Slug, tenant.Name, link.InstallationId, link.ExternalId }).Take(51).ToArrayAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var health = caller.Scope is null ? await db.Set<ErpTenantLink>().AsNoTracking()
            .Where(link => link.CompanyId == id)
            .Join(db.Set<ErpSyncStatus>().AsNoTracking(), link => link.TenantId, state => state.TenantId, (_, state) => state)
            .GroupBy(_ => 1).Select(states => new
            {
                lastSuccessAt = states.Max(state => state.LastSuccessAt),
                lastFailureAt = states.Max(state => state.LastFailureAt)
            }).SingleOrDefaultAsync(ct) : null;
        return Results.Ok(new
        {
            company = ErpCompanyView(company), health,
            installations = rows.Take(50).Select(row => new
            {
                row.Id, externalReference = row.ExternalId, row.RegisteredAt, row.RevokedAt,
                status = row.RevokedAt is not null ? "revoked" : row.RegisteredAt is not null ? "registered" : "unregistered",
                activeCodeExpiresAt = row.CodeExpiresAt > now ? row.CodeExpiresAt : null
            }),
            nextInstallation = rows.Length == 51 ? rows[49].Id : (Guid?)null,
            mappings = mappings.Take(50), nextMapping = mappings.Length == 51 ? mappings[49].Id : (Guid?)null
        });
    }

    private static Task<IResult> SetErpCompanyState(Guid id, ErpCompanyState body, HttpContext http,
        IConfiguration config, CancellationToken ct) => ChangeErpCompany(id, http, config, ct, (db, company, actor) =>
    {
        if (body.Active is not { } active || body.Revision < 1 || !ValidMultilineText(body.Reason, 500))
            return Task.FromResult(InvalidErpInput("Supply active, revision and a reason."));
        if (company.Revision != body.Revision)
            return Task.FromResult(ApiProblem.Error(412, "stale_company_revision", "Reload the company before changing its state."));
        if (company.Active != active)
        {
            company.Active = active;
            company.Revision++;
            RecordErpAudit(db, company.Id, actor, active ? "erp.company.activate" : "erp.company.suspend", reason: body.Reason!.Trim());
        }
        return Task.FromResult(Results.Ok(ErpCompanyView(company)));
    });

    private static Task<IResult> IssueErpRegistrationCode(Guid id, ErpEnrollment body, HttpContext http,
        IConfiguration config, CancellationToken ct) => ChangeErpCompany(id, http, config, ct, async (db, company, actor) =>
    {
        if (body.InstallationReference is not { } reference || !ValidExternalId(reference))
            return InvalidErpInput("Supply a valid installation reference.");
        if (!company.Active || company.Edition != Editions.Erp)
            return ApiProblem.Error(409, "company_unavailable", "An active ERP Edition company is required.");
        var installations = db.Set<ErpInstallation>();
        var installation = await installations.SingleOrDefaultAsync(i => i.CompanyId == company.Id && i.ExternalId == reference, ct);
        var credentials = db.Set<ErpInstallationCredential>();
        var credential = installation is null ? null : await credentials.FindAsync([installation.Id], ct);
        if (credential?.RevokedAt is not null || body.ReplaceKey != (credential?.PublicKey is not null))
            return ApiProblem.Error(409, "invalid_enrollment_state", "Select an eligible installation and enrollment operation.");
        if (installation is null)
        {
            installation = new(Guid.NewGuid(), company.Id, reference);
            installations.Add(installation);
            // Phase 2 owns the installation identity. Persist that row before its credential.
            await db.SaveChangesAsync(ct);
        }
        if (credential is null)
        {
            credential = new() { InstallationId = installation.Id };
            credentials.Add(credential);
        }
        var code = RandomNumberGenerator.GetBytes(32);
        var reissued = credential.CodeDigest is not null;
        credential.CodeDigest = SHA256.HashData(code);
        var expiry = DateTimeOffset.UtcNow.AddMinutes(15);
        credential.CodeExpiresAt = expiry;
        RecordErpAudit(db, company.Id, actor, reissued ? "erp.code.regenerate" : body.ReplaceKey ? "erp.key.authorize" : "erp.code.issue", installation.Id);
        return Results.Ok(new { installationId = installation.Id, code = WebEncoders.Base64UrlEncode(code), expiresAt = expiry });
    });

    private static Task<IResult> RevokeErpRegistrationCode(Guid id, Guid installationId, HttpContext http,
        IConfiguration config, CancellationToken ct) => RevokeErpCredential(id, installationId, codeOnly: true, http, config, ct);

    private static Task<IResult> RevokeErpInstallation(Guid id, Guid installationId, HttpContext http,
        IConfiguration config, CancellationToken ct) => RevokeErpCredential(id, installationId, codeOnly: false, http, config, ct);

    private static Task<IResult> RevokeErpCredential(Guid id, Guid installationId, bool codeOnly, HttpContext http,
        IConfiguration config, CancellationToken ct) => ChangeErpCompany(id, http, config, ct, async (db, company, actor) =>
    {
        if (!await db.Set<ErpInstallation>().AnyAsync(i => i.CompanyId == company.Id && i.Id == installationId, ct))
            return ApiProblem.NotFound();
        var credentials = db.Set<ErpInstallationCredential>();
        var credential = await credentials.FindAsync([installationId], ct);
        if (codeOnly ? credential?.CodeDigest is null : credential?.RevokedAt is not null) return Results.NoContent();
        if (credential is null)
        {
            credential = new() { InstallationId = installationId };
            credentials.Add(credential);
        }
        credential.ClearCode();
        if (!codeOnly)
        {
            credential.RevokedAt = DateTimeOffset.UtcNow;
            credential.PublicKey = null;
        }
        RecordErpAudit(db, company.Id, actor, codeOnly ? "erp.code.revoke" : "erp.installation.revoke", installationId);
        return Results.NoContent();
    });

    private static async Task<IResult> ChangeErpCompany(Guid id, HttpContext http, IConfiguration config, CancellationToken ct,
        Func<ServiceDb, Company, string, Task<IResult>> change)
    {
        if (!ErpAuthentication.Enabled(config)) return ApiProblem.NotFound();
        if (ErpOperator(http, config) is not { } caller) return ApiProblem.Denied();
        await using var db = OpenPlatform(config);
        if (db is null) return PlatformUnavailable();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockCompany(db, id, ct);
        var company = await ErpCompanies(db, caller.Scope).SingleOrDefaultAsync(c => c.Id == id, ct);
        if (company is null) return ApiProblem.NotFound();
        var result = await change(db, company, caller.Actor);
        if (result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 })
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        return result;
    }

    private static void RecordErpAudit(ServiceDb db, Guid companyId, string actor, string action, Guid? targetId = null, string? reason = null) =>
        db.PlatformAudit.Add(new(Guid.NewGuid(), null, actor, action, reason, DateTimeOffset.UtcNow, companyId, targetId));

    private static IResult InvalidErpInput(string detail) => ApiProblem.Error(422, "invalid_erp_input", detail);

    private sealed record ErpCompanyCreation(string? ExternalReference);
    private sealed record ErpCompanyState(bool? Active, int Revision, string? Reason);
    private sealed record ErpEnrollment(string? InstallationReference, bool ReplaceKey);
    private sealed record ErpCompanySummary(Guid Id, string? ExternalScope, string? ExternalReference, string Edition, bool Active, int Revision,
        string? PortalName = null);
}
