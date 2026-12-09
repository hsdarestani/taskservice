using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static async Task<IResult> EnrollInvitedWorkforce(ServiceDb db, string slug, Guid id, NativeInviteSetup input,
        HttpContext http, IDataProtectionProvider protection, IConfiguration config, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!NativeIdentity.Enabled(config) || !http.Request.IsHttps || http.User.Identity?.IsAuthenticated == true ||
            input.Token is not { Length: 64 } token || !token.All(Uri.IsHexDigit) ||
            await FindTenant(db, slug, ct) is not { } tenant)
            return ApiProblem.NotFound();

        await using var tx = await db.ForTenant(tenant.Id, ct);
        await Lock(db, $"{tenant.Id}:team", ct);
        var now = DateTimeOffset.UtcNow;
        if (await db.MemberInvites.FindAsync([tenant.Id, id], ct) is not { } invite || !ValidInvite(invite, token, now))
            return ApiProblem.NotFound();
        if (invite.Role == "admin" &&
            await db.Members.AnyAsync(x => x.TenantId == tenant.Id && x.Role == "admin" && x.Active, ct))
            return ApiProblem.Error(409, "admin_exists", "Das Unternehmen verfügt bereits über eine Administration.");
        var email = NativeIdentity.NormalizeEmail(invite.Email);
        if (email is null)
            return ApiProblem.NotFound();
        if (await db.NativeAccounts.AnyAsync(x => x.Email == email, ct))
            return ExistingWorkforceAccount();

        var setup = protection.CreateProtector("taskservice-workforce-invitation-setup-v1",
            tenant.Id.ToString("D"), invite.Id.ToString("D")).ToTimeLimitedDataProtector();
        if (input.Challenge is null && input.Password is null && input.Code is null)
        {
            var seed = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
            var seedCipher = NativeIdentity.TotpProtector(protection).Protect(seed);
            return Results.Ok(new { key = NativeIdentity.SetupKey(protection, seedCipher),
                challenge = setup.Protect(seed, TimeSpan.FromMinutes(10)) });
        }

        if (input.Challenge is not { Length: > 0 and <= 512 } || !NativeIdentity.ValidPassword(input.Password))
            return ApiProblem.Error(422, "invalid_invite_setup", "Prüfe dein Passwort und den Code aus der Authenticator-App.");
        string encrypted;
        try
        {
            encrypted = NativeIdentity.TotpProtector(protection).Protect(setup.Unprotect(input.Challenge));
        }
        catch (CryptographicException)
        {
            return ApiProblem.Error(422, "expired_invite_setup", "Öffne die Einrichtung erneut, um einen neuen Schlüssel zu erhalten.");
        }

        var step = NativeIdentity.VerifyTotp(protection, encrypted, input.Code, null, now);
        if (step is null)
            return ApiProblem.Error(422, "invalid_invite_setup", "Prüfe dein Passwort und den Code aus der Authenticator-App.");
        if (!NativeIdentity.PasswordSlots.Wait(0))
            return Results.StatusCode(429);
        var account = new NativeAccount { Id = Guid.NewGuid(), Email = email, PasswordHash = "" };
        string hash;
        try
        {
            hash = NativeIdentity.HashPassword(account, input.Password!);
        }
        finally
        {
            NativeIdentity.PasswordSlots.Release();
        }
        var added = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ts.native_accounts (id, email, password_hash, workforce, totp_cipher, last_totp_step)
            VALUES ({account.Id}, {email}, {hash}, true, {encrypted}, {step.Value})
            ON CONFLICT (email) DO NOTHING
            """, ct);
        if (added != 1)
            return ExistingWorkforceAccount();

        var subject = Actor.SubjectKey(NativeIdentity.Issuer, account.Id.ToString("D"));
        db.Members.Add(new(tenant.Id, Guid.NewGuid(), subject, invite.Name, invite.Role, true));
        invite.UsedAt = now;
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), subject, "team.invite.accept", invite.Id, now));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { invite.Role });
    }

    private static IResult ExistingWorkforceAccount() =>
        ApiProblem.Error(409, "existing_invite_account", "Für diese Adresse gibt es bereits ein Konto. Melde dich mit deinem Arbeitskonto an oder wende dich an die Kontoverwaltung.");

    private sealed record NativeInviteSetup(string? Token, string? Challenge, string? Password, string? Code);
}
