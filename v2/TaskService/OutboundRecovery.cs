using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static void MapOutboundRecovery(RouteGroupBuilder tenant)
    {
        tenant.MapGet("/integrations/outbound/failures", ReadOutboundFailures).Produces<OutboundFailurePage>();
        tenant.MapPost("/integrations/outbound/failures/{id:guid}/commands", ResolveOutboundFailure)
            .WithMetadata(new RequestSizeLimitAttribute(1024));
    }

    private static bool CanReplayOutbound(IConfiguration config, string slug) =>
        config.GetValue<bool>("Integration:Outbound:AllowManualReplay") && OutboundIntegrations.HasDestination(config, slug);

    private static async Task<IResult> ReadOutboundFailures(ServiceDb db, string slug, Guid? cursor,
        IConfiguration config, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.IntegrationOutbound, false))
            return ApiProblem.NotFound();
        http.Response.Headers.CacheControl = "private, no-store";
        var failures = await db.Database.SqlQuery<OutboundDeadLetter>($"""
            SELECT id AS "Id", attempts AS "Attempts", dead_at AS "DeadAt", replays AS "Replays"
            FROM ts.outbound_failures({tenant.Id}, {actor.Key}, {cursor}) ORDER BY id
            """).ToListAsync(ct);
        var allowed = CanReplayOutbound(config, slug);
        var cutoff = DateTimeOffset.UtcNow.AddDays(-7);
        return Results.Ok(new OutboundFailurePage(allowed, failures.Count == 51 ? failures[49].Id : null,
            failures.Take(50).Select(x => new OutboundFailureEntry(x.Id, x.Attempts, x.DeadAt,
                allowed && x.Replays == 0 && x.DeadAt >= cutoff)).ToArray()));
    }

    private static async Task<IResult> ResolveOutboundFailure(ServiceDb db, string slug, Guid id, OutboundFailureCommand body,
        IConfiguration config, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        if (!(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.IntegrationOutbound, false))
            return ApiProblem.NotFound();
        http.Response.Headers.CacheControl = "private, no-store";
        if (body.Action is not ("acknowledge" or "retry") || body.DeadAt is not { } expectedDeadAt)
            return ApiProblem.Error(422, "invalid_outbound_recovery", "Wählen Sie eine Aktion für den vorliegenden Zustellfehler.");
        var retry = body.Action == "retry";
        if (retry && !CanReplayOutbound(config, slug))
            return ApiProblem.Error(409, "outbound_replay_held", "Die manuelle Webhook-Zustellung ist in dieser Umgebung gesperrt.");
        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (!Guid.TryParseExact(key, "D", out _))
            return ApiProblem.Error(400, "invalid_idempotency_key", "Ein gültiger Idempotenzschlüssel ist erforderlich.");
        var operation = $"outbound-recovery:{id}";
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(body, Json));
        await Lock(db, $"{tenant.Id}:{operation}", ct);
        if (await db.Commands.FindAsync([tenant.Id, actor.Key, operation, key], ct) is { } prior)
            return Replay(http, prior, fingerprint);
        var updated = await db.Database.SqlQuery<int>($"""
            SELECT ts.resolve_outbound_failure({tenant.Id},{actor.Key},{id},{expectedDeadAt.ToUniversalTime()},{retry}) AS "Value"
            """).SingleAsync(ct);
        if (updated != 1) return ApiProblem.NotFound();
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor.Key, "integration.outbound." + body.Action, id, DateTimeOffset.UtcNow));
        var command = new Command(tenant.Id, actor.Key, operation, key, fingerprint, id,
            JsonSerializer.Serialize(new { id, action = body.Action }, Json), null, null, 200);
        db.Commands.Add(command);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Replay(http, command, fingerprint);
    }
}

internal sealed record OutboundDeadLetter(Guid Id, int Attempts, DateTimeOffset DeadAt, short Replays);
public sealed record OutboundFailureCommand(string? Action, DateTimeOffset? DeadAt);
public sealed record OutboundFailureEntry(Guid Id, int Attempts, DateTimeOffset DeadAt, bool MayRetry);
public sealed record OutboundFailurePage(bool ReplayEnabled, Guid? NextCursor, OutboundFailureEntry[] Items);
