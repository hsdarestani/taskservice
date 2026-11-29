using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static void MapInspectionPublications(RouteGroupBuilder group)
    {
        group.MapGet("/requests/{id:guid}/inspection-publication", ReadInspectionPublication);
        group.MapPost("/requests/{id:guid}/inspection-publication/commands", ChangeInspectionPublication)
            .WithMetadata(new RequestSizeLimitAttribute(8192));
        group.MapGet("/requests/{id:guid}/inspection-publication/versions/{revision:int}/pdf", DownloadCustomerProtocol);
    }

    private static async Task<bool> CanPublishInspection(ServiceDb db, Tenant tenant, Actor actor, CancellationToken ct) =>
        actor.IsCompany && await db.ReportPermissions.AnyAsync(x => x.TenantId == tenant.Id &&
            x.MemberId == actor.Membership!.Id && x.Permission == "report.publish", ct);

    private static Task<InspectionPublication?> LatestPublication(ServiceDb db, Guid tenant, Guid request, CancellationToken ct) =>
        db.Set<InspectionPublication>().AsNoTracking().Where(x => x.TenantId == tenant && x.RequestId == request)
            .OrderByDescending(x => x.Sequence).FirstOrDefaultAsync(ct);

    private static bool PublishedFor(InspectionPublication? publication, ServiceRequest request, Actor actor) =>
        publication is { Action: "publish" } && request.CustomerKey is not null &&
        request.CustomerKey == actor.Key && publication.RecipientKey == actor.Key && !actor.IsCompany && !actor.IsTechnician;

    private static async Task<IResult> ReadInspectionPublication(ServiceDb db, string slug, Guid id, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await Lock(db, $"{tenant.Id}:request:{id}", ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (await FindRequest(db, tenant, id, ct) is not { } request || !actor.CanRead(request)) return ApiProblem.NotFound();
        var policy = await ElectricalFeatures.LoadPolicy(db, tenant, ct);
        var latest = await LatestPublication(db, tenant.Id, id, ct);
        var available = policy.AvailableFor(actor, ElectricalFeatures.Inspections, false);
        http.Response.Headers.CacheControl = "private, no-store";
        if (!InspectionStaff(actor, request))
        {
            return Results.Ok(new { published = available && PublishedFor(latest, request, actor)
                ? new { revision = latest!.Revision, publishedAt = latest.At } : null });
        }
        var permitted = await CanPublishInspection(db, tenant, actor, ct);
        if (!available && !permitted) return ApiProblem.NotFound();
        var docs = available ? await db.Set<InspectionCustomerFile>().AsNoTracking()
            .Where(x => x.TenantId == tenant.Id && x.RequestId == id)
            .OrderByDescending(x => x.Revision).Take(30).Select(x => new { x.Revision, x.CreatedAt, x.Checksum }).ToListAsync(ct) : [];
        http.Response.Headers.ETag = Tag(latest?.Sequence ?? 0);
        return Results.Ok(new
        {
            revision = latest?.Sequence ?? 0,
            canPublish = available && permitted && request.CustomerKey is not null,
            canRevoke = permitted && latest?.Action == "publish",
            recipientChanged = latest?.Action == "publish" && latest.RecipientKey != request.CustomerKey,
            publishedRevision = latest?.Action == "publish" ? (int?)latest.Revision : null,
            processingAvailable = available,
            versions = docs.Select(x => new { x.Revision, x.CreatedAt, sha256 = Convert.ToHexString(x.Checksum).ToLowerInvariant() })
        });
    }

    private static async Task<IResult> ChangeInspectionPublication(ServiceDb db, string slug, Guid id,
        InspectionPublicationInput body, HttpContext http, IDataProtectionProvider protection, IConfiguration config, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(hashtextextended('electrical:policy',0))", ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended({"platform:" + slug},0))", ct);
        await Lock(db, $"{tenant.Id}:request:{id}", ct);
        if (await FindTenant(db, slug, ct) is not { } current) return ApiProblem.NotFound();
        var actor = await Actor.Read(db, current, http, ct);
        if (await FindRequest(db, current, id, ct) is not { } request || !actor.CanRead(request)) return ApiProblem.NotFound();
        if (!await CanPublishInspection(db, current, actor, ct)) return ApiProblem.Denied();
        if (body.Action is not ("publish" or "revoke")) return ApiProblem.Error(422, "invalid_publication", "Ungültige Veröffentlichungsaktion.");
        if (body.Action == "publish" && !(await ElectricalFeatures.LoadPolicy(db, current, ct)).AvailableFor(actor, ElectricalFeatures.Inspections, false))
            return ApiProblem.NotFound();
        var tag = http.Request.Headers.IfMatch.ToString();
        if (tag.Length == 0) return ApiProblem.Error(428, "precondition_required", "Bitte laden Sie den aktuellen Stand.");
        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (!Guid.TryParseExact(key, "D", out _)) return ApiProblem.Error(400, "invalid_idempotency_key", "Ein gültiger Idempotenzschlüssel ist erforderlich.");
        var operation = $"inspection.publication:{id}";
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { body, tag }, Json));
        if (await db.Commands.FindAsync([tenant.Id, actor.Key, operation, key], ct) is { } previous) return Replay(http, previous, hash);
        var latest = await LatestPublication(db, tenant.Id, id, ct);
        if (tag != Tag(latest?.Sequence ?? 0)) return ApiProblem.Error(412, "stale_revision", "Der Eintrag wurde inzwischen geändert.");
        if (!ValidMultilineText(body.Reason, 1000)) return ApiProblem.Error(422, "publication_reason", "Bitte begründen Sie die Veröffentlichung oder den Widerruf.");
        string recipient;
        if (body.Action == "publish")
        {
            if (request.CustomerKey is null || body.Attested != true)
                return ApiProblem.Error(422, "publication_confirmation", "Ein zugeordnetes Kundenkonto und die ausdrückliche Prüfung der Kundenfassung sind erforderlich.");
            var file = await db.Set<InspectionCustomerFile>().AsNoTracking().SingleOrDefaultAsync(
                x => x.TenantId == tenant.Id && x.RequestId == id && x.Revision == body.Revision, ct);
            var newest = await db.Set<InspectionCustomerFile>().AsNoTracking().Where(x => x.TenantId == tenant.Id && x.RequestId == id)
                .MaxAsync(x => (int?)x.Revision, ct);
            if (file is null || newest != body.Revision || !CryptographicOperations.FixedTimeEquals(file.Checksum, SHA256.HashData(file.Content)))
                return ApiProblem.Error(409, "publication_version", "Nur die aktuelle unveränderte Kundenfassung kann veröffentlicht werden.");
            if (latest is { Action: "publish" } && latest.Revision == body.Revision && latest.RecipientKey == request.CustomerKey)
                return ApiProblem.Error(409, "publication_version", "Diese Kundenfassung ist bereits veröffentlicht.");
            recipient = request.CustomerKey;
        }
        else
        {
            if (latest is not { Action: "publish" } || latest.Revision != body.Revision)
                return ApiProblem.Error(409, "publication_version", "Diese Kundenfassung ist nicht veröffentlicht.");
            recipient = latest.RecipientKey;
        }
        var now = DateTimeOffset.UtcNow;
        var sequence = (latest?.Sequence ?? 0) + 1;
        db.Add(new InspectionPublication(tenant.Id, id, sequence, body.Revision, body.Action, recipient, actor.Membership!.Id, body.Reason.Trim(), now));
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor.Key, $"inspection.publication.{body.Action}.v{body.Revision}", id, now));
        // Match existing document notifications: a generic sign-in link, never a PDF or technical data.
        // Queue atomically with the publication; an idempotent replay never creates another message.
        if (body.Action == "publish" &&
            Uri.TryCreate(config["PublicBaseUrl"], UriKind.Absolute, out var publicBase) &&
            publicBase.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(publicBase.UserInfo) &&
            (!string.IsNullOrWhiteSpace(config["Mail:Host"]) || NativeIdentity.MailHeld(config)))
        {
            var link = new Uri(publicBase, $"/unternehmen/{slug}/anfragen/{id}");
            Workflow.QueueMail(db, tenant.Id, protection, request.ContactEmail,
                "Ein neues Dokument ist verfügbar",
                $"Melden Sie sich an, um Ihre Dokumente einzusehen: {link}", NativeIdentity.MailHeld(config));
        }
        var command = new Command(tenant.Id, actor.Key, operation, key, hash, id,
            JsonSerializer.Serialize(new { revision = sequence, publishedRevision = body.Action == "publish" ? (int?)body.Revision : null }, Json), null, sequence, 200);
        db.Commands.Add(command);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return Replay(http, command, hash);
    }

    private static async Task<IResult> DownloadCustomerProtocol(ServiceDb db, string slug, Guid id, int revision, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await Lock(db, $"{tenant.Id}:request:{id}", ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (await FindRequest(db, tenant, id, ct) is not { } request || !actor.CanRead(request) ||
            !(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.Inspections, false))
            return ApiProblem.NotFound();
        var publication = await LatestPublication(db, tenant.Id, id, ct);
        if (!InspectionStaff(actor, request) && !(PublishedFor(publication, request, actor) && publication!.Revision == revision))
            return ApiProblem.NotFound();
        var file = await db.Set<InspectionCustomerFile>().AsNoTracking().SingleOrDefaultAsync(
            x => x.TenantId == tenant.Id && x.RequestId == id && x.Revision == revision, ct);
        if (file is null) return ApiProblem.NotFound();
        if (!CryptographicOperations.FixedTimeEquals(file.Checksum, SHA256.HashData(file.Content)))
            return ApiProblem.Error(503, "document_unavailable", "Der Beleg ist vorübergehend nicht verfügbar.");
        http.Response.Headers.CacheControl = "private, no-store";
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor.Key, $"inspection.customer.download.v{revision}", id, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return Results.File(file.Content, "application/pdf", $"Elektropruefprotokoll-Kundenfassung-{id:N}-V{revision}.pdf");
    }
}
public sealed record InspectionPublicationInput(string Action, int Revision, string Reason, bool? Attested);
