using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static void MapQualifications(RouteGroupBuilder group)
    {
        group.MapGet("/inspection-qualifications", ListQualifications);
        group.MapPost("/inspection-qualifications", SaveQualification).WithMetadata(new RequestSizeLimitAttribute(8192));
        group.MapGet("/inspection-qualifications/{id:guid}/history", QualificationHistory);
    }

    private static IQueryable<QualificationVersion> LatestQualifications(ServiceDb db, Guid tenant)
    {
        var all = db.Set<QualificationVersion>().AsNoTracking().Where(x => x.TenantId == tenant);
        return all.Where(x => !all.Any(y => y.MemberId == x.MemberId && y.Revision > x.Revision));
    }

    private static bool Covers(QualificationVersion? row, string template, bool review, DateOnly date) =>
        row is not null && row.Active && row.ValidFrom <= date && row.ValidUntil >= date &&
        row.Scopes.Contains(template) && (review ? row.MayReview : row.MayInspect);

    private static object QualificationView(QualificationVersion row) => new
    {
        row.MemberId, row.Revision, row.Title, row.EvidenceReference, row.ValidFrom, row.ValidUntil,
        row.Scopes, row.MayInspect, row.MayReview, row.Active, row.At
    };

    private static async Task<IResult> ListQualifications(ServiceDb db, string slug, string? q, Guid? cursor, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.Inspections, false)) return ApiProblem.NotFound();
        if (q?.Length > 120) return ApiProblem.Error(422, "invalid_search", "Der Suchbegriff ist zu lang.");
        var members = db.Members.AsNoTracking().Where(x => x.TenantId == tenant.Id &&
            (x.Role == "admin" || x.Role == "dispatcher" || x.Role == "technician"));
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            members = members.Where(x => x.Name.ToLower().Contains(term));
        }
        if (cursor is Guid after) members = members.Where(x => x.Id.CompareTo(after) > 0);
        var page = await members.OrderBy(x => x.Id).Take(51).Select(x => new { x.Id, x.Name, x.Role, x.Active }).ToListAsync(ct);
        var ids = page.Take(50).Select(x => x.Id).ToArray();
        var qualifications = await LatestQualifications(db, tenant.Id).Where(x => ids.Contains(x.MemberId)).ToDictionaryAsync(x => x.MemberId, ct);
        return Results.Ok(new { today = InspectionToday(), items = page.Take(50).Select(x => new
        {
            x.Id, x.Name, x.Role, x.Active,
            qualification = qualifications.TryGetValue(x.Id, out var row) ? QualificationView(row) : null
        }), next = page.Count > 50 ? page[49].Id : (Guid?)null });
    }

    private static async Task<IResult> QualificationHistory(ServiceDb db, string slug, Guid id, int? before, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.Inspections, false)) return ApiProblem.NotFound();
        var rows = db.Set<QualificationVersion>().AsNoTracking().Where(x => x.TenantId == tenant.Id && x.MemberId == id);
        if (!await rows.AnyAsync(ct)) return ApiProblem.NotFound();
        if (before.HasValue) rows = rows.Where(x => x.Revision < before.Value);
        var page = await rows.OrderByDescending(x => x.Revision).Take(31).ToListAsync(ct);
        return Results.Ok(new { items = page.Take(30).Select(QualificationView), next = page.Count > 30 ? page[29].Revision : (int?)null });
    }

    private static async Task<IResult> SaveQualification(ServiceDb db, string slug, QualificationInput body, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(hashtextextended('electrical:policy',0))", ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended({"platform:" + slug},0))", ct);
        await Lock(db, $"{tenant.Id}:qualifications", ct);
        if (await FindTenant(db, slug, ct) is not { } current) return ApiProblem.NotFound();
        var actor = await Actor.Read(db, current, http, ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, current, ct)).AvailableFor(actor, ElectricalFeatures.Inspections, false)) return ApiProblem.NotFound();
        var tag = http.Request.Headers.IfMatch.ToString();
        if (tag.Length == 0) return ApiProblem.Error(428, "precondition_required", "Bitte laden Sie den aktuellen Stand.");
        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (!Guid.TryParseExact(key, "D", out _)) return ApiProblem.Error(400, "invalid_idempotency_key", "Ein gültiger Idempotenzschlüssel ist erforderlich.");
        const string operation = "qualification.save";
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { body, tag }, Json));
        if (await db.Commands.FindAsync([tenant.Id, actor.Key, operation, key], ct) is { } previous) return Replay(http, previous, hash);
        var member = await db.Members.AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == tenant.Id && x.Id == body.MemberId, ct);
        if (member is null || !ElectricalFeatures.IsWorkforceRole(member.Role)) return ApiProblem.NotFound();
        if (!Valid(body.Title, 160) || !Valid(body.EvidenceReference, 200) ||
            body.Title.Any(char.IsControl) || body.EvidenceReference.Any(char.IsControl) ||
            body.ValidFrom.Year < 1900 || body.ValidUntil < body.ValidFrom ||
            body.Scopes is not { Length: >= 1 and <= 4 } ||
            body.Scopes.Any(x => x is not ("initial" or "periodic" or "repair" or "other")) ||
            body.Scopes.Distinct().Count() != body.Scopes.Length ||
            (body.Active && (!member.Active || (!body.MayInspect && !body.MayReview))) ||
            (body.MayReview && member.Role == "technician"))
            return ApiProblem.Error(422, "invalid_qualification", "Bitte prüfen Sie Qualifikation, Gültigkeit und Prüfbereiche.");
        var old = await LatestQualifications(db, tenant.Id).SingleOrDefaultAsync(x => x.MemberId == body.MemberId, ct);
        if (tag != Tag(old?.Revision ?? 0)) return ApiProblem.Error(412, "stale_revision", "Der Eintrag wurde inzwischen geändert.");
        var now = DateTimeOffset.UtcNow;
        var row = new QualificationVersion(tenant.Id, member.Id, (old?.Revision ?? 0) + 1,
            body.Title.Trim(), body.EvidenceReference.Trim(), body.ValidFrom, body.ValidUntil, body.Scopes,
            body.MayInspect, body.MayReview, body.Active, actor.Membership!.Id, now);
        db.Add(row);
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor.Key, "qualification.save", row.MemberId, now));
        var command = new Command(tenant.Id, actor.Key, operation, key, hash, row.MemberId,
            JsonSerializer.Serialize(QualificationView(row), Json), null, row.Revision, old is null ? 201 : 200);
        db.Commands.Add(command);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return Replay(http, command, hash);
    }
}

public sealed record QualificationInput(Guid MemberId, string Title, string EvidenceReference, DateOnly ValidFrom,
    DateOnly ValidUntil, string[] Scopes, bool MayInspect, bool MayReview, bool Active);
