using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static bool OwnsRequestContact(HttpContext http, ServiceRequest request) =>
        !IdentitySessions.IsWorkforce(http.User) && Actor.Subject(http.User) is { } customer && request.CustomerKey == customer;

    private static bool ContactCorrectionOpen(ServiceRequest request) => request.State is "verified" or "triage";

    private static async Task<IResult> CorrectRequestContact(ServiceDb db, string slug, Guid id, RequestContactCorrection body,
        HttpContext http, CancellationToken ct)
    {
        if (IdentitySessions.IsWorkforce(http.User) || Actor.Subject(http.User) is not { } customer) return ApiProblem.Denied();
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await Lock(db, $"{tenant.Id}:request:{id}", ct);
        if (await FindRequest(db, tenant, id, ct) is not { } request || request.CustomerKey != customer ||
            !(await Actor.Read(db, tenant, http, ct)).CanRead(request)) return ApiProblem.NotFound();
        http.Response.Headers.CacheControl = "private, no-store";
        var tag = http.Request.Headers.IfMatch.ToString();
        if (tag.Length == 0)
            return ApiProblem.Error(428, "precondition_required", "Bitte laden Sie den aktuellen Stand des Vorgangs.");
        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (!Guid.TryParseExact(key, "D", out _))
            return ApiProblem.Error(400, "invalid_idempotency_key", "Ein gültiger Idempotenzschlüssel ist erforderlich.");
        var operation = $"request-contact:{id}";
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { body, tag }, Json));
        if (await db.Commands.FindAsync([tenant.Id, customer, operation, key], ct) is { } prior)
            return Replay(http, prior, fingerprint);
        if (tag != Tag(request.Revision))
            return ApiProblem.Error(412, "stale_revision", "Der Vorgang wurde inzwischen geändert.");
        if (!ContactCorrectionOpen(request) || await ErpOwnsRequest(db, tenant, request.Id, ct))
            return ApiProblem.Error(409, "request_contact_locked", "Bitte stimmen Sie spätere Kontaktänderungen mit dem Betrieb ab.");
        var name = body.Name?.Trim();
        var phone = body.Phone?.Trim();
        if (name is null && phone is null ||
            name is not null && (name.Length is < 2 or > 120 || name.Any(char.IsControl)) ||
            phone is not null && (phone.Length is < 5 or > 50 || phone.Count(char.IsAsciiDigit) < 5 ||
                phone.Any(c => !char.IsAsciiDigit(c) && !"+-()/ .".Contains(c))))
            return ApiProblem.Error(422, "invalid_request_contact", "Bitte prüfen Sie Name und Telefonnummer.");

        request.ContactName = name ?? request.ContactName;
        request.ContactPhone = phone ?? request.ContactPhone;
        request.Revision++;
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), customer, "privacy.request_contact.corrected", id, DateTimeOffset.UtcNow));
        var command = new Command(tenant.Id, customer, operation, key, fingerprint, id,
            JsonSerializer.Serialize(new { request.Id, request.Revision }, Json), null, request.Revision, 200);
        db.Commands.Add(command);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Replay(http, command, fingerprint);
    }

    private static async Task<IResult> ExportCustomerRequests(ServiceDb db, string slug, HttpContext http, CancellationToken ct)
    {
        if (IdentitySessions.IsWorkforce(http.User) || Actor.Subject(http.User) is not { } customer)
            return ApiProblem.Denied();
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        var exportedAt = DateTimeOffset.UtcNow;
        await using (var tx = await db.ForTenant(tenant.Id, ct))
        {
            db.Audit.Add(new(tenant.Id, Guid.NewGuid(), customer, "privacy.request_export.started", tenant.Id, exportedAt));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        http.Response.Headers.CacheControl = "private, no-store";
        return Results.Stream(async stream =>
        {
            await using var tx = await db.ForTenant(tenant.Id, ct);
            var actor = await Actor.Read(db, tenant, http, ct);
            var requests = CustomerExportRows(db, tenant.Id, customer, actor.CustomerOrganizations, ct);
            await JsonSerializer.SerializeAsync(stream, new { version = 1, tenant = tenant.Slug, exportedAt, requests }, Json, ct);
        }, "application/json", $"taskservice-{tenant.Slug}-requests.json");
    }

    private static async IAsyncEnumerable<CustomerRequestExport> CustomerExportRows(ServiceDb db, Guid tenant, string customer, Guid[] organizations,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var ownRecords = db.Requests.AsNoTracking().Where(request => request.TenantId == tenant && request.CustomerKey == customer &&
            (request.ErpCustomerId == null || organizations.Contains(request.ErpCustomerId.Value)))
            .OrderBy(request => request.CreatedAt).ThenBy(request => request.Id)
            .Select(request => new { request.Id, request.Title, request.Description, request.ServiceCategory,
                request.ContactName, request.ContactEmail, request.ContactPhone, request.IntakeAnswersJson, request.State, request.CreatedAt });
        await foreach (var row in ownRecords.AsAsyncEnumerable().WithCancellation(ct))
        {
            var answers = row.IntakeAnswersJson is null ? [] :
                JsonSerializer.Deserialize<RecordedAnswer[]>(row.IntakeAnswersJson, Json) ?? [];
            yield return new(row.Id, row.Title, row.Description, row.ServiceCategory, row.ContactName, row.ContactEmail,
                row.ContactPhone, answers, Workflow.CustomerState(row.State), row.CreatedAt);
        }
    }
}

public sealed record RequestContactCorrection(string? Name, string? Phone);

public sealed record CustomerRequestExport(Guid Id, string Title, string Description, string? Category, string? ContactName,
    string ContactEmail, string? ContactPhone, RecordedAnswer[] IntakeAnswers, string State, DateTimeOffset CreatedAt);
