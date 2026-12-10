using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static void MapNotificationPreferences(RouteGroupBuilder group)
    {
        group.MapGet("/notification-preferences", ReadNotificationPreferences);
        group.MapPost("/notification-preferences", SetNotificationPreferences)
            .WithMetadata(new RequestSizeLimitAttribute(1024));
    }

    private static async Task<IResult> ReadNotificationPreferences(ServiceDb db, string slug, HttpContext http, CancellationToken ct)
    {
        if (IdentitySessions.IsWorkforce(http.User) || Actor.Subject(http.User) is not { } customer)
            return ApiProblem.Denied();
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        return Results.Ok(new { documentEmail = await DocumentNotifications.EmailEnabled(db, tenant.Id, customer, ct) });
    }

    private static async Task<IResult> SetNotificationPreferences(ServiceDb db, string slug, DocumentPreferenceInput body,
        HttpContext http, CancellationToken ct)
    {
        if (IdentitySessions.IsWorkforce(http.User) || Actor.Subject(http.User) is not { } customer)
            return ApiProblem.Denied();
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        if (body.DocumentEmail is not { } enabled)
            return ApiProblem.Error(422, "missing_preference", "Wähle eine Einstellung für E-Mail-Benachrichtigungen.");
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ts.notification_preferences (tenant_id,customer_key,document_email)
            VALUES ({tenant.Id},{customer},{enabled})
            ON CONFLICT (tenant_id,customer_key) DO UPDATE SET document_email=EXCLUDED.document_email
            """, ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { documentEmail = enabled });
    }
}

public sealed record DocumentPreferenceInput(bool? DocumentEmail);
public sealed record DocumentNotice(string Kind, Guid RequestId, Guid ObjectId, int Version, string CustomerKey);

public static class DocumentNotifications
{
    internal static async Task<bool> EmailEnabled(ServiceDb db, Guid tenant, string customer, CancellationToken ct) =>
        !await db.Set<NotificationPreference>().AnyAsync(p => p.TenantId == tenant && p.CustomerKey == customer && !p.DocumentEmail, ct);

    internal static async Task Queue(ServiceDb db, Tenant tenant, ServiceRequest request, string kind, Guid objectId, int version,
        IDataProtectionProvider protection, IConfiguration config, CancellationToken ct)
    {
        if (request.CustomerKey is not { } customer) return;
        var notice = new DocumentNotice(kind, request.Id, objectId, version, customer);
        await PushSubscriptions.Queue(db, tenant.Id, notice, protection, config, ct);
        if (!Uri.TryCreate(config["PublicBaseUrl"], UriKind.Absolute, out var publicBase) ||
            publicBase.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(publicBase.UserInfo) ||
            string.IsNullOrWhiteSpace(config["Mail:Host"]) && !NativeIdentity.MailHeld(config) ||
            !await EmailEnabled(db, tenant.Id, customer, ct))
            return;

        var link = new Uri(publicBase, $"/unternehmen/{tenant.Slug}/konto");
        Workflow.QueueMail(db, tenant.Id, protection, request.ContactEmail, "Ein neues Dokument ist verfügbar",
            $"Melden Sie sich an, um Ihre Dokumente einzusehen: {link}", NativeIdentity.MailHeld(config),
            notice);
    }

    public static async Task<bool> CanDeliver(ServiceDb db, Guid tenant, MailPayload mail, CancellationToken ct)
    {
        if (mail.Document is not { } notice) return true;
        await using var tx = await db.ForTenant(tenant, ct);
        if (!await EmailEnabled(db, tenant, notice.CustomerKey, ct) ||
            !await db.Requests.AnyAsync(r => r.TenantId == tenant && r.Id == notice.RequestId &&
                r.CustomerKey == notice.CustomerKey && r.ContactEmail == mail.To, ct))
            return false;

        return await IsPublished(db, tenant, notice, ct);
    }

    internal static async Task<bool> IsPublished(ServiceDb db, Guid tenant, DocumentNotice notice, CancellationToken ct)
    {
        switch (notice.Kind)
        {
            case "inspection":
                var active = await db.Set<InspectionPublication>()
                    .Where(p => p.TenantId == tenant && p.RequestId == notice.RequestId)
                    .OrderByDescending(p => p.Sequence)
                    .Select(p => new { p.Action, p.Revision, p.RecipientKey })
                    .FirstOrDefaultAsync(ct);
                return active is { Action: "publish" } && active.Revision == notice.Version && active.RecipientKey == notice.CustomerKey;
            case "report":
                return await db.ReportVersions.AnyAsync(v => v.TenantId == tenant && v.RequestId == notice.RequestId &&
                    v.Version == notice.Version && v.Status == "published" && v.RecipientKey == notice.CustomerKey, ct);
            case "invoice":
                return await db.InvoiceVersions.AnyAsync(v => v.TenantId == tenant && v.InvoiceId == notice.ObjectId &&
                    v.Version == notice.Version && v.Status == "published" && v.RecipientKey == notice.CustomerKey, ct);
            default:
                return false;
        }
    }
}
