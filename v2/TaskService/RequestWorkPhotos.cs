using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static bool CanReadWorkPhotos(Actor actor, ServiceRequest request) =>
        actor.IsCompany || actor.IsTechnician && actor.Membership!.Id == request.TechnicianId;

    private static bool CanUploadWorkPhotos(Actor actor, ServiceRequest request) =>
        actor.IsTechnician && actor.Membership!.Id == request.TechnicianId && request.State == "in_progress";

    private static Task ScopeWorkPhotos(ServiceDb db, Guid id, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('taskservice.work_photo_request', {id.ToString("D")}, true)", ct);

    private static async Task<IResult> WorkPhotos(ServiceDb db, string slug, Guid id, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant ||
            !ElectricalFeatures.SupportsEdition(tenant, ElectricalFeatures.ReportProcessing)) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (await FindRequest(db, tenant, id, ct) is not { } request || !CanReadWorkPhotos(actor, request))
            return ApiProblem.NotFound();
        await ScopeWorkPhotos(db, id, ct);
        var items = await db.RequestPhotos.AsNoTracking().Where(x => x.TenantId == tenant.Id && x.RequestId == id && x.WorkforceOnly)
            .OrderBy(x => x.Ordinal).Select(x => new { x.Id, Number = x.Ordinal - 3, x.ScanStatus }).ToListAsync(ct);
        var canUpload = items.Count < 6 && CanUploadWorkPhotos(actor, request) &&
            (await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.ReportProcessing, true);
        return Results.Ok(new { items, canUpload });
    }

    private static async Task<IResult> AddWorkPhoto(ServiceDb db, string slug, Guid id, NewRequestPhoto photo,
        HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant ||
            !ElectricalFeatures.SupportsEdition(tenant, ElectricalFeatures.ReportProcessing)) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await Lock(db, $"{tenant.Id}:request:{id}", ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (await FindRequest(db, tenant, id, ct) is not { } request || !CanReadWorkPhotos(actor, request))
            return ApiProblem.NotFound();
        if (!actor.IsTechnician) return ApiProblem.Denied();
        if (!Guid.TryParseExact(http.Request.Headers["Idempotency-Key"].ToString(), "D", out var key))
            return ApiProblem.Error(400, "invalid_idempotency_key", "Ein gültiger Idempotenzschlüssel ist erforderlich.");
        if (photo.Content is not { Length: > 0 and <= 350000 } || !IsPhoto(photo.Mime, photo.Content))
            return ApiProblem.Error(422, "invalid_photo", "Wähle ein PNG-, JPEG- oder WebP-Foto mit höchstens 350 kB.");

        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(hashtextextended('electrical:policy',0))", ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock_shared(hashtextextended({"platform:" + slug},0))", ct);
        if (await FindTenant(db, slug, ct) is not { } current ||
            !(await ElectricalFeatures.LoadPolicy(db, current, ct)).AvailableFor(actor, ElectricalFeatures.ReportProcessing, true))
            return ApiProblem.NotFound();

        await ScopeWorkPhotos(db, id, ct);
        var operation = $"work-photo:{id}";
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(photo, Json));
        if (await db.Commands.FindAsync([tenant.Id, actor.Key, operation, key.ToString("D")], ct) is { } previous)
            return Replay(http, previous, fingerprint);
        if (!CanUploadWorkPhotos(actor, request))
            return ApiProblem.Error(409, "work_photo_state", "Einsatzfotos können während der Bearbeitung hinzugefügt werden.");
        var last = await db.RequestPhotos.Where(x => x.TenantId == tenant.Id && x.RequestId == id && x.WorkforceOnly)
            .MaxAsync(x => (int?)x.Ordinal, ct) ?? 3;
        if (last == 9) return ApiProblem.Error(409, "work_photo_limit", "Für diesen Vorgang sind bereits sechs Einsatzfotos erfasst.");

        var photoId = QueuePhoto(db, request, photo, last + 1, workforceOnly: true);
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor.Key, "request.work_photo.uploaded", photoId, DateTimeOffset.UtcNow));
        var command = new Command(tenant.Id, actor.Key, operation, key.ToString("D"), fingerprint, id,
            JsonSerializer.Serialize(new { id = photoId }, Json), null, null, 201);
        db.Commands.Add(command);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Replay(http, command, fingerprint);
    }
}
