using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static void MapInstruments(RouteGroupBuilder group)
    {
        group.MapGet("/inspection-instruments", ListInstruments);
        group.MapPost("/inspection-instruments", SaveInstrument).WithMetadata(new RequestSizeLimitAttribute(8192));
        group.MapGet("/inspection-instruments/{id:guid}/history", InstrumentHistory);
    }

    private static IQueryable<InstrumentVersion> LatestInstruments(ServiceDb db, Guid tenantId)
    {
        var all = db.Set<InstrumentVersion>().AsNoTracking().Where(x => x.TenantId == tenantId);
        return all.Where(x => !all.Any(y => y.Id == x.Id && y.Revision > x.Revision));
    }

    private static DateOnly InspectionToday() => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin")).DateTime);

    private static async Task<IResult> ListInstruments(ServiceDb db, string slug, string? q, Guid? cursor, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (!actor.IsCompany && !actor.IsTechnician) return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.Inspections, false)) return ApiProblem.NotFound();
        if (q?.Length > 120) return ApiProblem.Error(422, "invalid_search", "Der Suchbegriff ist zu lang.");
        var canEdit = actor.Membership?.Role == "admin";
        var rows = LatestInstruments(db, tenant.Id);
        if (!canEdit) rows = rows.Where(x => x.Active);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            rows = rows.Where(x => x.Name.ToLower().Contains(term) || x.Serial.ToLower().Contains(term));
        }
        if (cursor is Guid after) rows = rows.Where(x => x.Id.CompareTo(after) > 0);
        var page = await rows.OrderBy(x => x.Id).Take(51).ToListAsync(ct);
        return Results.Ok(new { canEdit, today = InspectionToday(), items = page.Take(50).Select(InstrumentView),
            next = page.Count > 50 ? page[49].Id : (Guid?)null });
    }

    private static object InstrumentView(InstrumentVersion x) => new
    {
        x.Id, x.Revision, x.Name, x.Serial, x.CertificateReference, x.CalibratedOn, x.ValidUntil, x.Active
    };

    private static async Task<IResult> InstrumentHistory(ServiceDb db, string slug, Guid id, int? before, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.Inspections, false)) return ApiProblem.NotFound();
        var rows = db.Set<InstrumentVersion>().AsNoTracking().Where(x => x.TenantId == tenant.Id && x.Id == id);
        if (!await rows.AnyAsync(ct)) return ApiProblem.NotFound();
        if (before.HasValue) rows = rows.Where(x => x.Revision < before.Value);
        var page = await rows.OrderByDescending(x => x.Revision).Take(31).ToListAsync(ct);
        return Results.Ok(new { items = page.Take(30).Select(InstrumentView), next = page.Count > 30 ? page[29].Revision : (int?)null });
    }

    private static async Task<IResult> SaveInstrument(ServiceDb db, string slug, InstrumentInput body, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(hashtextextended('electrical:policy',0))", ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended({"platform:" + slug},0))", ct);
        await Lock(db, $"{tenant.Id}:instruments", ct);
        if (await FindTenant(db, slug, ct) is not { } current) return ApiProblem.NotFound();
        var actor = await Actor.Read(db, current, http, ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, current, ct)).AvailableFor(actor, ElectricalFeatures.Inspections, false)) return ApiProblem.NotFound();
        var tag = http.Request.Headers.IfMatch.ToString();
        if (tag.Length == 0) return ApiProblem.Error(428, "precondition_required", "Bitte laden Sie den aktuellen Stand.");
        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (!Guid.TryParseExact(key, "D", out _)) return ApiProblem.Error(400, "invalid_idempotency_key", "Ein gültiger Idempotenzschlüssel ist erforderlich.");
        const string operation = "instrument.save";
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { body, tag }, Json));
        if (await db.Commands.FindAsync([tenant.Id, actor.Key, operation, key], ct) is { } previous) return Replay(http, previous, hash);
        if (!Valid(body.Name, 160) || !Valid(body.Serial, 120) || !Valid(body.CertificateReference, 200) ||
            body.Name.Any(char.IsControl) || body.Serial.Any(char.IsControl) || body.CertificateReference.Any(char.IsControl) ||
            body.CalibratedOn.Year < 1900 || body.CalibratedOn > InspectionToday() || body.ValidUntil < body.CalibratedOn)
            return ApiProblem.Error(422, "invalid_instrument", "Bitte prüfen Sie Messgerät, Kalibrierdatum und Nachweisreferenz.");
        var latest = LatestInstruments(db, tenant.Id);
        var old = body.Id is Guid id ? await latest.SingleOrDefaultAsync(x => x.Id == id, ct) : null;
        if (body.Id.HasValue && old is null) return ApiProblem.NotFound();
        if (tag != Tag(old?.Revision ?? 0)) return ApiProblem.Error(412, "stale_revision", "Der Eintrag wurde inzwischen geändert.");
        if (old is not null && !string.Equals(old.Serial, body.Serial.Trim(), StringComparison.Ordinal))
            return ApiProblem.Error(422, "immutable_serial", "Die Seriennummer kann nicht geändert werden.");
        if (old is null && await latest.AnyAsync(x => x.Serial.ToLower() == body.Serial.Trim().ToLower(), ct))
            return ApiProblem.Error(409, "duplicate_serial", "Diese Seriennummer ist bereits registriert.");
        var now = DateTimeOffset.UtcNow;
        var row = new InstrumentVersion(tenant.Id, old?.Id ?? Guid.NewGuid(), (old?.Revision ?? 0) + 1,
            body.Name.Trim(), body.Serial.Trim(), body.CertificateReference.Trim(), body.CalibratedOn, body.ValidUntil, body.Active, actor.Membership!.Id, now);
        db.Add(row);
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor.Key, "instrument.save", row.Id, now));
        var command = new Command(tenant.Id, actor.Key, operation, key, hash, row.Id,
            JsonSerializer.Serialize(InstrumentView(row), Json), null, row.Revision, old is null ? 201 : 200);
        db.Commands.Add(command);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return Replay(http, command, hash);
    }
}

public sealed record InstrumentInput(Guid? Id, string Name, string Serial, string CertificateReference,
    DateOnly CalibratedOn, DateOnly ValidUntil, bool Active);
public sealed record InstrumentSnapshot(Guid Id, int Revision, string Name, string Serial, string CertificateReference,
    DateOnly CalibratedOn, DateOnly ValidUntil, DateOnly MeasuredOn);
