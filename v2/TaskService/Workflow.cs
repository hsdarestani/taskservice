using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static class Workflow
{
    public static IReadOnlyList<string> Actions(ServiceRequest request, Actor actor, Appointment? appointment)
    {
        if (request.ProspectState is not null && request.ProspectForwardedAt is null) return [];
        var owns = actor.Key != Actor.Guest.Key && actor.Key == request.CustomerKey;
        var assigned = actor.IsTechnician && actor.Membership!.Id == request.TechnicianId;
        IReadOnlyList<string> actions = request.State switch
        {
            "verified" when actor.IsCompany => ["triage", "cancel"],
            "triage" when actor.IsCompany => ["request_information", "assign", "cancel"],
            "assigned" when actor.IsCompany => ["request_information", "assign", "schedule", "cancel"],
            "scheduled" when actor.IsCompany => ["assign", "schedule", "appointment_note", "start", "cancel"],
            "scheduled" when assigned => ["start", "arrival"],
            "in_progress" when actor.IsCompany => ["complete", "cancel"],
            "awaiting_customer" when actor.IsCompany || owns => ["resume"],
            "completed" or "cancelled" when actor.IsCompany => ["reopen"],
            _ => []
        };
        return owns && request.State == "scheduled" &&
            appointment is { CustomerConfirmedAt: null } && appointment.StartsAt > DateTimeOffset.UtcNow
            ? [.. actions, "confirm_appointment"]
            : actions;
    }

    public static DateTimeOffset? ResolveBerlinSlot(string? value, string? fold)
    {
        if (!DateTime.TryParseExact(value, "yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return null;
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        if (zone.IsInvalidTime(local))
            return null;
        if (!zone.IsAmbiguousTime(local))
            return new DateTimeOffset(local, zone.GetUtcOffset(local));
        var offsets = zone.GetAmbiguousTimeOffsets(local);
        return fold switch
        {
            "earlier" => new DateTimeOffset(local, offsets.Max()),
            "later" => new DateTimeOffset(local, offsets.Min()),
            _ => null
        };
    }

    internal static bool SupportsEditionAction(Tenant tenant, string action) =>
        ElectricalFeatures.SupportsEdition(tenant, ElectricalFeatures.Dispatch) ||
        action is "triage" or "request_information" or "resume";

    public static string CustomerState(string state) => state switch
    {
        "received" or "verified" => "received",
        "triage" or "assigned" => "under_review",
        _ => state
    };

    public static void Record(ServiceDb db, ServiceRequest request, Actor actor, string action, string? privateNote = null)
    {
        var now = DateTimeOffset.UtcNow;
        db.History.Add(new(request.TenantId, request.Id, request.Revision, request.State, now) { PrivateNote = privateNote });
        db.Audit.Add(new(request.TenantId, Guid.NewGuid(), actor.Key, action, request.Id, now));
    }

    public static Guid QueueMail(ServiceDb db, Guid tenant, IDataProtectionProvider provider, string to,
        string subject, string content, bool hold = false, DocumentNotice? document = null)
    {
        var kind = hold ? "mail_held" : document is null ? "mail" : "mail_document";
        var id = Guid.NewGuid();
        db.Outbox.Add(new(tenant, id, kind, ProtectMail(provider, to, subject, content, document), DateTimeOffset.UtcNow));
        return id;
    }

    internal static string ProtectMail(IDataProtectionProvider provider, string to, string subject, string content,
        DocumentNotice? document = null) =>
        provider.CreateProtector("taskservice-outbox-mail-v1").Protect(JsonSerializer.Serialize(new MailPayload(to, subject, content, document)));
}

public sealed record MailPayload(string To, string Subject, string Content, DocumentNotice? Document = null);
