using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static async Task<IResult> SearchWorkspace(ServiceDb db, string slug, string q, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant)
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (!actor.IsCompany && !actor.IsTechnician)
            return ApiProblem.Denied();
        var policy = await ElectricalFeatures.LoadPolicy(db, tenant, ct);
        if (!policy.AvailableFor(actor, ElectricalFeatures.Search, true))
            return ApiProblem.NotFound();
        if (q.Trim().Length < 2 || q.Length > 100)
            return ApiProblem.Error(422, "invalid_search", "Bitte verwenden Sie 2 bis 100 Zeichen.");

        var term = q.Trim().ToLowerInvariant().Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss");
        var requests = db.Requests.AsNoTracking().Where(r => r.TenantId == tenant.Id &&
            (r.ProspectState == null || r.ProspectState != "unverified" && r.ProspectState != "anonymized"));
        if (!actor.IsCompany)
            requests = requests.Where(r => r.TechnicianId == actor.Membership!.Id);
        // Search only fields visible to the current role in the corresponding detail view.
        // Contact fields are company-only; a technician must not infer them from search hits.
        var company = actor.IsCompany;
        var exactId = Guid.TryParse(q.Trim(), out var parsed) ? parsed : (Guid?)null;
        var jobs = await requests.Where(r =>
                (exactId != null && r.Id == exactId) ||
                (r.Title + " " + r.Description + " " + (r.ServiceCategory ?? "") +
                 (company ? " " + (r.ContactName ?? "") + " " + (r.ContactPhone ?? "") : ""))
                .ToLower().Replace("ä", "ae").Replace("ö", "oe")
                .Replace("ü", "ue").Replace("ß", "ss").Contains(term))
            .OrderBy(r => r.Title).ThenBy(r => r.Id).Take(12).Select(r => new { r.Id, r.Title }).ToListAsync(ct);
        var staff = actor.IsCompany && ElectricalFeatures.SupportsEdition(tenant, ElectricalFeatures.Dispatch) ? await db.Members.AsNoTracking()
            .Where(m => m.TenantId == tenant.Id && m.Active && m.Role == "technician" && m.Name.ToLower()
                .Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss").Contains(term))
            .OrderBy(m => m.Name).ThenBy(m => m.Id).Take(12).Select(m => new { m.Id, m.Name }).ToListAsync(ct) : [];
        var records = actor.IsCompany && policy.AvailableFor(actor, ElectricalFeatures.Register, false) ? await db.Set<RegisterEntry>().AsNoTracking()
            .Where(r => r.TenantId == tenant.Id && (r.Label + " " + r.Reference + " " + r.Details).ToLower().Replace("ä", "ae")
                .Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss").Contains(term))
            .OrderBy(r => r.Label).ThenBy(r => r.Id).Take(12).Select(r => new { r.Id, r.Label, r.Kind }).ToListAsync(ct) : [];
        return Results.Ok(new { Requests = jobs, Technicians = staff, Records = records });
    }
}
