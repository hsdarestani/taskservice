using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

internal sealed class PushWorker(IServiceScopeFactory scopes, IDataProtectionProvider protection,
    PushTransport transport, ILogger<PushWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            try { await Dispatch(stoppingToken); }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Push worker iteration failed ({ErrorType})", ex.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task Dispatch(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ServiceDb>();
        var tenants = await db.Tenants.AsNoTracking().Where(t => t.Active).OrderBy(t => t.Id)
            .Select(t => t.Id).ToArrayAsync(ct);
        foreach (var tenant in tenants)
        {
            var lease = Guid.NewGuid();
            Outbox? item;
            await using (var tx = await db.ForTenant(tenant, ct))
            {
                var due = await db.Outbox.FromSqlInterpolated($"""
                    SELECT * FROM ts.outbox
                    WHERE tenant_id = {tenant} AND kind = 'push_document' AND completed_at IS NULL AND dead_at IS NULL
                      AND available_at <= now() AND (leased_until IS NULL OR leased_until <= now())
                    ORDER BY available_at, id LIMIT 1 FOR UPDATE SKIP LOCKED
                    """).ToListAsync(ct);
                item = due.SingleOrDefault();
                if (item is null) continue;
                item.LeaseId = lease;
                item.LeasedUntil = DateTimeOffset.UtcNow.AddMinutes(2);
                item.Attempts++;
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            db.ChangeTracker.Clear();

            var (result, expiredDevice) = await Deliver(db, item, ct);
            await using var resultTx = await db.ForTenant(tenant, ct);
            var now = DateTimeOffset.UtcNow;
            var completed = result.Outcome is PushOutcome.Delivered or PushOutcome.Expired;
            var dead = result.Outcome == PushOutcome.Permanent || (!completed && item.Attempts >= 6);
            var backoff = TimeSpan.FromSeconds(15 * Math.Pow(2, Math.Min(item.Attempts, 7)) + Random.Shared.Next(10));
            var retrySeconds = Math.Max(backoff.TotalSeconds, result.RetryAfter?.TotalSeconds ?? 0);
            var retryAt = now.AddSeconds(Math.Min(7200, retrySeconds));
            var updated = await db.Outbox.Where(x => x.TenantId == tenant && x.Id == item.Id && x.LeaseId == lease)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(x => x.LeaseId, (Guid?)null)
                    .SetProperty(x => x.LeasedUntil, (DateTimeOffset?)null)
                    .SetProperty(x => x.CompletedAt, completed ? now : (DateTimeOffset?)null)
                    .SetProperty(x => x.DeadAt, dead ? now : (DateTimeOffset?)null)
                    .SetProperty(x => x.AvailableAt, retryAt), ct);
            if (updated != 0 && expiredDevice is { } deviceId)
                await db.Set<PushDevice>().Where(d => d.TenantId == tenant && d.Id == deviceId).ExecuteDeleteAsync(ct);
            await resultTx.CommitAsync(ct);
            if (updated != 0 && dead)
                logger.LogWarning("Push outbox entry {EventId} entered the dead-letter state", item.Id);
        }
    }

    private async Task<(PushResult, Guid?)> Deliver(ServiceDb db, Outbox item, CancellationToken ct)
    {
        var tenant = item.TenantId;
        PushDevice? device;
        PushRegistration registration;
        try
        {
            var job = JsonSerializer.Deserialize<PushDocument>(PushSubscriptions.JobProtector(protection).Unprotect(item.Payload))!;
            var notice = job.Notice;
            var now = DateTimeOffset.UtcNow;
            await using var tx = await db.ForTenant(tenant, ct);
            device = await (from candidate in db.Set<PushDevice>().AsNoTracking()
                join session in db.NativeSessions on candidate.SessionId equals session.Id
                where candidate.TenantId == tenant && candidate.Id == job.DeviceId && candidate.CustomerKey == notice.CustomerKey &&
                    !session.Workforce && session.RevokedAt == null && session.ExpiresAt > now
                select candidate).SingleOrDefaultAsync(ct);
            if (device is null ||
                !await db.Requests.AnyAsync(r => r.TenantId == tenant && r.Id == notice.RequestId && r.CustomerKey == notice.CustomerKey, ct) ||
                !await DocumentNotifications.IsPublished(db, tenant, notice, ct))
                return (new(PushOutcome.Delivered), null); // Canceled by current session, recipient or publication state.
            registration = JsonSerializer.Deserialize<PushRegistration>(
                PushSubscriptions.DeviceProtector(protection).Unprotect(device.Payload))!;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            return (new(PushOutcome.Permanent), null);
        }

        var receipt = PushSubscriptions.ReceiptProtector(protection)
            .Protect(JsonSerializer.Serialize(new PushReceipt(tenant, device.Id, device.SessionId)));
        var result = await transport.Send(registration, PushSubscriptions.Binding(device.SessionId), receipt, ct);
        return (result, result.Outcome == PushOutcome.Expired ? device.Id : null);
    }
}

internal enum PushOutcome { Delivered, Expired, Retry, Permanent }
internal sealed record PushResult(PushOutcome Outcome, TimeSpan? RetryAfter = null);

internal sealed class PushTransport(IHttpClientFactory clients, IConfiguration config)
{
    internal async Task<PushResult> Send(PushRegistration registration, string binding, string receipt, CancellationToken ct)
    {
        if (!PushSettings.Endpoint(config, registration.Endpoint, out var endpoint))
            return new(PushOutcome.Permanent);

        try
        {
            using var authentication = new VapidAuthentication(config["Push:PublicKey"]!, config["Push:PrivateKey"]!)
                { Subject = config["Push:Subject"]! };
            using var http = clients.CreateClient("web-push");
            var client = new PushServiceClient(http) { AutoRetryAfter = false };
            var subscription = new PushSubscription
            {
                Endpoint = endpoint.AbsoluteUri,
                Keys = new Dictionary<string, string> { ["p256dh"] = registration.P256dh!, ["auth"] = registration.Auth! }
            };
            var message = new PushMessage(JsonSerializer.Serialize(new { version = 2, type = "account-update", binding, receipt }))
                { TimeToLive = 300 };
            await client.RequestPushMessageDeliveryAsync(subscription, message, authentication, ct);
            return new(PushOutcome.Delivered);
        }
        catch (PushServiceClientException ex)
        {
            var retry = ex.Headers?.RetryAfter;
            return Classify(ex.StatusCode, retry?.Delta ?? retry?.Date - DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return new(PushOutcome.Retry);
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            return new(PushOutcome.Permanent);
        }
    }

    internal static PushResult Classify(HttpStatusCode code, TimeSpan? retry) => (int)code switch
    {
        404 or 410 => new(PushOutcome.Expired),
        408 or 429 or >= 500 and <= 599 => new(PushOutcome.Retry, retry),
        _ => new(PushOutcome.Permanent)
    };

    internal static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectCallback = Connect
    };

    private static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var host = context.DnsEndPoint;
        var addresses = await Dns.GetHostAddressesAsync(host.Host, ct);
        foreach (var ip in addresses.Where(IsPublic))
        {
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(ip, host.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new HttpRequestException("The push provider has no reachable public address.");
    }

    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return (bytes[0] & 0xE0) == 0x20 &&
                !(bytes[0] == 0x20 && bytes[1] == 0x01 && (bytes[2] <= 1 || bytes[2] == 0x0d && bytes[3] == 0xb8)) &&
                !(bytes[0] == 0x20 && bytes[1] == 0x02) && !(bytes[0] == 0x3f && bytes[1] == 0xff);
        var a = bytes[0];
        var b = bytes[1];
        var c = bytes[2];
        return a is > 0 and < 224 and not (10 or 127) &&
            !(a == 100 && b is >= 64 and <= 127 || a == 169 && b == 254 || a == 172 && b is >= 16 and <= 31 ||
              a == 192 && (b == 168 || b == 0 && c is 0 or 2 || b == 88 && c == 99) ||
              a == 198 && (b is 18 or 19 || b == 51 && c == 100) || a == 203 && b == 0 && c == 113);
    }
}
