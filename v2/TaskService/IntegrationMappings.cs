using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static void MapIntegrationMappings(RouteGroupBuilder tenant)
    {
        tenant.MapGet("/integrations/connections", ReadIntegrationConnections)
            .Produces<IntegrationConnectionSummary[]>().ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        tenant.MapGet("/integrations/connections/{connectionId:guid}/mappings", ReadIntegrationMappings)
            .Produces<IntegrationMappingPage>().ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        tenant.MapPost("/integrations/connections/{connectionId:guid}/mappings/{externalId:guid}/commands", ChangeIntegrationMapping)
            .WithMetadata(new RequestSizeLimitAttribute(1024))
            .Produces<IntegrationMappingCommandReceipt>(StatusCodes.Status200OK)
            .Produces<IntegrationMappingCommandReceipt>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> ReadIntegrationConnections(ServiceDb db, string slug,
        IConfiguration config, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.IntegrationInbox, true))
            return ApiProblem.NotFound();
        http.Response.Headers.CacheControl = "private, no-store";
        var connections = config.GetSection("Integration:Connections").GetChildren()
            .Where(entry => entry["TenantSlug"] == tenant.Slug && Guid.TryParseExact(entry.Key, "D", out _))
            .Select(entry => Guid.Parse(entry.Key)).Distinct().Order()
            .Select(id => new IntegrationConnectionSummary(id, AllowsIntegrationMapping(config, id, tenant, true)))
            .ToArray();
        return Results.Ok(connections);
    }

    private static bool AllowsIntegrationMapping(IConfiguration config, Guid connection, Tenant tenant, bool write)
    {
        var entry = config.GetSection($"Integration:Connections:{connection:D}");
        return entry["TenantSlug"] == tenant.Slug && (!write ||
            (!NativeIdentity.Demo(config) && entry.GetValue<bool>("Enabled") && entry.GetValue<bool>("AllowRequestMapping") &&
             entry.GetSection("AllowedEventTypes").GetChildren().Any(setting => !string.IsNullOrWhiteSpace(setting.Value))));
    }

    private static async Task<IResult> ReadIntegrationMappings(ServiceDb db, string slug, Guid connectionId, Guid? cursor,
        IConfiguration config, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        if (!AllowsIntegrationMapping(config, connectionId, tenant, false) ||
            !(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.IntegrationInbox, true))
            return ApiProblem.NotFound();
        http.Response.Headers.CacheControl = "private, no-store";
        var query = db.IntegrationMappings.AsNoTracking().Where(row => row.TenantId == tenant.Id && row.ConnectionId == connectionId);
        if (cursor is { } after) query = query.Where(row => row.ExternalId.CompareTo(after) > 0);
        var mappings = await query.OrderBy(row => row.ExternalId).Take(51)
            .Select(row => new IntegrationMappingEntry(row.ExternalId, row.RequestId, row.Revision, row.Active, row.UpdatedAt,
                db.IntegrationInbox.Where(receipt => receipt.TenantId == tenant.Id && receipt.ConnectionId == connectionId &&
                    receipt.ResourceId == row.ExternalId).OrderByDescending(receipt => receipt.Revision)
                    .Select(receipt => new IntegrationMappingReceipt(receipt.EventId, receipt.EventType, receipt.Revision, receipt.ReceivedAt))
                    .FirstOrDefault()))
            .ToArrayAsync(ct);
        return Results.Ok(new IntegrationMappingPage(AllowsIntegrationMapping(config, connectionId, tenant, true),
            mappings.Length == 51 ? mappings[49].ExternalId : null, mappings.Take(50).ToArray()));
    }

    private static async Task<IResult> ChangeIntegrationMapping(ServiceDb db, string slug, Guid connectionId, Guid externalId,
        IntegrationMappingCommand body, IConfiguration config, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        if (!AllowsIntegrationMapping(config, connectionId, tenant, true) ||
            !(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.IntegrationInbox, true))
            return ApiProblem.NotFound();
        http.Response.Headers.CacheControl = "private, no-store";
        if (externalId == Guid.Empty || body.Action is not ("bind" or "retire") ||
            body.Action == "bind" && (body.RequestId is null || body.RequestId == Guid.Empty) ||
            body.Action == "retire" && body.RequestId is not null)
            return ApiProblem.Error(422, "invalid_integration_mapping", "Prüfen Sie die externe ID und den zugeordneten Vorgang.");
        var tag = http.Request.Headers.IfMatch.ToString();
        if (tag.Length == 0)
            return ApiProblem.Error(428, "precondition_required", "Bitte laden Sie die aktuelle Zuordnung.");
        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (!Guid.TryParseExact(key, "D", out _))
            return ApiProblem.Error(400, "invalid_idempotency_key", "Ein gültiger Idempotenzschlüssel ist erforderlich.");
        var operation = $"map:{connectionId:N}:{externalId:N}";
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { body, tag }, Json));
        await Lock(db, $"{tenant.Id}:integration-mapping:{connectionId:D}", ct);
        if (await db.Commands.FindAsync([tenant.Id, actor.Key, operation, key], ct) is { } previous)
            return Replay(http, previous, fingerprint);
        var mapping = await db.IntegrationMappings.FindAsync([tenant.Id, connectionId, externalId], ct);
        if (tag != Tag(mapping?.Revision ?? 0))
            return ApiProblem.Error(412, "stale_revision", "Die Zuordnung wurde inzwischen geändert.");
        var now = DateTimeOffset.UtcNow;
        if (body.Action == "bind")
        {
            var requestId = body.RequestId!.Value;
            if (await FindRequest(db, tenant, requestId, ct) is null) return ApiProblem.NotFound();
            if (mapping is not null || await db.IntegrationMappings.AnyAsync(row => row.TenantId == tenant.Id &&
                row.ConnectionId == connectionId && row.RequestId == requestId && row.Active, ct))
                return ApiProblem.Error(409, "integration_mapping_conflict", "Diese externe ID oder dieser Vorgang ist bereits zugeordnet.");
            mapping = new(tenant.Id, connectionId, externalId, requestId, now);
            db.IntegrationMappings.Add(mapping);
        }
        else
        {
            if (mapping is not { Active: true }) return ApiProblem.NotFound();
            mapping.Active = false;
            mapping.Revision++;
            mapping.UpdatedAt = now;
        }
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor.Key, "integration.mapping." + body.Action, externalId, now));
        var command = new Command(tenant.Id, actor.Key, operation, key, fingerprint, externalId,
            JsonSerializer.Serialize(new IntegrationMappingCommandReceipt(mapping.ExternalId, mapping.RequestId, mapping.Revision, mapping.Active), Json),
            null, mapping.Revision, body.Action == "bind" ? 201 : 200);
        db.Commands.Add(command);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Replay(http, command, fingerprint);
    }
}

public sealed record IntegrationMappingCommand(string? Action, Guid? RequestId);
public sealed record IntegrationConnectionSummary(Guid Id, bool MappingEnabled);
public sealed record IntegrationMappingCommandReceipt(Guid ExternalId, Guid RequestId, int Revision, bool Active);
public sealed record IntegrationMappingReceipt(Guid EventId, string EventType, int Revision, DateTimeOffset ReceivedAt);
public sealed record IntegrationMappingEntry(Guid ExternalId, Guid RequestId, int Revision, bool Active,
    DateTimeOffset UpdatedAt, IntegrationMappingReceipt? LatestReceipt);
public sealed record IntegrationMappingPage(bool Enabled, Guid? NextCursor, IntegrationMappingEntry[] Items);
