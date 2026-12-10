using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static void MapPrivacyCases(RouteGroupBuilder group)
    {
        group.MapGet("/requests/{id:guid}/privacy/cases", ReadOwnPrivacyCases).Produces<PrivacyCaseView[]>()
            .ProducesProblem(403).ProducesProblem(404);
        group.MapPost("/requests/{id:guid}/privacy/cases", CreatePrivacyCase)
            .WithMetadata(new RequestSizeLimitAttribute(1024)).RequireRateLimiting("customer-export")
            .Produces<PrivacyCaseView>(201).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(422);
        group.MapGet("/privacy/cases", ReadCompanyPrivacyCases).Produces<PrivacyCasePage>().ProducesProblem(403).ProducesProblem(404);
        group.MapPost("/privacy/cases/{id:guid}/commands", ChangePrivacyCase)
            .WithMetadata(new RequestSizeLimitAttribute(1024)).Produces<PrivacyCaseView>()
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(412).ProducesProblem(422).ProducesProblem(428);
    }

    private static PrivacyCaseView CaseView(PrivacyCase row, bool staff) => new(row.Id, row.RequestId, row.Kind, row.State,
        row.Revision, row.CreatedAt, row.UpdatedAt, staff ? row.DecisionReference : null);

    private static async Task<IResult> ReadOwnPrivacyCases(ServiceDb db, string slug, Guid id, HttpContext http, CancellationToken ct)
    {
        if (IdentitySessions.IsWorkforce(http.User) || Actor.Subject(http.User) is not { } customer) return ApiProblem.Denied();
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        if (await FindRequest(db, tenant, id, ct) is not { } request || request.CustomerKey != customer ||
            !(await Actor.Read(db, tenant, http, ct)).CanRead(request)) return ApiProblem.NotFound();
        http.Response.Headers.CacheControl = "private, no-store";
        var rows = await db.PrivacyCases.AsNoTracking().Where(row => row.TenantId == tenant.Id && row.RequestId == id && row.CustomerKey == customer)
            .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).Take(50).ToArrayAsync(ct);
        return Results.Ok(rows.Select(row => CaseView(row, false)).ToArray());
    }

    private static async Task<IResult> CreatePrivacyCase(ServiceDb db, string slug, Guid id, PrivacyCaseCreate body, HttpContext http, CancellationToken ct)
    {
        if (IdentitySessions.IsWorkforce(http.User) || Actor.Subject(http.User) is not { } customer) return ApiProblem.Denied();
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await Lock(db, $"{tenant.Id}:privacy-request:{id}", ct);
        if (await FindRequest(db, tenant, id, ct) is not { } request || request.CustomerKey != customer ||
            !(await Actor.Read(db, tenant, http, ct)).CanRead(request)) return ApiProblem.NotFound();
        http.Response.Headers.CacheControl = "private, no-store";
        if (body.Kind is not ("access" or "correction" or "erasure" or "restriction"))
            return ApiProblem.Error(422,"invalid_privacy_case","Bitte wählen Sie ein Datenschutzanliegen.");
        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (!Guid.TryParseExact(key,"D",out _)) return ApiProblem.Error(400,"invalid_idempotency_key","Ein gültiger Idempotenzschlüssel ist erforderlich.");
        var operation = $"privacy-request:{id}";
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(body,Json));
        if (await db.Commands.FindAsync([tenant.Id,customer,operation,key],ct) is { } prior) return Replay(http,prior,fingerprint);
        if (await db.PrivacyCases.AnyAsync(row => row.TenantId == tenant.Id && row.RequestId == id && row.CustomerKey == customer && row.Kind == body.Kind && row.State != "closed",ct))
            return ApiProblem.Error(409,"privacy_case_pending","Ein Anliegen dieser Art wird bereits bearbeitet.");
        var now = DateTimeOffset.UtcNow;
        var privacy = new PrivacyCase(tenant.Id,Guid.NewGuid(),id,customer,body.Kind,now);
        db.PrivacyCases.Add(privacy);
        db.Audit.Add(new(tenant.Id,Guid.NewGuid(),customer,"privacy.case.open",privacy.Id,now));
        var command = new Command(tenant.Id,customer,operation,key,fingerprint,privacy.Id,
            JsonSerializer.Serialize(CaseView(privacy,false),Json),null,privacy.Revision,201);
        db.Commands.Add(command);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Replay(http,command,fingerprint);
    }

    private static async Task<IResult> ReadCompanyPrivacyCases(ServiceDb db, string slug, Guid? cursor, bool? closed, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db,slug,ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id,ct);
        var actor = await Actor.Read(db,tenant,http,ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        http.Response.Headers.CacheControl = "private, no-store";
        var query = db.PrivacyCases.AsNoTracking().Where(row => row.TenantId == tenant.Id && (closed == true ? row.State == "closed" : row.State != "closed"));
        if (cursor is { } after) query = query.Where(row => row.Id.CompareTo(after)>0);
        var rows = await query.OrderBy(row => row.Id).Take(51).ToArrayAsync(ct);
        return Results.Ok(new PrivacyCasePage(rows.Length==51 ? rows[49].Id : null, rows.Take(50).Select(row=>CaseView(row,true)).ToArray()));
    }

    private static async Task<IResult> ChangePrivacyCase(ServiceDb db,string slug,Guid id,PrivacyCaseCommand body,HttpContext http,CancellationToken ct)
    {
        if (await FindTenant(db,slug,ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id,ct);
        var actor = await Actor.Read(db,tenant,http,ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        http.Response.Headers.CacheControl = "private, no-store";
        var tag = http.Request.Headers.IfMatch.ToString();
        if (tag.Length==0) return ApiProblem.Error(428,"precondition_required","Bitte laden Sie den aktuellen Stand.");
        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (!Guid.TryParseExact(key,"D",out _)) return ApiProblem.Error(400,"invalid_idempotency_key","Ein gültiger Idempotenzschlüssel ist erforderlich.");
        var operation = $"privacy-case:{id}";
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {body,tag},Json));
        await Lock(db,$"{tenant.Id}:privacy-case:{id}",ct);
        if (await db.Commands.FindAsync([tenant.Id,actor.Key,operation,key],ct) is { } prior) return Replay(http,prior,fingerprint);
        if (await db.PrivacyCases.FindAsync([tenant.Id,id],ct) is not { } row) return ApiProblem.NotFound();
        if(tag!=Tag(row.Revision)) return ApiProblem.Error(412,"stale_revision","Das Anliegen wurde inzwischen geändert.");
        var next = (row.State,body.Action) switch {("open","review")=>"review",("review","hold")=>"hold",("hold","resume")=>"review",("review","close")=>"closed",_=>null};
        if(next is null) return ApiProblem.Error(409,"invalid_privacy_case_transition","Dieser Bearbeitungsschritt ist nicht verfügbar.");
        var reference = body.Reference?.Trim();
        if (body.Action != "review" && (reference is not {Length:>0 and <=80} || reference.Any(c=>!char.IsAsciiLetterOrDigit(c) && !"._/-".Contains(c))))
            return ApiProblem.Error(422,"privacy_review_reference_required","Geben Sie eine interne Referenz zur dokumentierten Entscheidung an (keine personenbezogenen Daten).");
        if (body.Action == "review" && reference is not null)
            return ApiProblem.Error(422,"invalid_privacy_reference","Für diesen Schritt ist keine Referenz erforderlich.");
        row.State=next; row.Revision++; row.UpdatedAt=DateTimeOffset.UtcNow; row.DecisionReference=reference;
        db.Audit.Add(new(tenant.Id,Guid.NewGuid(),actor.Key,"privacy.case."+body.Action,id,row.UpdatedAt));
        var command=new Command(tenant.Id,actor.Key,operation,key,fingerprint,id,JsonSerializer.Serialize(CaseView(row,true),Json),null,row.Revision,200);
        db.Commands.Add(command);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Replay(http,command,fingerprint);
    }
}

public sealed record PrivacyCaseCreate(string? Kind);
public sealed record PrivacyCaseCommand(string? Action,string? Reference);
public sealed record PrivacyCaseView(Guid Id,Guid RequestId,string Kind,string State,int Revision,DateTimeOffset CreatedAt,DateTimeOffset UpdatedAt,string? DecisionReference);
public sealed record PrivacyCasePage(Guid? NextCursor,PrivacyCaseView[] Items);
