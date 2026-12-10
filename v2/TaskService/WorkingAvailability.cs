using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public sealed record WorkingHours(int Day, string Start, string End);
public sealed record UnavailablePeriod(string Start, string End, string? StartFold = null, string? EndFold = null);
public sealed record WorkingSchedule(bool RestrictHours, WorkingHours[] Hours, UnavailablePeriod[] Absences);

public static partial class Endpoints
{
    private static readonly WorkingSchedule OpenSchedule = new(false, [], []);
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static WorkingSchedule ReadSchedule(string? json) =>
        json is null ? OpenSchedule : JsonSerializer.Deserialize<WorkingSchedule>(json, Json)!;

    private static bool ValidSchedule(WorkingSchedule schedule)
    {
        if (schedule.Hours is not { Length: <= 28 } || schedule.Absences is not { Length: <= 60 } ||
            schedule.Hours.Any(h => h is not { Day: >= 1 and <= 7 } ||
                !TryClock(h.Start, false, out var from) || !TryClock(h.End, true, out var until) || until <= from))
            return false;
        foreach (var group in schedule.Hours.GroupBy(h => h.Day))
        {
            var end = "";
            foreach (var hours in group.OrderBy(h => h.Start, StringComparer.Ordinal))
            {
                if (string.CompareOrdinal(hours.Start, end) < 0) return false;
                end = hours.End;
            }
        }
        return schedule.Absences.All(a => a is not null &&
            Workflow.ResolveBerlinSlot(a.Start, a.StartFold) is { Year: >= 1900 and <= 2100 } start &&
            Workflow.ResolveBerlinSlot(a.End, a.EndFold) is { Year: >= 1900 and <= 2100 } end &&
            end > start && end - start <= TimeSpan.FromDays(366));
    }

    private static bool TryClock(string value, bool end, out TimeSpan time)
    {
        if (end && value == "24:00")
        {
            time = TimeSpan.FromDays(1);
            return true;
        }
        return TimeSpan.TryParseExact(value, @"hh\:mm", CultureInfo.InvariantCulture, out time);
    }

    internal static string? WorkingConflict(WorkingSchedule schedule, DateTimeOffset from, DateTimeOffset until)
    {
        if (schedule.Absences.Any(a => Workflow.ResolveBerlinSlot(a.Start, a.StartFold) < until &&
            Workflow.ResolveBerlinSlot(a.End, a.EndFold) > from))
            return "absence";
        if (!schedule.RestrictHours) return null;

        var offset = Berlin.GetUtcOffset(from);
        if (offset == Berlin.GetUtcOffset(until.AddTicks(-1)))
            return Covered(from, until, offset) ? null : "outside_hours";

        // A service appointment lasts at most 24 hours, so it contains at most one Berlin transition.
        var left = from.UtcTicks;
        var right = until.UtcTicks;
        while (right - left > 1)
        {
            var middle = left + (right - left) / 2;
            if (Berlin.GetUtcOffset(new DateTimeOffset(middle, TimeSpan.Zero)) == offset) left = middle;
            else right = middle;
        }
        var transition = new DateTimeOffset(right, TimeSpan.Zero);
        return Covered(from, transition, offset) && Covered(transition, until, Berlin.GetUtcOffset(transition))
            ? null : "outside_hours";

        bool Covered(DateTimeOffset first, DateTimeOffset last, TimeSpan currentOffset)
        {
            var cursor = first.UtcDateTime + currentOffset;
            var end = last.UtcDateTime + currentOffset;
            while (cursor < end)
            {
                var day = ((int)cursor.DayOfWeek + 6) % 7 + 1;
                var midnight = cursor.Date;
                var coveredUntil = cursor;
                foreach (var hours in schedule.Hours.Where(h => h.Day == day).OrderBy(h => h.Start, StringComparer.Ordinal))
                {
                    TryClock(hours.Start, false, out var start);
                    TryClock(hours.End, true, out var finish);
                    if (midnight + start <= coveredUntil && midnight + finish > coveredUntil)
                        coveredUntil = midnight + finish;
                }
                if (coveredUntil >= end) return true;
                if (coveredUntil != midnight.AddDays(1)) return false;
                cursor = coveredUntil;
            }
            return true;
        }
    }

    private static async Task<IResult> GetWorkingAvailability(ServiceDb db, string slug, Guid? technician,
        HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (actor.IsTechnician) technician ??= actor.Membership!.Id;
        if (technician is not { } member || !actor.IsCompany && !(actor.IsTechnician && actor.Membership!.Id == member))
            return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.Dispatch, true) ||
            !await ActiveTechnician(db, tenant.Id, member, ct))
            return ApiProblem.NotFound();

        var row = await db.Set<WorkingAvailability>().FindAsync([tenant.Id, member], ct);
        http.Response.Headers.ETag = Tag(row?.Revision ?? 0);
        return Results.Ok(new { revision = row?.Revision ?? 0, schedule = ReadSchedule(row?.ScheduleJson) });
    }

    private static Task<bool> ActiveTechnician(ServiceDb db, Guid tenant, Guid technician, CancellationToken ct) =>
        db.Members.AnyAsync(x => x.TenantId == tenant && x.Id == technician && x.Role == "technician" && x.Active, ct);

    private static async Task LockFeaturePolicy(ServiceDb db, string slug, CancellationToken ct)
    {
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(hashtextextended('electrical:policy',0))", ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock_shared(hashtextextended({"platform:" + slug},0))", ct);
    }

    private static async Task<bool> DispatchWriteAllowed(ServiceDb db, string slug, Actor actor, CancellationToken ct)
    {
        await LockFeaturePolicy(db, slug, ct);
        return await FindTenant(db, slug, ct) is { } current &&
            (await ElectricalFeatures.LoadPolicy(db, current, ct)).AvailableFor(actor, ElectricalFeatures.Dispatch, true);
    }

    private static async Task<IResult> SaveWorkingAvailability(ServiceDb db, string slug, Guid technician,
        WorkingSchedule schedule, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (!actor.IsCompany) return ApiProblem.Denied();
        if (!await DispatchWriteAllowed(db, slug, actor, ct)) return ApiProblem.NotFound();
        await Lock(db, $"{tenant.Id}:technician:{technician}", ct);
        if (!await ActiveTechnician(db, tenant.Id, technician, ct)) return ApiProblem.NotFound();

        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (!Guid.TryParseExact(key, "D", out _))
            return ApiProblem.Error(400, "invalid_idempotency_key", "Ein gültiger Idempotenzschlüssel ist erforderlich.");
        var tag = http.Request.Headers.IfMatch.ToString();
        if (tag.Length == 0) return ApiProblem.Error(428, "precondition_required", "Bitte laden Sie den aktuellen Stand des Vorgangs.");
        var operation = $"working-availability:{technician}";
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { schedule, tag }, Json));
        if (await db.Commands.FindAsync([tenant.Id, actor.Key, operation, key], ct) is { } prior)
            return Replay(http, prior, fingerprint);

        var rows = db.Set<WorkingAvailability>();
        var row = await rows.FindAsync([tenant.Id, technician], ct);
        if (tag != Tag(row?.Revision ?? 0))
            return ApiProblem.Error(412, "stale_availability", "Die Einsatzverfügbarkeit wurde inzwischen geändert.");
        if (!ValidSchedule(schedule))
            return ApiProblem.Error(422, "invalid_working_schedule", "Prüfen Sie Arbeitszeiten und Abwesenheiten in Berliner Zeit.");

        var now = DateTimeOffset.UtcNow;
        var bookings = db.Appointments.AsNoTracking().Where(a => a.TenantId == tenant.Id && a.TechnicianId == technician &&
            !a.Cancelled && a.EndsAt > now).Select(a => new { a.StartsAt, a.EndsAt }).AsAsyncEnumerable();
        await foreach (var booking in bookings.WithCancellation(ct))
        {
            if (WorkingConflict(schedule, booking.StartsAt, booking.EndsAt) is not null)
                return ApiProblem.Error(409, "working_schedule_conflict", "Die Verfügbarkeit überschneidet sich mit einem bestehenden Termin. Ändern Sie zuerst den Termin.");
        }

        if (row is null)
        {
            row = new(tenant.Id, technician);
            rows.Add(row);
        }
        row.ScheduleJson = JsonSerializer.Serialize(schedule, Json);
        row.Revision++;
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor.Key, "dispatch.working_availability.changed", technician, now));
        var command = new Command(tenant.Id, actor.Key, operation, key, fingerprint, technician,
            JsonSerializer.Serialize(new { revision = row.Revision, schedule }, Json), null, row.Revision, 200);
        db.Commands.Add(command);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Replay(http, command, fingerprint);
    }
}
