using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static void MapErpApi(WebApplication app)
    {
        var management = app.MapGroup("/api/management/v1/companies")
            .RequireAuthorization(ErpAuthentication.Management).RequireRateLimiting("erp-api");
        MapErpCompanyAdministration(management);
        management.MapPost("", CreateErpCompany);

        var erp = app.MapGroup("/api/erp/v1").WithMetadata(new RequestSizeLimitAttribute(4096))
            .AddEndpointFilter((context, next) => context.HttpContext.Request.IsHttps
                ? next(context) : ValueTask.FromResult<object?>(ApiProblem.NotFound()));
        erp.MapPost("/register", RegisterErpInstallation).RequireRateLimiting("erp-register");
        erp.MapPost("/token", AuthenticateErpInstallation).RequireRateLimiting("erp-proof");
        var tenants = erp.MapGroup("/tenants").RequireAuthorization(ErpAuthentication.Access).RequireRateLimiting("erp-api");
        tenants.MapPost("", ProvisionErpTenant);
        tenants.MapGet("", ListErpTenants);
        tenants.MapGet("/{id:guid}", ReadErpTenant);
        tenants.MapPatch("/{id:guid}", UpdateErpTenant);
        MapErpExchange(erp);
    }

    private static async Task<IResult> RegisterErpInstallation(ErpRegistration body, IConfiguration config, CancellationToken ct)
    {
        if (!ErpAuthentication.Enabled(config)) return ApiProblem.NotFound();
        if (body.CompanyId == Guid.Empty || body.InstallationReference is not { } reference || !ValidExternalId(reference) ||
            ErpAuthentication.Decode(body.Code, 32) is not { } code || ErpAuthentication.ReadPublicKey(body.PublicKey) is not { } publicKey)
            return InvalidErpInput("Supply a company, installation reference, registration code and P-256 public key.");
        await using var db = OpenPlatform(config);
        if (db is null) return PlatformUnavailable();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockCompany(db, body.CompanyId, ct);
        var company = await db.Set<Company>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == body.CompanyId, ct);
        var installation = await db.Set<ErpInstallation>().AsNoTracking()
            .SingleOrDefaultAsync(i => i.CompanyId == body.CompanyId && i.ExternalId == reference, ct);
        var credential = installation is null ? null : await db.Set<ErpInstallationCredential>().FindAsync([installation.Id], ct);
        var now = DateTimeOffset.UtcNow;
        if (company is not { Active: true, Edition: Editions.Erp } || credential is not
            { RevokedAt: null, CodeDigest: { } digest, CodeExpiresAt: { } expiry } || expiry <= now ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(code), digest))
            return ApiProblem.Error(401, "invalid_registration", "The registration could not be authorized.");
        if (credential.PublicKey is { } currentKey && currentKey.AsSpan().SequenceEqual(publicKey))
            return ApiProblem.Error(409, "replacement_key_required", "Supply a new public key for key replacement.");
        var replacing = credential.KeyVersion > 0;
        credential.PublicKey = publicKey;
        credential.RegisteredAt = now;
        credential.KeyVersion++;
        credential.ClearCode();
        RecordErpAudit(db, company.Id, ErpInstallationActor(credential.InstallationId),
            replacing ? "erp.key.replace" : "erp.install.register", credential.InstallationId);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { installationId = credential.InstallationId, companyId = company.Id, credential.KeyVersion });
    }

    private static async Task<IResult> AuthenticateErpInstallation(ErpProof body, IConfiguration config, CancellationToken ct)
    {
        if (!ErpAuthentication.Enabled(config)) return ApiProblem.NotFound();
        if (ErpAuthentication.TokenSettings(config) is not { } settings) return PlatformUnavailable();
        if (body.InstallationId == Guid.Empty || ErpAuthentication.Decode(body.Nonce, 32) is null ||
            ErpAuthentication.Decode(body.Signature, 64) is not { } signature || !FreshErpProof(body.Timestamp, DateTimeOffset.UtcNow))
            return InvalidErpProof();
        await using var db = OpenPlatform(config);
        if (db is null) return PlatformUnavailable();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var installation = await db.Set<ErpInstallation>().AsNoTracking().SingleOrDefaultAsync(i => i.Id == body.InstallationId, ct);
        if (installation is null) return InvalidErpProof();
        await LockCompanyForOperation(db, installation.CompanyId, ct);
        var company = await db.Set<Company>().AsNoTracking().SingleAsync(c => c.Id == installation.CompanyId, ct);
        var credential = await db.Set<ErpInstallationCredential>().AsNoTracking().SingleOrDefaultAsync(c => c.InstallationId == installation.Id, ct);
        var now = DateTimeOffset.UtcNow;
        if (company is not { Active: true, Edition: Editions.Erp } || credential is not { RevokedAt: null, PublicKey: { } key } ||
            !FreshErpProof(body.Timestamp, now) ||
            !ErpAuthentication.Verify(key, settings.Issuer, installation.Id, body.Timestamp, body.Nonce!, signature))
            return InvalidErpProof();

        var expiry = now.AddMinutes(5);
        var recorded = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ts.erp_proof_nonces (installation_id, nonce, expires_at) VALUES ({installation.Id}, {body.Nonce}, {expiry})
            ON CONFLICT (installation_id, nonce) DO NOTHING
            """, ct);
        if (recorded != 1 || !FreshErpProof(body.Timestamp, DateTimeOffset.UtcNow)) return InvalidErpProof();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH cleanup AS MATERIALIZED (
                SELECT pg_try_advisory_xact_lock(hashtextextended('erp-nonce-cleanup', 0)) AS acquired
            ), expired AS (
                SELECT installation_id, nonce FROM ts.erp_proof_nonces
                WHERE expires_at <= {now} AND (SELECT acquired FROM cleanup)
                ORDER BY expires_at LIMIT 100
            )
            DELETE FROM ts.erp_proof_nonces entry USING expired
            WHERE entry.installation_id = expired.installation_id AND entry.nonce = expired.nonce
            """, ct);
        var token = ErpAuthentication.Issue(settings, installation.Id, company.Id, credential.KeyVersion, company.Revision, now);
        await tx.CommitAsync(ct);
        return Results.Ok(new { accessToken = token, tokenType = "Bearer", expiresIn = ErpAuthentication.AccessLifetime, scope = ErpAuthentication.AccessScopes });
    }

    private static bool FreshErpProof(long timestamp, DateTimeOffset now) =>
        timestamp >= now.ToUnixTimeSeconds() - ErpAuthentication.ProofLifetime && timestamp <= now.ToUnixTimeSeconds() + ErpAuthentication.ProofFutureSkew;

    private static IResult InvalidErpProof() => ApiProblem.Error(401, "invalid_erp_proof", "The installation proof could not be authenticated.");

    private static string ErpInstallationActor(Guid id) => Actor.SubjectKey("taskservice-erp-installation", id.ToString("D"));

    private static IQueryable<ErpTenantLink> InstallationMappings(ServiceDb db, ErpTenantCaller caller) =>
        db.Set<ErpTenantLink>().AsNoTracking().Where(link => link.CompanyId == caller.CompanyId && link.InstallationId == caller.InstallationId);

    private static IQueryable<ErpTenantView> InstallationTenants(ServiceDb db, ErpTenantCaller caller,
        Guid? id = null, string? externalReference = null, Guid? after = null)
    {
        var links = InstallationMappings(db, caller);
        if (id is { } mapped) links = links.Where(link => link.TenantId == mapped);
        if (externalReference is not null) links = links.Where(link => link.ExternalId == externalReference);
        if (after is { } cursor) links = links.Where(link => link.TenantId.CompareTo(cursor) > 0);
        return from link in links
            join tenant in db.Tenants.IgnoreAutoIncludes().AsNoTracking() on link.TenantId equals tenant.Id
            orderby link.TenantId
            select new ErpTenantView(tenant.Id, link.ExternalId, tenant.Slug, tenant.Name, tenant.Accent, tenant.Active, tenant.Revision);
    }

    private static Task<IResult> ListErpTenants(Guid? after, HttpContext http, IConfiguration config, CancellationToken ct) =>
        UseErpTenants(http, config, ct, async (db, caller) =>
        {
            var tenants = await InstallationTenants(db, caller, after: after).Take(51).ToArrayAsync(ct);
            return Results.Ok(new { items = tenants.Take(50), next = tenants.Length == 51 ? tenants[49].Id : (Guid?)null });
        });

    private static Task<IResult> ReadErpTenant(Guid id, HttpContext http, IConfiguration config, CancellationToken ct) =>
        UseErpTenants(http, config, ct, async (db, caller) =>
            await InstallationTenants(db, caller, id: id).SingleOrDefaultAsync(ct) is { } tenant
                ? Results.Ok(tenant) : ApiProblem.NotFound());

    private static Task<IResult> ProvisionErpTenant(ErpTenantCreation body, HttpContext http, IConfiguration config,
        CancellationToken ct)
    {
        if (body.Slug is not { Length: > 0 and <= 63 } slug || !TenantSlug().IsMatch(slug) ||
            body.ExternalReference is not { } reference || !ValidExternalId(reference) || !ValidPortalBrand(body.Name, body.Accent))
            return Task.FromResult(InvalidErpInput("Supply a tenant reference, slug, name and accent color."));
        return UseErpTenants(http, config, ct, async (db, caller) =>
        {
            await Lock(db, $"erp-mapping:{caller.InstallationId:D}:{reference}", ct);
            var existing = await InstallationTenants(db, caller, externalReference: reference).SingleOrDefaultAsync(ct);
            if (existing is not null)
                return existing.Slug == slug ? Results.Ok(existing) : ErpTenantConflict();
            if (await db.Tenants.AnyAsync(tenant => tenant.Slug == slug, ct)) return ErpTenantConflict();
            var company = await db.Set<Company>().SingleAsync(company => company.Id == caller.CompanyId, ct);
            var tenant = await ProvisionPortal(db, company, slug, body.Name!, body.Accent!, ct);
            db.Set<ErpTenantLink>().Add(new(tenant.Id, caller.CompanyId, caller.InstallationId, reference));
            RecordErpAudit(db, company.Id, ErpInstallationActor(caller.InstallationId), "erp.tenant.provision", tenant.Id);
            return Results.Created($"/api/erp/v1/tenants/{tenant.Id:D}",
                new ErpTenantView(tenant.Id, reference, tenant.Slug, tenant.Name, tenant.Accent, tenant.Active, tenant.Revision));
        }, (_, _) => Task.FromResult<string?>(slug));
    }

    private static Task<IResult> UpdateErpTenant(Guid id, ErpTenantUpdate body, HttpContext http, IConfiguration config,
        CancellationToken ct)
    {
        if (body.Revision < 1 || !ValidPortalBrand(body.Name, body.Accent))
            return Task.FromResult(InvalidErpInput("Supply a name, accent color and tenant revision."));
        return UseErpTenants(http, config, ct, async (db, caller) =>
        {
            var link = await InstallationMappings(db, caller).SingleOrDefaultAsync(x => x.TenantId == id, ct);
            if (link is null) return ApiProblem.NotFound();
            var tenant = await db.Tenants.SingleAsync(t => t.Id == id && t.CompanyId == caller.CompanyId, ct);
            if (!tenant.Active) return ApiProblem.NotFound();
            if (tenant.Revision != body.Revision)
                return ApiProblem.Error(412, "stale_revision", "Reload the tenant before changing its branding.");
            var name = body.Name!.Trim();
            var accent = body.Accent!.ToLowerInvariant();
            if (tenant.Name != name || tenant.Accent != accent)
            {
                tenant.Name = name;
                tenant.Accent = accent;
                tenant.Revision++;
                RecordErpAudit(db, caller.CompanyId, ErpInstallationActor(caller.InstallationId), "erp.tenant.brand", tenant.Id);
            }
            return Results.Ok(new ErpTenantView(id, link.ExternalId, tenant.Slug, tenant.Name, tenant.Accent, tenant.Active, tenant.Revision));
        }, async (db, caller) => (await InstallationTenants(db, caller, id: id).SingleOrDefaultAsync(ct))?.Slug);
    }

    private static async Task<IResult> UseErpTenants(HttpContext http, IConfiguration config, CancellationToken ct,
        Func<ServiceDb, ErpTenantCaller, Task<IResult>> operation, Func<ServiceDb, ErpTenantCaller, Task<string?>>? writableSlug = null)
    {
        if (ReadErpTenantCaller(http) is not { } caller) return ApiProblem.Denied();
        var (installationId, companyId, keyVersion, revision, expiresAt) = caller;
        await using var db = OpenPlatform(config);
        if (db is null) return PlatformUnavailable();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        string? slug = null;
        if (writableSlug is not null)
        {
            slug = await writableSlug(db, caller);
            if (slug is not null) await Lock(db, $"platform:{slug}", ct);
        }
        await LockCompanyForOperation(db, companyId, ct);
        var authorized = await (
            from installation in db.Set<ErpInstallation>()
            join company in db.Set<Company>() on installation.CompanyId equals company.Id
            join credential in db.Set<ErpInstallationCredential>() on installation.Id equals credential.InstallationId
            where installation.Id == installationId && company.Id == companyId && company.Active && company.Edition == Editions.Erp &&
                company.Revision == revision && credential.RevokedAt == null && credential.PublicKey != null && credential.KeyVersion == keyVersion
            select installation.Id).AnyAsync(ct);
        if (expiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() || !authorized) return ApiProblem.Denied();
        if (writableSlug is not null && slug is null) return ApiProblem.NotFound();
        var result = await operation(db, caller);
        if (writableSlug is not null && result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 })
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        return result;
    }

    private static IResult ErpTenantConflict() => ApiProblem.Error(409, "tenant_mapping_conflict", "The tenant reference or slug is unavailable.");

    private sealed record ErpRegistration(Guid CompanyId, string? InstallationReference, string? Code, string? PublicKey);
    private sealed record ErpProof(Guid InstallationId, long Timestamp, string? Nonce, string? Signature);
    private static ErpTenantCaller? ReadErpTenantCaller(HttpContext http)
    {
        var principal = http.User;
        return Guid.TryParseExact(principal.FindFirst("sub")?.Value, "D", out var installationId) &&
            Guid.TryParseExact(principal.FindFirst("company_id")?.Value, "D", out var companyId) &&
            int.TryParse(principal.FindFirst("key_version")?.Value, out var keyVersion) &&
            int.TryParse(principal.FindFirst("company_revision")?.Value, out var revision) &&
            long.TryParse(principal.FindFirst("exp")?.Value, out var expiresAt)
            ? new(installationId, companyId, keyVersion, revision, expiresAt) : null;
    }

    private sealed record ErpTenantCaller(Guid InstallationId, Guid CompanyId, int KeyVersion, int CompanyRevision, long ExpiresAt);
    private sealed record ErpTenantCreation(string? ExternalReference, string? Slug, string? Name, string? Accent);
    private sealed record ErpTenantUpdate(string? Name, string? Accent, int Revision);
    private sealed record ErpTenantView(Guid Id, string ExternalReference, string Slug, string Name, string Accent, bool Active, int Revision);
}
