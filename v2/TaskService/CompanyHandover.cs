using System.Data;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static async Task<IResult> ExportCompanyHandover(ServiceDb db, string slug, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        var generated = DateTimeOffset.UtcNow;
        await using (var tx = await db.ForTenant(tenant.Id, ct))
        {
            var actor = await Actor.Read(db, tenant, http, ct);
            if (actor.Membership?.Role != "admin" || actor.BranchId is not null) return ApiProblem.Denied();
            var policy = await ElectricalFeatures.LoadPolicy(db, tenant, ct);
            if (!policy.AvailableFor(actor, ElectricalFeatures.CompanyHandover, false)) return ApiProblem.NotFound();
            db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor.Key, "company.handover.started", tenant.Id, generated));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        // Recheck authorizations against the same snapshot used for every download row.
        await using var snapshotTransaction = await db.ForTenant(tenant.Id, ct, IsolationLevel.RepeatableRead);
        if (await FindTenant(db, slug, ct) is not { } snapshot || snapshot.Id != tenant.Id) return ApiProblem.NotFound();
        var snapshotActor = await Actor.Read(db, snapshot, http, ct);
        if (snapshotActor.Membership?.Role != "admin" || snapshotActor.BranchId is not null) return ApiProblem.Denied();
        var snapshotPolicy = await ElectricalFeatures.LoadPolicy(db, snapshot, ct);
        if (!snapshotPolicy.AvailableFor(snapshotActor, ElectricalFeatures.CompanyHandover, false)) return ApiProblem.NotFound();
        var offices = await db.Set<Branch>().AsNoTracking().Where(branch => branch.TenantId == snapshot.Id)
            .OrderBy(branch => branch.Id).Select(branch => new CompanyHandoverOffice(branch.Id, branch.Name, branch.Active)).ToArrayAsync(ct);
        var catalog = ElectricalFeatures.Services.Where(snapshotPolicy.Offered)
            .Select(service => new CompanyHandoverService(service.Id, service.Label)).ToArray();
        var inventory = new CompanyHandoverInventory(1, generated,
            new(snapshot.Slug, snapshot.Name, snapshot.Accent, snapshot.LogoVersion, snapshot.PlanCode, snapshot.Revision),
            catalog, offices, CompanyHandoverRows(db, snapshot.Id, ct));
        var disposition = new ContentDispositionHeaderValue("attachment");
        disposition.SetHttpFileName($"taskservice-{snapshot.Slug}-handover-inventory.json");
        http.Response.Headers.ContentDisposition = disposition.ToString();
        http.Response.Headers.CacheControl = "private, no-store";
        http.Response.ContentType = "application/json; charset=utf-8";
        await JsonSerializer.SerializeAsync(http.Response.Body, inventory, Json, ct);
        return Results.Empty;
    }

    private static async IAsyncEnumerable<CompanyHandoverRequest> CompanyHandoverRows(ServiceDb db, Guid tenant,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var query = db.Requests.AsNoTracking().Where(row => row.TenantId == tenant).OrderBy(row => row.Id)
            .Select(row => new CompanyHandoverRequest(row.Id, row.ServiceCategory, row.State, row.Revision, row.CreatedAt,
                db.Reports.Where(report => report.TenantId == tenant && report.RequestId == row.Id)
                    .Select(report => report.PublishedVersion).FirstOrDefault(),
                db.Invoices.Count(invoice => invoice.TenantId == tenant && invoice.RequestId == row.Id && invoice.PublishedVersion != null)));
        await foreach (var row in query.AsAsyncEnumerable().WithCancellation(ct)) yield return row;
    }
}

public sealed record CompanyHandoverInventory(int Version, DateTimeOffset Generated, CompanyHandoverCompany Company,
    CompanyHandoverService[] Catalog, CompanyHandoverOffice[] Offices, IAsyncEnumerable<CompanyHandoverRequest> Requests);
public sealed record CompanyHandoverCompany(string Slug, string Name, string Accent, int? LogoVersion, string PlanCode, int Revision);
public sealed record CompanyHandoverService(string Id, string Label);
public sealed record CompanyHandoverOffice(Guid Id, string Name, bool Active);
public sealed record CompanyHandoverRequest(Guid Id, string? Category, string State, int Revision, DateTimeOffset CreatedAt,
    int? PublishedReportVersion, int PublishedInvoices);
