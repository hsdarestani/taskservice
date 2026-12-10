using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static Task<IResult> IssueErpStaffLaunch(Guid tenantId, ErpStaffProof body, HttpContext http, IConfiguration config,
        CancellationToken ct)
    {
        if (!ErpOnboarding.StaffEnabled(config) || ErpAuthentication.TokenSettings(config) is not { } settings ||
            !Uri.TryCreate(config["PublicBaseUrl"], UriKind.Absolute, out var publicBase) || publicBase.Scheme != "https" || publicBase.UserInfo.Length != 0)
            return Task.FromResult(ApiProblem.NotFound());
        if (body.ExternalId is not { } externalId || !ValidExternalId(externalId) || !Valid(body.Name, 120) ||
            body.Name!.Any(char.IsControl) || body.Revision < 1 || StaffPortalRole(config, body.Role) is null ||
            ErpAuthentication.Decode(body.Nonce, 32) is null || ErpAuthentication.Decode(body.Signature, 64) is not { } signature ||
            !FreshErpProof(body.Timestamp, DateTimeOffset.UtcNow)) return Task.FromResult(InvalidErpProof());
        return UseErpTenants(http, config, ct, async (db, caller) =>
        {
            var tenant = await db.ActiveTenants.AsNoTracking().SingleOrDefaultAsync(t => t.Id == tenantId && t.CompanyId == caller.CompanyId, ct);
            if (tenant is null) return ApiProblem.NotFound();
            await Lock(db, $"erp-staff-proof:{caller.InstallationId:D}", ct);
            var credential = await db.Set<ErpInstallationCredential>().AsNoTracking().SingleAsync(x => x.InstallationId == caller.InstallationId, ct);
            if (credential.PublicKey is not { } key || !FreshErpProof(body.Timestamp, DateTimeOffset.UtcNow)) return InvalidErpProof();
            var payload = string.Create(CultureInfo.InvariantCulture,
                $"taskservice-erp-staff-v1\n{settings.Issuer}\n{caller.InstallationId:D}\n{tenantId:D}\n{externalId}\n{body.Role}\n{body.Revision}\n{WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(body.Name!))}\n{body.Timestamp}\n{body.Nonce}");
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(key, out _);
            if (!ecdsa.VerifyData(Encoding.UTF8.GetBytes(payload), signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) return InvalidErpProof();
            var launches = db.Set<ErpStaffLaunch>();
            if (await launches.AnyAsync(x => x.InstallationId == caller.InstallationId && x.Nonce == body.Nonce, ct)) return InvalidErpProof();
            var secret = RandomNumberGenerator.GetBytes(32);
            var launch = new ErpStaffLaunch(tenantId, Guid.NewGuid(), caller.InstallationId, externalId, body.Name!.Trim(), body.Role!,
                body.Revision, caller.CompanyRevision, caller.KeyVersion, body.Nonce!, SHA256.HashData(secret), DateTimeOffset.UtcNow.AddMinutes(2));
            launches.Add(launch);
            var url = new Uri(publicBase, $"/unternehmen/{tenant.Slug}/erp-start/{launch.Id:D}#{Convert.ToHexStringLower(secret)}");
            return Results.Json(new { launch.Id, launch.ExpiresAt, url }, statusCode: 201);
        }, async (db, caller) => (await InstallationTenants(db, caller, id: tenantId).SingleOrDefaultAsync(ct))?.Slug);
    }

    private static async Task<IResult> AcceptErpStaffLaunch(ServiceDb db, string slug, Guid id, ClaimBody body,
        HttpContext http, IConfiguration config, CancellationToken ct)
    {
        if (!ErpOnboarding.StaffEnabled(config) || !http.Request.IsHttps || ErpOnboarding.LinkDigest(body.Token) is not { } digest ||
            await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await LockFeaturePolicy(db, slug, ct);
        await LockCompanyForOperation(db, tenant.CompanyId, ct);
        await Lock(db, $"{tenant.Id}:erp-exchange", ct);
        await Lock(db, $"{tenant.Id}:team", ct);
        var now = DateTimeOffset.UtcNow;
        var launch = await db.Set<ErpStaffLaunch>().FindAsync([tenant.Id, id], ct);
        if (launch is not { UsedAt: null } || launch.ExpiresAt <= now || !CryptographicOperations.FixedTimeEquals(launch.Digest, digest) ||
            await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } current || current.Id != tenant.Id ||
            current.Company.Revision != launch.CompanyRevision || StaffPortalRole(config, launch.ExternalRole) is not { } role)
            return ApiProblem.NotFound();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT set_config('taskservice.erp_installation', {launch.InstallationId.ToString("D")}, true)", ct);
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT ts.erp_current_key({tenant.Id}, {launch.InstallationId}, {launch.KeyVersion}) AS "Value"
            """).SingleAsync(ct)) return ApiProblem.NotFound();

        var users = db.Set<ErpStaffUser>();
        var user = await users.FindAsync([tenant.Id, launch.InstallationId, launch.ExternalId], ct);
        if (user is null)
        {
            if (!ErpOnboarding.CompanyOption(config, tenant.CompanyId, "AllowStaffProvisioning")) return ApiProblem.Denied();
            var accountId = Guid.NewGuid();
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT ts.create_erp_workforce_account({tenant.Id}, {launch.InstallationId}, {accountId}) AS "Value"
                """).SingleAsync(ct)) return ApiProblem.Denied();
            var member = new Member(tenant.Id, Guid.NewGuid(), Actor.SubjectKey(NativeIdentity.Issuer, accountId.ToString("D")), launch.Name, role, true);
            db.Members.Add(member);
            await db.SaveChangesAsync(ct);
            user = new(tenant.Id, launch.InstallationId, launch.ExternalId, accountId, member.Id)
            { ExternalRole = launch.ExternalRole, Revision = launch.Revision };
            users.Add(user);
        }
        else
        {
            var member = await db.Members.FindAsync([tenant.Id, user.MemberId], ct);
            if (user.RevokedAt is not null || member is not { Active: true } || launch.Revision < user.Revision ||
                launch.Revision == user.Revision && (user.ExternalRole != launch.ExternalRole || member.Role != role || member.Name != launch.Name))
                return ErpExchangeConflict("erp_staff_revision", "Die ERP-Berechtigung ist veraltet, widerrufen oder widersprüchlich.");
            if (launch.Revision > user.Revision)
            {
                user.Revision = launch.Revision;
                user.ExternalRole = launch.ExternalRole;
                member.Name = launch.Name;
                member.Role = role;
                member.Revision++;
                await RevokeStaffSessions(db, user.AccountId, now, ct);
            }
        }
        var account = await db.NativeAccounts.SingleAsync(x => x.Id == user.AccountId && x.ErpManaged, ct);
        var session = new NativeSession(Guid.NewGuid(), account.Id, true, now.AddMinutes(15))
        {
            ErpTenantId = tenant.Id, ErpInstallationId = launch.InstallationId,
            ErpKeyVersion = launch.KeyVersion, ErpCompanyRevision = launch.CompanyRevision
        };
        launch.UsedAt = now;
        db.NativeSessions.Add(session);
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), Actor.SubjectKey(NativeIdentity.Issuer, account.Id.ToString("D")), "erp.staff.launched", id, now));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await NativeIdentity.SignIn(http, account, session);
        return Results.Ok(new { path = $"/unternehmen/{slug}/betrieb", role });
    }

    private static Task<IResult> RevokeErpStaffUser(ServiceDb db, Guid tenantId, RevokeStaffUser body, HttpContext http,
        IConfiguration config, CancellationToken ct) => !ErpOnboarding.StaffEnabled(config) ? Task.FromResult(ApiProblem.NotFound())
        : UseErpExchange(db, tenantId, null, http, ct, async caller =>
        {
            if (body.ExternalId is not { } external || !ValidExternalId(external)) return InvalidErpInput("Supply a stable ERP user identifier.");
            var user = await db.Set<ErpStaffUser>().FindAsync([tenantId, caller.InstallationId, external], ct);
            if (user is null) return ApiProblem.NotFound();
            if (user.RevokedAt is not null) return Results.NoContent();
            await Lock(db, $"{tenantId}:team", ct);
            var member = await db.Members.FindAsync([tenantId, user.MemberId], ct);
            var now = DateTimeOffset.UtcNow;
            user.RevokedAt = now;
            if (member is not null) { member.Active = false; member.Revision++; }
            await RevokeStaffSessions(db, user.AccountId, now, ct);
            db.Audit.Add(new(tenantId, Guid.NewGuid(), ErpInstallationActor(caller.InstallationId), "erp.staff.revoked", user.MemberId, now));
            return Results.NoContent();
        }, recordSynchronization: false);

    private static Task RevokeStaffSessions(ServiceDb db, Guid account, DateTimeOffset now, CancellationToken ct) =>
        db.NativeSessions.Where(s => s.AccountId == account && s.Workforce && s.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.RevokedAt, now), ct);

    private static string? StaffPortalRole(IConfiguration config, string? external)
    {
        var role = ErpAuthentication.ValidScope(external) ? config[$"Erp:Onboarding:StaffRoles:{external}"] : null;
        return role is "admin" or "dispatcher" ? role : null;
    }

    private sealed record ErpStaffProof(string? ExternalId, string? Name, string? Role, int Revision, long Timestamp,
        string? Nonce, string? Signature);
    private sealed record RevokeStaffUser(string? ExternalId);
}
