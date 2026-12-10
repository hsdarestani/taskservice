using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static async Task<IResult> CompanyFeatures(string slug, HttpContext http, IConfiguration config, CancellationToken ct)
    {
        if (Operator(http, config) is null)
            return ApiProblem.Denied();
        await using var db = OpenPlatform(config);
        if (db is null)
            return PlatformUnavailable();
        if (await db.Tenants.AsNoTracking().SingleOrDefaultAsync(t => t.Slug == slug, ct) is not { } tenant)
            return ApiProblem.NotFound();

        var policy = await ElectricalFeatures.LoadPolicy(db, tenant, ct);
        FeatureView Describe(string key, string label, string english, bool defaultEnabled, string? parent)
        {
            var state = tenant.FeatureOverrides.Contains("+" + key) ? "enabled" :
                tenant.FeatureOverrides.Contains("-" + key) ? "disabled" : "default";
            return new(key, label, english, defaultEnabled, state,
                policy.Available(key, defaultEnabled) && (parent is null || policy.IntakeEnabled), parent,
                policy.GloballyDisabled.Contains(key), policy.Unlicensed.Contains(key),
                !ElectricalFeatures.SupportsEdition(tenant, key));
        }
        var items = ElectricalFeatures.Registry.Select(f => Describe(f.Key, f.Label, f.English, f.DefaultEnabled, f.Parent));
        return Results.Ok(new { tenant.Revision, Items = items, Forms = ServiceForms.Read(tenant) });
    }

    private static async Task<IResult> ScopedFeatures(string slug, string? q, Guid? member, HttpContext http,
        IConfiguration config, CancellationToken ct)
    {
        if (Operator(http, config) is null) return ApiProblem.Denied();
        if (q?.Length > 120) return ApiProblem.Error(422, "invalid_search", "Der Suchbegriff ist zu lang.");
        await using var db = OpenPlatform(config);
        if (db is null) return PlatformUnavailable();
        if (await db.Tenants.AsNoTracking().SingleOrDefaultAsync(t => t.Slug == slug, ct) is not { } tenant)
            return ApiProblem.NotFound();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await ScopePlatformTenant(db, tenant.Id, ct);
        var staff = await FeatureStaff(db, tenant.Id, q?.Trim() ?? "", member, ct);
        var branches = await db.Set<Branch>().AsNoTracking().Where(b => b.TenantId == tenant.Id).OrderBy(b => b.Name).Select(b => new { b.Id, b.Name, b.Active }).ToListAsync(ct);
        return Results.Ok(new { tenant.Revision, Denials = tenant.ScopedFeatureDenials, Staff = staff, Branches = branches,
            Features = ElectricalFeatures.Registry.Where(f => ElectricalFeatures.IsWorkforceScoped(f.Key)) });
    }

    private static Task<List<ScopedFeatureStaff>> FeatureStaff(ServiceDb db, Guid tenant, string term, Guid? member, CancellationToken ct) =>
        db.Database.SqlQuery<ScopedFeatureStaff>(
            $"SELECT member_id AS \"Id\", display_name AS \"Name\", member_role AS \"Role\" FROM ts.feature_staff({tenant},{term},{member})").ToListAsync(ct);

    private static bool ValidScopedFeature(ScopedFeatureChange change) =>
        ElectricalFeatures.IsWorkforceScoped(change.Key) && change.State is "disabled" or "default" &&
        (change.Scope == "role" && change.Branch is null && change.Member is null && change.Role is not null && ElectricalFeatures.IsWorkforceRole(change.Role) ||
         change.Scope == "member" && change.Branch is null && change.Role is null && change.Member is Guid id && id != Guid.Empty ||
         change.Scope == "branch" && change.Member is null && change.Role is null && change.Branch is Guid branch && branch != Guid.Empty);

    private static string ScopedFeatureKey(ScopedFeatureChange change) =>
        change.Scope == "role" ? ElectricalFeatures.RoleDenial(change.Role!, change.Key) :
            change.Scope == "branch" ? ElectricalFeatures.BranchDenial(change.Branch!.Value, change.Key) :
            ElectricalFeatures.MemberDenial(change.Member!.Value, change.Key);

    private static void SetScopedFeature(Tenant tenant, ScopedFeatureChange change)
    {
        var key = ScopedFeatureKey(change);
        var next = tenant.ScopedFeatureDenials.Where(value => value != key);
        if (change.State == "disabled") next = next.Append(key);
        tenant.ScopedFeatureDenials = next.Order(StringComparer.Ordinal).ToArray();
    }

    private static bool ValidFeatureChange(FeatureChange change) =>
        change is { Key: { Length: > 0 and <= 64 }, State: "enabled" or "disabled" or "default" } &&
        ElectricalFeatures.IsKnown(change.Key);

    private static void SetFeatureOverride(Tenant tenant, FeatureChange change)
    {
        var next = tenant.FeatureOverrides.Where(value => value[1..] != change.Key);
        if (change.State != "default")
            next = next.Append((change.State == "enabled" ? "+" : "-") + change.Key);
        tenant.FeatureOverrides = next.Order(StringComparer.Ordinal).ToArray();
    }
}

public sealed record FeatureView(string Key, string Label, string English, bool DefaultEnabled,
    string State, bool Effective, string? Parent, bool GloballyDisabled, bool Unlicensed, bool EditionRestricted);
public sealed record FeatureChange(string Key, string State);

public sealed record ScopedFeatureChange(string Scope, string Key, string State, string? Role = null, Guid? Member = null, Guid? Branch = null);
public sealed record ScopedFeatureStaff(Guid Id, string Name, string Role);
