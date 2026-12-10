using System.Diagnostics;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class NativeIdentity
{
    private static void MapCustomerLinks(RouteGroupBuilder auth)
    {
        var links = auth.MapGroup("/customer-links").WithMetadata(new RequestSizeLimitAttribute(4096));
        links.MapPost("/{purpose}", IssueCustomerLink);
        links.MapPost("/{purpose}/consume", ConsumeCustomerLink);
        auth.MapGet("/customer-sessions", ReadCustomerSessions);
        auth.MapPost("/customer-sessions/{id:guid}/revoke", RevokeCustomerSession);
    }

    internal static bool CustomerLinksEnabled(IConfiguration config) =>
        Enabled(config) && config.GetValue<bool>("Identity:CustomerLinksEnabled");

    private static async Task<IResult> IssueCustomerLink(string purpose, CustomerLinkRequest input, ServiceDb db,
        HttpContext http, IConfiguration config, IDataProtectionProvider protection, CancellationToken ct)
    {
        if (!CustomerLinksEnabled(config) || !http.Request.IsHttps || purpose is not ("magic" or "recovery")) return ApiProblem.NotFound();
        var started = Stopwatch.GetTimestamp();
        var address = NormalizeEmail(input.Email) ?? "";
        var account = await db.NativeAccounts.AsNoTracking().SingleOrDefaultAsync(a => a.Email == address &&
            !a.Workforce && a.VerifiedAt != null && a.SetupExpiresAt == null, ct);
        if (account?.MailTenantId is { } tenantId && ErpOnboarding.MailBase(config) is { } publicBase)
        {
            await using var tx = await db.ForTenant(tenantId, ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({$"customer-link:{account.Id:D}"}, 0))", ct);
            var now = DateTimeOffset.UtcNow;
            var links = db.Set<NativeCustomerLink>();
            if (!await links.AnyAsync(x => x.AccountId == account.Id && x.Purpose == purpose && x.IssuedAt > now.AddMinutes(-2), ct))
            {
                await links.Where(x => x.AccountId == account.Id && x.Purpose == purpose && x.UsedAt == null && x.ExpiresAt > now)
                    .ExecuteUpdateAsync(set => set.SetProperty(x => x.UsedAt, now), ct);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DELETE FROM ts.native_customer_links WHERE id IN (SELECT id FROM ts.native_customer_links
                    WHERE expires_at < {now.AddDays(-1)} ORDER BY expires_at LIMIT 100)
                    """, ct);
                var token = RandomNumberGenerator.GetBytes(32);
                var link = new NativeCustomerLink(Guid.NewGuid(), account.Id, purpose, SHA256.HashData(token), now, now.AddMinutes(10));
                links.Add(link);
                var slug = await db.Tenants.Where(t => t.Id == tenantId).Select(t => t.Slug).SingleAsync(ct);
                var destination = Uri.EscapeDataString($"/unternehmen/{slug}/konto");
                var url = new Uri(publicBase, $"/anmelden?link={purpose}&returnTo={destination}#{link.Id:D}.{Convert.ToHexStringLower(token)}");
                Workflow.QueueMail(db, tenantId, protection, account.Email, purpose == "magic" ? "TaskService-Anmeldelink" : "TaskService-Passwort zurücksetzen",
                    $"Öffnen Sie diesen einmaligen Link: {url}", MailHeld(config));
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        var remaining = TimeSpan.FromMilliseconds(325) - Stopwatch.GetElapsedTime(started);
        if (remaining > TimeSpan.Zero) await Task.Delay(remaining, ct);
        return Results.Accepted();
    }

    private static async Task<IResult> ConsumeCustomerLink(string purpose, CustomerLinkAcceptance input, ServiceDb db,
        HttpContext http, IConfiguration config, CancellationToken ct)
    {
        if (!CustomerLinksEnabled(config) || !http.Request.IsHttps || purpose is not ("magic" or "recovery") ||
            input.Id == Guid.Empty || ErpOnboarding.LinkDigest(input.Token) is not { } digest) return ApiProblem.NotFound();
        if (purpose == "recovery" && !ValidPassword(input.Password))
            return ApiProblem.Error(422, "invalid_password", "Verwenden Sie ein Passwort mit 12 bis 128 Zeichen.");
        if (purpose == "recovery" && !PasswordSlots.Wait(0)) return Results.StatusCode(429);
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var links = db.Set<NativeCustomerLink>();
            var initial = await links.AsNoTracking().SingleOrDefaultAsync(x => x.Id == input.Id, ct);
            if (initial is null) return ApiProblem.NotFound();
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({$"customer-link:{initial.AccountId:D}"}, 0))", ct);
            var link = await links.FindAsync([input.Id], ct);
            var now = DateTimeOffset.UtcNow;
            if (link is not { UsedAt: null } || link.Purpose != purpose || link.ExpiresAt <= now ||
                !CryptographicOperations.FixedTimeEquals(link.Digest, digest)) return ApiProblem.NotFound();
            var accounts = await db.NativeAccounts.FromSqlInterpolated($"SELECT * FROM ts.native_accounts WHERE id={link.AccountId} FOR UPDATE").ToListAsync(ct);
            if (accounts.SingleOrDefault() is not { Workforce: false, VerifiedAt: not null, SetupExpiresAt: null } account)
                return ApiProblem.NotFound();
            link.UsedAt = now;
            NativeSession? session = null;
            if (purpose == "magic")
            {
                session = new(Guid.NewGuid(), account.Id, false, now.AddHours(4));
                db.NativeSessions.Add(session);
            }
            else
            {
                account.PasswordHash = HashPassword(account, input.Password!);
                account.Failures = 0;
                account.LockUntil = null;
                await db.NativeSessions.Where(s => s.AccountId == account.Id && !s.Workforce && s.RevokedAt == null)
                    .ExecuteUpdateAsync(set => set.SetProperty(s => s.RevokedAt, now), ct);
                await links.Where(x => x.AccountId == account.Id && x.UsedAt == null && x.Id != link.Id)
                    .ExecuteUpdateAsync(set => set.SetProperty(x => x.UsedAt, now), ct);
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            if (session is not null) await SignIn(http, account, session);
            else await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        }
        finally { if (purpose == "recovery") PasswordSlots.Release(); }
    }

    private static async Task<IResult> ReadCustomerSessions(ServiceDb db, HttpContext http, CancellationToken ct)
    {
        if (CustomerSubject(http.User) is not { } account) return ApiProblem.Denied();
        var now = DateTimeOffset.UtcNow;
        var current = http.User.FindFirstValue(SessionClaim);
        var items = await db.NativeSessions.AsNoTracking().Where(s => s.AccountId == account && !s.Workforce &&
            s.RevokedAt == null && s.ExpiresAt > now).OrderByDescending(s => s.ExpiresAt).Take(50)
            .Select(s => new { s.Id, s.ExpiresAt }).ToArrayAsync(ct);
        return Results.Ok(items.Select(s => new { s.Id, s.ExpiresAt, current = s.Id.ToString("D") == current }));
    }

    private static async Task<IResult> RevokeCustomerSession(Guid id, ServiceDb db, HttpContext http, CancellationToken ct)
    {
        if (CustomerSubject(http.User) is not { } account) return ApiProblem.Denied();
        await db.NativeSessions.Where(s => s.Id == id && s.AccountId == account && !s.Workforce && s.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.RevokedAt, DateTimeOffset.UtcNow), ct);
        if (http.User.FindFirstValue(SessionClaim) == id.ToString("D"))
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Results.NoContent();
    }

    internal static bool TryHashCustomerPassword(string email, string password, out NativeAccount account)
    {
        account = new() { Id = Guid.NewGuid(), Email = email, PasswordHash = "" };
        if (!PasswordSlots.Wait(0)) return false;
        try { account.PasswordHash = HashPassword(account, password); return true; }
        finally { PasswordSlots.Release(); }
    }

    internal static Guid? CustomerSubject(ClaimsPrincipal principal) =>
        principal.Identity?.IsAuthenticated == true && principal.FindFirstValue("ts:realm") == "customer" &&
        principal.FindFirstValue("ts:issuer") == Issuer && Guid.TryParseExact(principal.FindFirstValue("sub"), "D", out var account)
            ? account : null;

    private sealed record CustomerLinkRequest(string? Email);
    private sealed record CustomerLinkAcceptance(Guid Id, string? Token, string? Password);
}
