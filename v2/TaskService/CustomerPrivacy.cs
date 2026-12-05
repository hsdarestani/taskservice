using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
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
            var requests = CustomerExportRows(db, tenant.Id, customer, ct);
            await JsonSerializer.SerializeAsync(stream, new { version = 1, tenant = tenant.Slug, exportedAt, requests }, Json, ct);
        }, "application/json", $"taskservice-{tenant.Slug}-requests.json");
    }

    private static async IAsyncEnumerable<CustomerRequestExport> CustomerExportRows(ServiceDb db, Guid tenant, string customer,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var ownRecords = db.Requests.AsNoTracking().Where(request => request.TenantId == tenant && request.CustomerKey == customer)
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

public sealed record CustomerRequestExport(Guid Id, string Title, string Description, string? Category, string? ContactName,
    string ContactEmail, string? ContactPhone, RecordedAnswer[] IntakeAnswers, string State, DateTimeOffset CreatedAt);
