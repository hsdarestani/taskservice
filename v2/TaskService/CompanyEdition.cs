using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static async Task<IResult> ReadPlatformEdition(string slug, HttpContext http, IConfiguration config,
        CancellationToken ct)
    {
        if (Operator(http, config) is null) return ApiProblem.Denied();
        await using var db = OpenPlatform(config);
        if (db is null) return PlatformUnavailable();
        var tenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(x => x.Slug == slug, ct);
        return tenant is null ? ApiProblem.NotFound() : Results.Ok(await EditionView(db, tenant, null, ct));
    }

    private static async Task<IResult> ReadTenantEdition(ServiceDb db, string slug, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        return Results.Ok(await EditionView(db, tenant, actor, ct));
    }

    private static async Task<CompanyEditionView> EditionView(ServiceDb db, Tenant tenant, Actor? actor, CancellationToken ct)
    {
        var mapping = await (
            from link in db.Set<ErpTenantLink>().AsNoTracking()
            join installation in db.Set<ErpInstallation>().AsNoTracking() on link.InstallationId equals installation.Id
            where link.TenantId == tenant.Id
            select new ErpMappingView(installation.ExternalId, link.ExternalId)
        ).SingleOrDefaultAsync(ct);
        var policy = await ElectricalFeatures.LoadPolicy(db, tenant, ct);
        var features = ElectricalFeatures.Registry.Where(f => f.Parent is null)
            .Select(f => new EditionFeatureView(f.Key, f.Label, f.English,
                actor is null ? policy.Available(f.Key, f.DefaultEnabled) : policy.AvailableFor(actor, f.Key, f.DefaultEnabled)));
        return new(tenant.Company.Edition, tenant.Company.Active, tenant.Company.Revision, tenant.Revision, mapping, features.ToArray());
    }

    private static bool ValidExternalId(string id) =>
        id.Length is > 0 and <= 160 && id.All(c => c is >= '!' and <= '~');

    private static bool ValidEditionChange(CompanyEditionChange change) =>
        change.Edition is Editions.Standalone or Editions.Erp && change.CompanyRevision > 0 &&
        (change.InstallationReference is null && change.TenantReference is null ||
         change.Edition == Editions.Erp && change.InstallationReference is { } installation &&
         change.TenantReference is { } tenant && ValidExternalId(installation) && ValidExternalId(tenant));

    private static Task LockCompany(ServiceDb db, Guid id, CancellationToken ct) => Lock(db, $"company:{id:D}", ct);

    private static Task LockCompanyForOperation(ServiceDb db, Guid id, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock_shared(hashtextextended({$"company:{id:D}"},0))", ct);

    private static async Task<IResult?> ConfigureCompanyEdition(ServiceDb db, Tenant tenant, CompanyEditionChange change,
        CancellationToken ct)
    {
        await LockCompany(db, tenant.CompanyId, ct);
        var company = tenant.Company;
        await db.Entry(company).ReloadAsync(ct);
        if (company.Revision != change.CompanyRevision)
            return ApiProblem.Error(412, "stale_company_revision", "Die Unternehmenseinstellungen wurden inzwischen geändert.");

        if (change.InstallationReference is { } reference && change.TenantReference is { } externalTenant)
        {
            var installations = db.Set<ErpInstallation>();
            var installation = await installations.SingleOrDefaultAsync(x =>
                x.CompanyId == company.Id && x.ExternalId == reference, ct);
            if (installation is null)
            {
                installation = new(Guid.NewGuid(), company.Id, reference);
                installations.Add(installation);
                await db.SaveChangesAsync(ct);
            }

            var links = db.Set<ErpTenantLink>();
            var attached = await links.SingleOrDefaultAsync(x => x.TenantId == tenant.Id, ct);
            if (attached is not null && (attached.InstallationId != installation.Id || attached.ExternalId != externalTenant) ||
                await links.AnyAsync(x => x.InstallationId == installation.Id && x.ExternalId == externalTenant && x.TenantId != tenant.Id, ct))
                return ApiProblem.Error(409, "erp_mapping_conflict", "Diese ERP-Zuordnung ist bereits vergeben.");

            if (attached is null)
                links.Add(new(tenant.Id, company.Id, installation.Id, externalTenant));
        }

        company.Edition = change.Edition;
        company.Active = change.Active;
        company.Revision++;
        return null;
    }
}

public sealed record CompanyEditionChange(string Edition, bool Active, int CompanyRevision,
    string? InstallationReference = null, string? TenantReference = null);
public sealed record ErpMappingView(string InstallationReference, string TenantReference);
public sealed record EditionFeatureView(string Key, string Label, string English, bool Enabled);
public sealed record CompanyEditionView(string Edition, bool Active, int CompanyRevision, int TenantRevision,
    ErpMappingView? Mapping, EditionFeatureView[] Features);
