using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static async Task<IResult> ReadRegister(ServiceDb db, string slug, Guid? parent, Guid? cursor, string? q, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (!actor.IsCompany) return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.Register, false)) return ApiProblem.NotFound();
        if (q?.Length > 100) return ApiProblem.Error(422, "invalid_search", "Der Suchbegriff ist zu lang.");
        var scoped = db.Set<RegisterEntry>().AsNoTracking().Where(r => r.TenantId == tenant.Id);
        var current = parent.HasValue ? await scoped.SingleOrDefaultAsync(r => r.Id == parent, ct) : null;
        if (parent.HasValue && current is null) return ApiProblem.NotFound();
        var children = scoped.Where(r => r.ParentId == parent);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            children = children.Where(r => r.Label.ToLower().Contains(term) || r.Reference.ToLower().Contains(term));
        }
        if (cursor is { } after) children = children.Where(r => r.Id.CompareTo(after) > 0);
        var rows = await children.OrderBy(r => r.Id).Take(51)
            .Select(r => new { r.Id, r.Kind, r.Label, r.Reference }).ToListAsync(ct);
        return Results.Ok(new { Current = current is null ? null : new { current.Id, current.ParentId, current.Label, current.Kind,
            current.Reference, current.Details, current.Revision }, CanEdit = actor.Membership?.Role == "admin",
            Items = rows.Take(50), Next = rows.Count > 50 ? rows[49].Id : (Guid?)null });
    }

    private static async Task<IResult> ReadAssetPassport(ServiceDb db, string slug, Guid id, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (!actor.IsCompany && !actor.IsTechnician) return ApiProblem.NotFound();

        var policy = await ElectricalFeatures.LoadPolicy(db, tenant, ct);
        if (!policy.AvailableFor(actor, ElectricalFeatures.Register, false)) return ApiProblem.NotFound();
        var assets = db.Set<RegisterEntry>().AsNoTracking()
            .Where(x => x.TenantId == tenant.Id && x.Id == id && x.Kind == "asset");
        if (actor.IsTechnician)
        {
            if (!policy.AvailableFor(actor, ElectricalFeatures.Inspections, false)) return ApiProblem.NotFound();
            var member = actor.Membership!.Id;
            var assignedAssets = from inspection in db.Set<Inspection>()
                                 join request in db.Requests on new { inspection.TenantId, Id = inspection.RequestId }
                                     equals new { request.TenantId, request.Id }
                                 where inspection.TenantId == tenant.Id &&
                                     request.TechnicianId == member && request.State != "cancelled"
                                 select inspection.AssetId;
            assets = assets.Where(asset => assignedAssets.Contains(asset.Id));
        }

        var asset = await assets
            .Select(x => new { x.Id, x.Label, x.Reference, x.Details, x.Revision }).SingleOrDefaultAsync(ct);
        return asset is null ? ApiProblem.NotFound() : Results.Ok(asset);
    }

    private static async Task<IResult> SaveRegister(ServiceDb db, string slug, RegisterInput body, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (!Guid.TryParseExact(key, "D", out _)) return ApiProblem.Error(400, "invalid_key", "Ungültiger Anfrageschlüssel.");
        var tag = http.Request.Headers.IfMatch.ToString();
        if (tag.Length == 0) return ApiProblem.Error(428, "revision_required", "Bitte laden Sie den aktuellen Stand.");
        if (body.Kind is not ("customer" or "building" or "asset") || !Valid(body.Label, 160) || body.Label.Any(char.IsControl) ||
            body.Reference is not { Length: <= 120 } || body.Reference.Any(char.IsControl) ||
            body.Details is not { Length: <= 1600 } || body.Details.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
            return ApiProblem.Error(422, "invalid_record", "Bitte prüfen Sie die Eingabefelder.");
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(hashtextextended('electrical:policy',0))", ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended({"platform:" + slug},0))", ct);
        if (await FindTenant(db, slug, ct) is not { } current ||
            !(await ElectricalFeatures.LoadPolicy(db, current, ct)).AvailableFor(actor, ElectricalFeatures.Register, false)) return ApiProblem.NotFound();
        const string operation = "save-register";
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { body, tag }, Json));
        await Lock(db, $"{tenant.Id}:{actor.Key}:{operation}:{key}", ct);
        if (await db.Commands.FindAsync([tenant.Id, actor.Key, operation, key], ct) is { } previous) return Replay(http, previous, hash);
        var entries = db.Set<RegisterEntry>();
        RegisterEntry row;
        if (body.Id is { } id)
        {
            await Lock(db, $"{tenant.Id}:register:{id}", ct);
            if (await entries.FindAsync([tenant.Id, id], ct) is not { } found) return ApiProblem.NotFound();
            if (Tag(found.Revision) != tag) return ApiProblem.Error(412, "stale_revision", "Der Eintrag wurde inzwischen geändert.");
            if (body.Kind != found.Kind || body.ParentId != found.ParentId) return ApiProblem.Error(422, "invalid_parent", "Die Zuordnung ist unveränderlich.");
            row = found; row.Label = body.Label.Trim(); row.Reference = body.Reference.Trim(); row.Details = body.Details.Trim(); row.Revision++;
        }
        else
        {
            if (tag != Tag(0)) return ApiProblem.Error(412, "stale_revision", "Ungültige Version für einen neuen Eintrag.");
            var parentKind = body.Kind switch { "building" => "customer", "asset" => "building", _ => null };
            if ((body.ParentId is null) != (parentKind is null) || body.ParentId is { } parent &&
                !await entries.AnyAsync(r => r.TenantId == tenant.Id && r.Id == parent && r.Kind == parentKind, ct))
                return ApiProblem.Error(422, "invalid_parent", "Der übergeordnete Eintrag ist ungültig.");
            row = new(tenant.Id, Guid.NewGuid(), body.Kind, body.ParentId, body.Label.Trim(), body.Reference.Trim(), body.Details.Trim(), 1);
            entries.Add(row);
        }
        var command = new Command(tenant.Id, actor.Key, operation, key, hash, row.Id,
            JsonSerializer.Serialize(new { row.Id, row.Revision }, Json), $"/api/v1/tenants/{slug}/register?parent={row.Id}", row.Revision, body.Id is null ? 201 : 200);
        db.Commands.Add(command);
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor.Key, body.Id is null ? "register.create" : "register.edit", row.Id, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return Replay(http, command, hash);
    }
}

public sealed record RegisterInput(Guid? Id, string Kind, Guid? ParentId, string Label, string Reference, string Details);
