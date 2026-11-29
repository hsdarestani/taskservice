using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static async Task<IResult> CompanyBranches(string slug, string? q, HttpContext http, IConfiguration config, CancellationToken ct)
    {
        if (Operator(http, config) is null) return ApiProblem.Denied();
        if (q?.Length > 120) return ApiProblem.Error(422, "invalid_search", "Der Suchbegriff ist zu lang.");
        await using var db = OpenPlatform(config);
        if (db is null) return PlatformUnavailable();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await db.Tenants.AsNoTracking().SingleOrDefaultAsync(t => t.Slug == slug, ct) is not { } tenant)
            return ApiProblem.NotFound();
        await ScopePlatformTenant(db, tenant.Id, ct);
        var branches = await db.Set<Branch>().AsNoTracking().Where(b => b.TenantId == tenant.Id)
            .OrderBy(b => b.Name).ThenBy(b => b.Id).ToListAsync(ct);
        var staff = await FeatureStaff(db, tenant.Id, q?.Trim() ?? "", null, ct);
        var ids = staff.Select(x => x.Id).ToArray();
        var assignments = await db.Set<BranchAssignment>().AsNoTracking()
            .Where(a => a.TenantId == tenant.Id && ids.Contains(a.MemberId)).ToListAsync(ct);
        var counts = await db.Set<BranchAssignment>().AsNoTracking().Where(a => a.TenantId == tenant.Id && a.BranchId != null)
            .GroupBy(a => a.BranchId).Select(g => new { BranchId = g.Key, Count = g.Count() }).ToListAsync(ct);
        return Results.Ok(new { tenant.Revision, Branches = branches.Select(b => new { b.Id, b.Name, b.Active,
            Assigned = counts.FirstOrDefault(c => c.BranchId == b.Id)?.Count ?? 0 }),
            Staff = staff.Select(s => new { s.Id, s.Name, s.Role, BranchId = assignments.FirstOrDefault(a => a.MemberId == s.Id)?.BranchId }) });
    }

    private static Task ScopePlatformTenant(ServiceDb db, Guid tenant, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('taskservice.tenant', {tenant.ToString("D")}, true)", ct);

    private static bool ValidBranchChange(BranchChange change) => change.Operation switch
    {
        "create" => change.Id is null && ValidBranchName(change.Name),
        "rename" => change.Id is Guid id && id != Guid.Empty && ValidBranchName(change.Name),
        "archive" or "activate" => change.Id is Guid id && id != Guid.Empty && change.Name is null,
        _ => false
    };

    private static bool ValidBranchName(string? name) => ValidMultilineText(name,120) && !name!.Any(char.IsControl);

    private static async Task<IResult?> ApplyBranchChange(ServiceDb db, Tenant tenant, BranchChange change, CancellationToken ct)
    {
        var branches = db.Set<Branch>();
        var row = change.Id is Guid id ? await branches.SingleOrDefaultAsync(b => b.TenantId == tenant.Id && b.Id == id, ct) : null;
        if (change.Operation != "create" && row is null) return ApiProblem.NotFound();
        if (change.Operation is "create" or "rename")
        {
            var name = change.Name!.Trim();
            if (await branches.AnyAsync(b => b.TenantId == tenant.Id && (change.Id == null || b.Id != change.Id) &&
                b.Name.ToLower() == name.ToLower(), ct))
                return ApiProblem.Error(409, "branch_name_taken", "Dieser Standortname wird bereits verwendet.");
            if (row is null)
            {
                if (await branches.CountAsync(b => b.TenantId == tenant.Id, ct) >= 100)
                    return ApiProblem.Error(422, "branch_limit", "Maximal 100 Standorte pro Unternehmen.");
                branches.Add(new(tenant.Id, Guid.NewGuid(), name, true));
            }
            else row.Name = name;
        }
        else
        {
            if (change.Operation == "archive" && await db.Set<BranchAssignment>().AnyAsync(a =>
                a.TenantId == tenant.Id && a.BranchId == row!.Id, ct))
                return ApiProblem.Error(409, "branch_assigned", "Bitte entfernen Sie zuerst alle Standortzuordnungen.");
            row!.Active = change.Operation == "activate";
        }
        return null;
    }

    private static async Task<IResult?> ApplyBranchAssignment(ServiceDb db, Tenant tenant, BranchAssignmentChange change, CancellationToken ct)
    {
        var row = await db.Set<BranchAssignment>().FindAsync([tenant.Id, change.Member], ct);
        if (change.Branch is Guid id)
        {
            if ((await FeatureStaff(db, tenant.Id, "", change.Member, ct)).Count != 1 ||
                !await db.Set<Branch>().AnyAsync(b => b.TenantId == tenant.Id && b.Id == id && b.Active, ct))
                return ApiProblem.Error(422, "invalid_assignment", "Bitte wählen Sie einen aktiven Standort und eine aktive Person dieses Unternehmens.");
        }
        else if (row is null)
            return ApiProblem.NotFound();
        if (row is null)
            db.Add(new BranchAssignment(tenant.Id, change.Member, change.Branch));
        else row.BranchId = change.Branch;
        return null;
    }
}

public sealed record BranchChange(string Operation, Guid? Id = null, string? Name = null);
public sealed record BranchAssignmentChange(Guid Member, Guid? Branch);
