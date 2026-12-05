using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

internal sealed class OutboundIntegrationWorker(IServiceScopeFactory scopes, IDataProtectionProvider protection,
    OutboundTransport transport, ILogger<OutboundIntegrationWorker> logger) : BackgroundService
{
    private const int MaxAttempts = 6;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            try { await Dispatch(stoppingToken); }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            { logger.LogError("Outbound integration iteration failed ({ErrorType})", error.GetType().Name); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task Dispatch(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ServiceDb>();
        var tenants = await db.Tenants.AsNoTracking().Where(tenant => tenant.Active).OrderBy(tenant => tenant.Id)
            .Select(tenant => new { tenant.Id, tenant.Slug }).ToArrayAsync(ct);
        foreach (var tenant in tenants)
        {
            var lease = Guid.NewGuid();
            Outbox? item;
            await using (var tx = await db.ForTenant(tenant.Id, ct))
            {
                var expired = await db.Database.SqlQuery<Guid>($"""
                    WITH exhausted AS (
                        SELECT id FROM ts.outbox WHERE tenant_id = {tenant.Id} AND kind = {OutboundIntegrations.Kind}
                          AND completed_at IS NULL AND dead_at IS NULL AND attempts >= {MaxAttempts}
                          AND (leased_until IS NULL OR leased_until <= now())
                        ORDER BY id LIMIT 50 FOR UPDATE SKIP LOCKED
                    ), changed AS (
                        UPDATE ts.outbox job SET dead_at = now(), lease_id = NULL, leased_until = NULL
                        FROM exhausted WHERE job.tenant_id = {tenant.Id} AND job.id = exhausted.id RETURNING job.id
                    ) SELECT id AS "Value" FROM changed
                    """).ToListAsync(ct);
                foreach (var job in expired)
                    db.Audit.Add(new(tenant.Id, Guid.NewGuid(), "outbound-integration-worker", "integration.outbound.dead_letter", job, DateTimeOffset.UtcNow));
                var due = await db.Outbox.FromSqlInterpolated($"""
                    SELECT * FROM ts.outbox WHERE tenant_id = {tenant.Id} AND kind = {OutboundIntegrations.Kind}
                      AND completed_at IS NULL AND dead_at IS NULL AND attempts < {MaxAttempts}
                      AND available_at <= now() AND (leased_until IS NULL OR leased_until <= now())
                    ORDER BY available_at, id LIMIT 1 FOR UPDATE SKIP LOCKED
                    """).ToListAsync(ct);
                item = due.SingleOrDefault();
                if (item is null)
                {
                    await db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);
                    db.ChangeTracker.Clear();
                    continue;
                }
                item.LeaseId = lease;
                item.LeasedUntil = DateTimeOffset.UtcNow.AddMinutes(2);
                item.Attempts++;
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            db.ChangeTracker.Clear();

            var active = await Endpoints.FindTenant(db, tenant.Slug, ct);
            var outcome = active is not null &&
                (await ElectricalFeatures.LoadPolicy(db, active, ct)).Available(ElectricalFeatures.IntegrationOutbound, false)
                ? await Deliver(item, tenant.Slug, ct) : new(OutboundOutcome.Disabled);
            await using var resultTx = await db.ForTenant(tenant.Id, ct);
            var now = DateTimeOffset.UtcNow;
            var complete = outcome.Outcome is OutboundOutcome.Sent or OutboundOutcome.Disabled;
            var dead = !complete && (outcome.Outcome == OutboundOutcome.Rejected || item.Attempts >= MaxAttempts);
            var backoff = TimeSpan.FromSeconds(15 * Math.Pow(2, item.Attempts) + Random.Shared.Next(10));
            var retryAt = now.AddSeconds(Math.Min(7200, Math.Max(backoff.TotalSeconds, outcome.RetryAfter?.TotalSeconds ?? 0)));
            var updated = await db.Outbox.Where(job => job.TenantId == tenant.Id && job.Id == item.Id && job.LeaseId == lease)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(job => job.LeaseId, (Guid?)null)
                    .SetProperty(job => job.LeasedUntil, (DateTimeOffset?)null)
                    .SetProperty(job => job.CompletedAt, complete ? now : (DateTimeOffset?)null)
                    .SetProperty(job => job.DeadAt, dead ? now : (DateTimeOffset?)null)
                    .SetProperty(job => job.AvailableAt, retryAt), ct);
            if (updated != 0 && (complete || dead))
            {
                var action = dead ? "dead_letter" : outcome.Outcome == OutboundOutcome.Sent ? "sent" : "destination_removed";
                db.Audit.Add(new(tenant.Id, Guid.NewGuid(), "outbound-integration-worker", $"integration.outbound.{action}", item.Id, now));
                await db.SaveChangesAsync(ct);
            }
            await resultTx.CommitAsync(ct);
        }
    }

    private async Task<OutboundResult> Deliver(Outbox item, string slug, CancellationToken ct)
    {
        try
        {
            var job = JsonSerializer.Deserialize<OutboundJob>(OutboundIntegrations.Protector(protection).Unprotect(item.Payload),
                OutboundIntegrations.Json);
            return job?.Event is { } message && message.Id == item.Id && message.Tenant == slug
                ? await transport.Send(job, ct) : new(OutboundOutcome.Rejected);
        }
        catch (Exception error) when (error is JsonException or CryptographicException)
        { return new(OutboundOutcome.Rejected); }
    }
}
