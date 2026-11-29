using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static void MapInspectionSchedules(RouteGroupBuilder group)
    {
        group.MapGet("/inspection-schedules", ListInspectionSchedules);
        group.MapGet("/inspection-schedules/candidates", ScheduleCandidates);
        group.MapGet("/inspection-schedules/{id:guid}/history", ScheduleHistory);
        group.MapPost("/inspection-schedules/commands", ChangeSchedule).WithMetadata(new RequestSizeLimitAttribute(8192));
    }

    private static IQueryable<InspectionScheduleVersion> LatestSchedules(ServiceDb db, Guid tenant)
    {
        var all = db.Set<InspectionScheduleVersion>().AsNoTracking().Where(x => x.TenantId == tenant);
        return all.Where(x => !all.Any(y => y.Id == x.Id && y.Revision > x.Revision));
    }

    private static object ScheduleView(InspectionScheduleVersion row) => new
    {
        row.Id, row.Revision, row.AssetId, row.SourceRequestId, row.Kind, row.DueOn, row.IntervalMonths,
        row.Status, row.CompletedRequestId, row.Note, row.At
    };

    private static bool CleanInspection(Inspection row)
    {
        var evidence = JsonSerializer.Deserialize<InspectionEvidence>(row.Evidence, Json);
        return row.Status == "approved" && evidence?.Assessment == "pass" && string.IsNullOrWhiteSpace(evidence.Defects);
    }

    private static async Task<DateTimeOffset?> ApprovalAt(ServiceDb db, Guid tenant, Guid request, CancellationToken ct) =>
        await db.Set<InspectionHistory>().AsNoTracking().Where(x => x.TenantId == tenant && x.RequestId == request && x.Action == "approve")
            .Select(x => (DateTimeOffset?)x.At).SingleOrDefaultAsync(ct);

    private static DateOnly BerlinDay(DateTimeOffset at) => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTime(at, TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin")).DateTime);

    private static async Task<IResult> ListInspectionSchedules(ServiceDb db, string slug, string? status, string? q, Guid? cursor, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (!actor.IsCompany) return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.Inspections, false)) return ApiProblem.NotFound();
        if (q?.Length > 120 || status is not (null or "open" or "overdue" or "upcoming" or "closed" or "cancelled"))
            return ApiProblem.Error(422, "invalid_search", "Bitte prüfen Sie die Eingabefelder.");
        var today = InspectionToday();
        var rows = LatestSchedules(db, tenant.Id);
        if (status is "open" or "closed" or "cancelled") rows = rows.Where(x => x.Status == status);
        if (status == "overdue") rows = rows.Where(x => x.Status == "open" && x.DueOn < today);
        if (status == "upcoming") rows = rows.Where(x => x.Status == "open" && x.DueOn >= today && x.DueOn <= today.AddDays(30));
        var assets = db.Set<RegisterEntry>().AsNoTracking().Where(x => x.TenantId == tenant.Id && x.Kind == "asset");
        var joined = from row in rows join asset in assets on row.AssetId equals asset.Id select new { row, asset.Label, asset.Reference };
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            joined = joined.Where(x => x.Label.ToLower().Contains(term) || x.Reference.ToLower().Contains(term));
        }
        if (cursor is Guid after) joined = joined.Where(x => x.row.Id.CompareTo(after) > 0);
        var page = await joined.OrderBy(x => x.row.Id).Take(51).ToListAsync(ct);
        return Results.Ok(new { today, canEdit = actor.Membership?.Role == "admin",
            items = page.Take(50).Select(x => new { schedule = ScheduleView(x.row), asset = new { x.Label, x.Reference } }),
            next = page.Count > 50 ? page[49].row.Id : (Guid?)null });
    }

    private static async Task<IResult> ScheduleCandidates(ServiceDb db, string slug, Guid? asset, string? q, Guid? cursor, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.Inspections, false)) return ApiProblem.NotFound();
        if (q?.Length > 120) return ApiProblem.Error(422, "invalid_search", "Der Suchbegriff ist zu lang.");
        var rows = db.Set<Inspection>().AsNoTracking().Where(x => x.TenantId == tenant.Id && x.Status == "approved");
        if (asset.HasValue) rows = rows.Where(x => x.AssetId == asset.Value);
        var assets = db.Set<RegisterEntry>().AsNoTracking().Where(x => x.TenantId == tenant.Id && x.Kind == "asset");
        var joined = from row in rows join item in assets on row.AssetId equals item.Id select new { row, item.Label, item.Reference };
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            joined = joined.Where(x => x.Label.ToLower().Contains(term) || x.Reference.ToLower().Contains(term));
        }
        if (cursor is Guid after) joined = joined.Where(x => x.row.RequestId.CompareTo(after) > 0);
        var page = await joined.OrderBy(x => x.row.RequestId).Take(51).ToListAsync(ct);
        return Results.Ok(new { items = page.Take(50).Select(x => new { id = x.row.RequestId, x.row.AssetId, x.row.Template, x.Label, x.Reference, clean = CleanInspection(x.row) }),
            next = page.Count > 50 ? page[49].row.RequestId : (Guid?)null });
    }

    private static async Task<IResult> ScheduleHistory(ServiceDb db, string slug, Guid id, int? before, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (!actor.IsCompany) return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.Inspections, false)) return ApiProblem.NotFound();
        var rows = db.Set<InspectionScheduleVersion>().AsNoTracking().Where(x => x.TenantId == tenant.Id && x.Id == id);
        if (!await rows.AnyAsync(ct)) return ApiProblem.NotFound();
        if (before.HasValue) rows = rows.Where(x => x.Revision < before.Value);
        var page = await rows.OrderByDescending(x => x.Revision).Take(31).ToListAsync(ct);
        return Results.Ok(new { items = page.Take(30).Select(ScheduleView), next = page.Count > 30 ? page[29].Revision : (int?)null });
    }

    private static async Task<IResult> ChangeSchedule(ServiceDb db, string slug, ScheduleInput body, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(hashtextextended('electrical:policy',0))", ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended({"platform:" + slug},0))", ct);
        await Lock(db, $"{tenant.Id}:inspection-schedules", ct);
        if (await FindTenant(db, slug, ct) is not { } current) return ApiProblem.NotFound();
        var actor = await Actor.Read(db, current, http, ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, current, ct)).AvailableFor(actor, ElectricalFeatures.Inspections, false)) return ApiProblem.NotFound();
        var tag = http.Request.Headers.IfMatch.ToString();
        if (tag.Length == 0) return ApiProblem.Error(428, "precondition_required", "Bitte laden Sie den aktuellen Stand.");
        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (!Guid.TryParseExact(key, "D", out _)) return ApiProblem.Error(400, "invalid_idempotency_key", "Ein gültiger Idempotenzschlüssel ist erforderlich.");
        const string operation = "inspection.schedule";
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { body, tag }, Json));
        if (await db.Commands.FindAsync([tenant.Id, actor.Key, operation, key], ct) is { } previous) return Replay(http, previous, hash);
        if (!ValidMultilineText(body.Note, 1000)) return ApiProblem.Error(422, "schedule_reason", "Bitte begründen Sie die Terminplanung.");
        var latest = LatestSchedules(db, tenant.Id);
        var old = body.Id is Guid id ? await latest.SingleOrDefaultAsync(x => x.Id == id, ct) : null;
        if (body.Id.HasValue && old is null) return ApiProblem.NotFound();
        if (tag != Tag(old?.Revision ?? 0)) return ApiProblem.Error(412, "stale_revision", "Der Eintrag wurde inzwischen geändert.");
        var today = InspectionToday();
        var now = DateTimeOffset.UtcNow;
        var member = actor.Membership!.Id;
        InspectionScheduleVersion row;
        if (body.Action == "create" && old is null)
        {
            if (body.SourceRequestId is not Guid source || body.Kind is not ("periodic" or "reinspection") ||
                body.DueOn is not DateOnly due || due.Year is < 1900 or > 2100 ||
                (body.Kind == "periodic" ? body.IntervalMonths is < 1 or > 120 : body.IntervalMonths != 0))
                return ApiProblem.Error(422, "schedule_fields", "Bitte prüfen Sie Prüfart, Fälligkeit und Intervall.");
            var baseline = await db.Set<Inspection>().AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == tenant.Id && x.RequestId == source, ct);
            if (baseline is null || baseline.Status != "approved") return ApiProblem.NotFound();
            if ((body.Kind == "periodic") != CleanInspection(baseline))
                return ApiProblem.Error(422, "schedule_baseline", "Die Ausgangsprüfung passt nicht zur gewählten Terminart.");
            if (await latest.AnyAsync(x => x.AssetId == baseline.AssetId && x.Kind == body.Kind && x.Status == "open", ct))
                return ApiProblem.Error(409, "schedule_duplicate", "Für diese Anlage ist bereits ein offener Termin dieser Art vorhanden.");
            row = new(tenant.Id, Guid.NewGuid(), 1, baseline.AssetId, source, body.Kind, due, body.IntervalMonths, "open", null, body.Note.Trim(), member, now);
        }
        else if (old is { Status: "open" } && body.Action == "reschedule")
        {
            if (body.DueOn is not DateOnly due || due.Year is < 1900 or > 2100 ||
                (old.Kind == "periodic" ? body.IntervalMonths is < 1 or > 120 : body.IntervalMonths != 0))
                return ApiProblem.Error(422, "schedule_fields", "Bitte prüfen Sie Prüfart, Fälligkeit und Intervall.");
            row = old with { Revision = old.Revision + 1, DueOn = due, IntervalMonths = body.IntervalMonths, Note = body.Note.Trim(), MemberId = member, At = now };
        }
        else if (old is { Status: "open" } && body.Action == "cancel")
        {
            row = old with { Revision = old.Revision + 1, Status = "cancelled", Note = body.Note.Trim(), MemberId = member, At = now };
        }
        else if (old is { Status: "open" } && body.Action == "complete" && body.CompletedRequestId is Guid completed)
        {
            var baseline = old.CompletedRequestId ?? old.SourceRequestId;
            var candidate = await db.Set<Inspection>().AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == tenant.Id && x.RequestId == completed, ct);
            var priorAt = await ApprovalAt(db, tenant.Id, baseline, ct);
            var completedAt = await ApprovalAt(db, tenant.Id, completed, ct);
            if (candidate is null || candidate.AssetId != old.AssetId || completed == baseline ||
                !CleanInspection(candidate) || candidate.Template != (old.Kind == "periodic" ? "periodic" : "repair") ||
                priorAt is null || completedAt is null || completedAt <= priorAt ||
                await db.Set<InspectionScheduleVersion>().AnyAsync(x => x.TenantId == tenant.Id && x.CompletedRequestId == completed, ct))
                return ApiProblem.Error(422, "schedule_completion", "Eine neue, passende, mängelfreie und geprüfte Prüfung derselben Anlage ist erforderlich.");
            var day = BerlinDay(completedAt.Value);
            row = old with { Revision = old.Revision + 1, CompletedRequestId = completed,
                DueOn = old.Kind == "periodic" ? day.AddMonths(old.IntervalMonths) : old.DueOn,
                Status = old.Kind == "periodic" ? "open" : "closed", Note = body.Note.Trim(), MemberId = member, At = now };
        }
        else return ApiProblem.Error(409, "schedule_transition", "Diese Änderung ist im aktuellen Zustand nicht möglich.");
        db.Add(row);
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor.Key, "inspection.schedule." + body.Action, row.Id, now));
        var command = new Command(tenant.Id, actor.Key, operation, key, hash, row.Id,
            JsonSerializer.Serialize(ScheduleView(row), Json), null, row.Revision, old is null ? 201 : 200);
        db.Commands.Add(command);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return Replay(http, command, hash);
    }
}

public sealed record ScheduleInput(string Action, Guid? Id, Guid? SourceRequestId, string? Kind,
    DateOnly? DueOn, int IntervalMonths, Guid? CompletedRequestId, string Note);
