using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    internal static void MapPushSession(WebApplication app)
    {
        app.MapGet("/api/v1/push/session", VerifyPushSession);
    }

    private static async Task<IResult> VerifyPushSession(ServiceDb db, HttpContext http, IConfiguration config,
        IDataProtectionProvider protection, CancellationToken ct)
    {
        if (!PushSettings.Available(config) || PushSubscriptions.CustomerSession(http.User) is not { } session ||
            Actor.Subject(http.User) is not { } customer ||
            http.Request.Headers["X-TaskService-Push"].ToString() is not { Length: > 0 and <= 512 } receipt)
            return ApiProblem.Denied();

        PushReceipt? proof;
        try
        {
            proof = JsonSerializer.Deserialize<PushReceipt>(PushSubscriptions.ReceiptProtector(protection).Unprotect(receipt));
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return ApiProblem.Denied();
        }
        if (proof is null || proof.Session != session ||
            !await db.Tenants.AnyAsync(t => t.Id == proof.Tenant && t.Active, ct))
            return ApiProblem.Denied();
        await using var tx = await db.ForTenant(proof.Tenant, ct);
        return await db.Set<PushDevice>().AnyAsync(d => d.TenantId == proof.Tenant && d.Id == proof.Device &&
            d.CustomerKey == customer && d.SessionId == session, ct)
            ? Results.Ok(new { binding = PushSubscriptions.Binding(session) })
            : ApiProblem.Denied();
    }

    private static void MapPushSubscriptions(RouteGroupBuilder group)
    {
        group.MapGet("/push/subscription", ReadPushSubscription);
        group.MapPost("/push/subscription", SavePushSubscription).WithMetadata(new RequestSizeLimitAttribute(4096));
        group.MapPost("/push/subscription/remove", RemovePushSubscription).WithMetadata(new RequestSizeLimitAttribute(1024));
    }

    private static async Task<IResult> ReadPushSubscription(ServiceDb db, string slug, HttpContext http,
        IConfiguration config, CancellationToken ct)
    {
        if (IdentitySessions.IsWorkforce(http.User) || Actor.Subject(http.User) is not { } customer)
            return ApiProblem.Denied();
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        if (!PushSettings.Available(config) || PushSubscriptions.CustomerSession(http.User) is not { } session)
            return Results.Ok(new { available = false });
        await using var tx = await db.ForTenant(tenant.Id, ct);
        if (!await db.Requests.AnyAsync(r => r.TenantId == tenant.Id && r.CustomerKey == customer, ct))
            return Results.Ok(new { available = false });
        var endpointHash = await db.Set<PushDevice>().Where(d => d.TenantId == tenant.Id &&
            d.CustomerKey == customer && d.SessionId == session).Select(d => d.EndpointHash).SingleOrDefaultAsync(ct);
        return Results.Ok(new { available = true, subscribed = endpointHash is not null, endpointHash, publicKey = config["Push:PublicKey"] });
    }

    private static async Task<IResult> SavePushSubscription(ServiceDb db, string slug, PushRegistration body,
        HttpContext http, IDataProtectionProvider protection, IConfiguration config, CancellationToken ct)
    {
        if (!PushSettings.Available(config) || PushSubscriptions.CustomerSession(http.User) is not { } session ||
            Actor.Subject(http.User) is not { } customer)
            return ApiProblem.Denied();
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        if (!PushSettings.Endpoint(config, body.Endpoint, out var endpoint) ||
            !PushSettings.Key(body.P256dh, 65, out var key) || key[0] != 4 ||
            !PushSettings.Key(body.Auth, 16, out _))
            return ApiProblem.Error(422, "push_invalid_subscription", "Dieses Gerät kann nicht für Benachrichtigungen registriert werden.");
        try
        {
            using var curve = ECDiffieHellman.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = key[1..33], Y = key[33..] }
            });
        }
        catch (CryptographicException)
        {
            return ApiProblem.Error(422, "push_invalid_subscription", "Dieses Gerät kann nicht für Benachrichtigungen registriert werden.");
        }
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await Lock(db, $"push:{tenant.Id}:{customer}", ct);
        if (!await db.Requests.AnyAsync(r => r.TenantId == tenant.Id && r.CustomerKey == customer, ct) ||
            !await NativeIdentity.IsCurrent(db, http.User, false, ct))
            return ApiProblem.Denied();

        var devices = db.Set<PushDevice>();
        var current = await devices.SingleOrDefaultAsync(d => d.TenantId == tenant.Id && d.SessionId == session, ct);
        if (current is null)
        {
            var count = await (from device in devices
                join lease in db.NativeSessions on device.SessionId equals lease.Id
                where device.TenantId == tenant.Id && device.CustomerKey == customer &&
                    lease.RevokedAt == null && lease.ExpiresAt > DateTimeOffset.UtcNow
                select device).CountAsync(ct);
            if (count >= 5)
                return ApiProblem.Error(409, "push_device_limit", "Melden Sie sich auf einem anderen Gerät ab, bevor Sie dieses Gerät registrieren.");
        }

        var hash = PushSubscriptions.Hash(endpoint.AbsoluteUri);
        var protector = PushSubscriptions.DeviceProtector(protection);
        var registration = JsonSerializer.Serialize(body with { Endpoint = endpoint.AbsoluteUri });
        if (current is not null && protector.Unprotect(current.Payload) == registration) return Results.NoContent();
        var payload = protector.Protect(registration);
        try
        {
            if (current is not null)
                await devices.Where(d => d.TenantId == tenant.Id && d.Id == current.Id).ExecuteDeleteAsync(ct);
            db.Add(new PushDevice(tenant.Id, Guid.NewGuid(), customer, session, hash, payload));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return ApiProblem.Error(409, "push_endpoint_owned", "Entfernen Sie das bisherige Browser-Abonnement und versuchen Sie es erneut.");
        }
        return Results.NoContent();
    }

    private static async Task<IResult> RemovePushSubscription(ServiceDb db, string slug, HttpContext http, CancellationToken ct)
    {
        if (PushSubscriptions.CustomerSession(http.User) is not { } session || Actor.Subject(http.User) is not { } customer)
            return ApiProblem.Denied();
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await Lock(db, $"push:{tenant.Id}:{customer}", ct);
        await db.Set<PushDevice>().Where(d => d.TenantId == tenant.Id && d.CustomerKey == customer && d.SessionId == session)
            .ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }
}

public sealed record PushRegistration(string? Endpoint, string? P256dh, string? Auth);
internal sealed record PushDocument(Guid DeviceId, DocumentNotice Notice);
internal sealed record PushReceipt(Guid Tenant, Guid Device, Guid Session);

internal static class PushSubscriptions
{
    public static Guid? CustomerSession(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && !IdentitySessions.IsWorkforce(user) &&
        user.FindFirstValue("ts:issuer") == NativeIdentity.Issuer &&
        Guid.TryParse(user.FindFirstValue(NativeIdentity.SessionClaim), out var session) ? session : null;

    public static string Binding(Guid session) => Hash($"taskservice-push-session:{session:D}");
    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static IDataProtector DeviceProtector(IDataProtectionProvider provider) => provider.CreateProtector("taskservice-push-device-v1");
    public static IDataProtector ReceiptProtector(IDataProtectionProvider provider) => provider.CreateProtector("taskservice-push-receipt-v1");
    public static IDataProtector JobProtector(IDataProtectionProvider provider) => provider.CreateProtector("taskservice-push-outbox-v1");

    public static async Task Queue(ServiceDb db, Guid tenant, DocumentNotice notice, IDataProtectionProvider protection,
        IConfiguration config, CancellationToken ct)
    {
        if (!PushSettings.Available(config)) return;
        var now = DateTimeOffset.UtcNow;
        var devices = await (from device in db.Set<PushDevice>()
            join session in db.NativeSessions on device.SessionId equals session.Id
            where device.TenantId == tenant && device.CustomerKey == notice.CustomerKey &&
                !session.Workforce && session.RevokedAt == null && session.ExpiresAt > now
            select device.Id).ToArrayAsync(ct);
        var protector = JobProtector(protection);
        foreach (var device in devices)
            db.Outbox.Add(new(tenant, Guid.NewGuid(), "push_document",
                protector.Protect(JsonSerializer.Serialize(new PushDocument(device, notice))), now));
    }
}

internal static class PushSettings
{
    public static bool Available(IConfiguration config) =>
        NativeIdentity.Enabled(config) && !NativeIdentity.Demo(config) && config.GetValue<bool>("Push:Enabled") &&
        Key(config["Push:PublicKey"], 65, out var key) && key[0] == 4 &&
        Uri.TryCreate(config["Push:Subject"], UriKind.Absolute, out var subject) &&
        (subject.Scheme == "mailto" || SafeOrigin(subject)) &&
        config.GetSection("Push:AllowedEndpoints").GetChildren().Any();

    public static bool Key(string? value, int bytes, out byte[] key)
    {
        key = [];
        if (value is not { Length: > 0 and <= 90 } ||
            value.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))) return false;
        try { key = WebEncoders.Base64UrlDecode(value); }
        catch (FormatException) { return false; }
        return key.Length == bytes;
    }

    public static bool Endpoint(IConfiguration config, string? value, out Uri endpoint)
    {
        endpoint = null!;
        if (value is not { Length: > 0 and <= 2048 } || !Uri.TryCreate(value, UriKind.Absolute, out var candidate) ||
            !SafeOrigin(candidate) || candidate.Fragment.Length != 0 ||
            candidate.AbsolutePath.Contains('%') || value.Any(c => c is '\\' || char.IsControl(c)))
            return false;
        foreach (var rule in config.GetSection("Push:AllowedEndpoints").GetChildren())
        {
            if (!Uri.TryCreate(rule.Value, UriKind.Absolute, out var prefix) || !SafeOrigin(prefix) ||
                prefix.Query.Length != 0 || prefix.Fragment.Length != 0 || !prefix.AbsolutePath.EndsWith('/'))
                continue;
            if (candidate.IdnHost == prefix.IdnHost && candidate.AbsolutePath.StartsWith(prefix.AbsolutePath, StringComparison.Ordinal))
            {
                endpoint = candidate;
                return true;
            }
        }
        return false;
    }

    private static bool SafeOrigin(Uri uri) => uri.Scheme == "https" && uri.IsDefaultPort &&
        uri.HostNameType == UriHostNameType.Dns && uri.UserInfo.Length == 0;
}
