using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static void MapMailRecovery(RouteGroupBuilder group)
    {
        group.MapGet("/mail-recovery", ReadMailFailures);
        group.MapPost("/mail-recovery/{id:guid}/commands", ResolveMailFailure).WithMetadata(new RequestSizeLimitAttribute(1024));
    }

    private static bool CanReplayMail(IConfiguration config) => !NativeIdentity.Demo(config) &&
        !NativeIdentity.MailHeld(config) && !string.IsNullOrWhiteSpace(config["Mail:Host"]) &&
        config.GetValue<bool>("Mail:AllowManualReplay");

    private static async Task<IResult> ReadMailFailures(ServiceDb db, string slug, Guid? cursor,
        IConfiguration config, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        http.Response.Headers.CacheControl = "no-store";

        var failures = await db.Database.SqlQuery<MailFailure>($"""
            SELECT id AS "Id", kind AS "Kind", attempts AS "Attempts", dead_at AS "DeadAt", manual_mail_replays AS "ManualReplays"
            FROM ts.mail_failures({tenant.Id}, {actor.Key}, {cursor})
            ORDER BY id
            """).ToListAsync(ct);
        var replay = CanReplayMail(config);
        var cutoff = DateTimeOffset.UtcNow.AddDays(-7);
        return Results.Ok(new { replayEnabled = replay, nextCursor = failures.Count == 51 ? failures[49].Id : (Guid?)null,
            items = failures.Take(50).Select(x => new { x.Id, x.Kind, x.Attempts, x.DeadAt,
                mayRetry = replay && x.Kind == "mail_document" && x.ManualReplays == 0 && x.DeadAt >= cutoff }) });
    }

    private static async Task<IResult> ResolveMailFailure(ServiceDb db, string slug, Guid id, MailFailureCommand body,
        IConfiguration config, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        http.Response.Headers.CacheControl = "no-store";
        if (body.Action is not ("acknowledge" or "retry") || body.DeadAt is not { } expectedDeadAt)
            return ApiProblem.Error(422, "invalid_mail_recovery", "Wählen Sie eine Aktion für den vorliegenden Zustellfehler.");
        var retry = body.Action == "retry";
        if (retry && !CanReplayMail(config))
            return ApiProblem.Error(409, "mail_replay_held", "Die manuelle E-Mail-Zustellung ist in dieser Umgebung gesperrt.");
        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (!Guid.TryParseExact(key, "D", out _))
            return ApiProblem.Error(400, "invalid_idempotency_key", "Ein gültiger Idempotenzschlüssel ist erforderlich.");
        var operation = $"mail-recovery:{id}";
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(body, Json));
        await Lock(db, $"{tenant.Id}:{operation}", ct);
        if (await db.Commands.FindAsync([tenant.Id, actor.Key, operation, key], ct) is { } prior)
            return Replay(http, prior, fingerprint);
        var updated = await db.Database.SqlQuery<int>($"""
            SELECT ts.resolve_mail_failure({tenant.Id},{actor.Key},{id},{expectedDeadAt.ToUniversalTime()},{retry}) AS "Value"
            """).SingleAsync(ct);
        if (updated != 1)
            return ApiProblem.NotFound();
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor.Key, "mail.recovery." + body.Action, id, DateTimeOffset.UtcNow));
        var command = new Command(tenant.Id, actor.Key, operation, key, fingerprint, id,
            JsonSerializer.Serialize(new { id, action = body.Action }, Json), null, null, 200);
        db.Commands.Add(command);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Replay(http, command, fingerprint);
    }
}

public sealed record MailFailure(Guid Id, string Kind, int Attempts, DateTimeOffset DeadAt, short ManualReplays);
public sealed record MailFailureCommand(string? Action, DateTimeOffset? DeadAt);
