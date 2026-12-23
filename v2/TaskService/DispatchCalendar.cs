using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static async Task<IResult> DispatchAvailability(ServiceDb db, string slug, string start, string end,
        string? startFold, string? endFold, Guid? cursor, Guid? requestId, Guid? technicianId,
        HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (!actor.IsCompany) return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.Dispatch, true))
            return ApiProblem.NotFound();
        if (Workflow.ResolveBerlinSlot(start, startFold) is not { Year: >= 1900 and <= 2100 } localStart ||
            Workflow.ResolveBerlinSlot(end, endFold) is not { Year: >= 1900 and <= 2100 } localEnd || localEnd <= localStart ||
            localEnd - localStart > TimeSpan.FromDays(1))
            return ApiProblem.Error(422, "invalid_availability_slot", "Bitte wählen Sie einen gültigen Zeitraum von höchstens 24 Stunden.");
        var from = localStart.ToUniversalTime();
        var until = localEnd.ToUniversalTime();
        var members = db.Members.AsNoTracking().Where(m => m.TenantId == tenant.Id && m.Role == "technician" && m.Active);
        if (requestId is { } id)
        {
            var request = await FindRequest(db, tenant, id, ct);
            if (request is null || request.State is not ("triage" or "assigned" or "scheduled"))
                return ApiProblem.NotFound();
            technicianId ??= request.TechnicianId;
            if (!technicianId.HasValue) return ApiProblem.NotFound();
        }
        if (technicianId is { } selected) members = members.Where(m => m.Id == selected);
        if (cursor is { } after) members = members.Where(m => m.Id.CompareTo(after) > 0);
        var rows = await members.OrderBy(m => m.Id).Take(51).Select(m => new { m.Id, m.Name,
            Schedule = db.Set<WorkingAvailability>().Where(s => s.TenantId == tenant.Id && s.TechnicianId == m.Id)
                .Select(s => s.ScheduleJson).FirstOrDefault(),
            Booked = db.Appointments.Any(a => a.TenantId == tenant.Id && a.TechnicianId == m.Id &&
                !a.Cancelled && a.StartsAt < until && a.EndsAt > from &&
                (!requestId.HasValue || a.RequestId != requestId)) }).ToListAsync(ct);
        return Results.Ok(new
        {
            Items = rows.Take(50).Select(m => new { m.Id, m.Name, m.Booked, Unavailable = WorkingConflict(ReadSchedule(m.Schedule), from, until) }),
            Next = rows.Count > 50 ? rows[49].Id : (Guid?)null
        });
    }

    private static async Task<IResult> DispatchCalendar(ServiceDb db, string slug, DateOnly date, string? view,
        DateTimeOffset? after, Guid? cursor, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant)
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (!actor.IsCompany && !actor.IsTechnician)
            return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.Dispatch, true))
            return ApiProblem.NotFound();
        if (view is not (null or "day" or "week" or "month") || date.Year is < 1900 or > 2100 ||
            (after is null) != (cursor is null))
            return ApiProblem.Error(422, "invalid_range", "Bitte wählen Sie einen gültigen Kalenderzeitraum.");

        var first = view switch
        {
            "week" => date.AddDays(-(((int)date.DayOfWeek + 6) % 7)),
            "month" => new DateOnly(date.Year, date.Month, 1), _ => date
        };
        var last = view == "month" ? first.AddMonths(1) : first.AddDays(view == "week" ? 7 : 1);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        DateTimeOffset Midnight(DateOnly day) => TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), zone);
        var from = Midnight(first);
        var until = Midnight(last);
        var appointments = db.Appointments.AsNoTracking().Where(a => a.TenantId == tenant.Id && !a.Cancelled &&
            a.StartsAt < until && a.EndsAt > from);
        if (actor.IsTechnician)
            appointments = appointments.Where(a => a.TechnicianId == actor.Membership!.Id);
        if (after is { } timestamp && cursor is { } id)
        {
            var utc = timestamp.ToUniversalTime();
            appointments = appointments.Where(a => a.StartsAt > utc || a.StartsAt == utc && a.Id.CompareTo(id) > 0);
        }
        var rows = await (from a in appointments
            join r in db.Requests on new { a.TenantId, Id = a.RequestId } equals new { r.TenantId, r.Id }
            join m in db.Members on new { a.TenantId, Id = a.TechnicianId } equals new { m.TenantId, m.Id }
            where !actor.IsTechnician || r.TechnicianId == a.TechnicianId
            orderby a.StartsAt, a.Id
            select new { a.Id, a.RequestId, r.Title, a.StartsAt, a.EndsAt, a.ArrivalStatus,
                Technician = m.Name, r.Revision, CanMove = actor.IsCompany && r.State == "scheduled" && r.TechnicianId == a.TechnicianId, r.State }).Take(101).ToListAsync(ct);
        return Results.Ok(new { First = first, Until = last, Items = rows.Take(100),
            Next = rows.Count > 100 ? new { after = rows[99].StartsAt, cursor = rows[99].Id } : null });
    }
}
