using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

internal sealed record ErpProspectPolicy(bool Enabled, string? Forwarding, string? Reviewers, int? RetentionDays)
{
    internal static ErpProspectPolicy Read(string? json, JsonSerializerOptions options)
    {
        var policy = json is null ? null : JsonSerializer.Deserialize<ErpProspectPolicy>(json, options);
        return new(policy?.Enabled == true, policy?.Forwarding ?? "manual", policy?.Reviewers ?? "administrators",
            policy?.RetentionDays);
    }

    internal bool Valid() => Forwarding is "manual" or "on_acceptance" && Reviewers is "administrators" or "company" &&
        (RetentionDays is null or >= 1 and <= 3650);
}

public static partial class Endpoints
{
    private static void MapErpProspects(RouteGroupBuilder portal)
    {
        var settings = portal.MapGroup("/erp-prospects").WithMetadata(new RequestSizeLimitAttribute(2048));
        settings.MapGet("", ReadErpProspectSettings);
        settings.MapPost("", SaveErpProspectSettings);
        settings.MapPost("/retention", AnonymizeErpProspects).RequireRateLimiting("invitations");
        portal.MapPost("/requests/{id:guid}/prospect-claim", ClaimErpProspect)
            .WithMetadata(new RequestSizeLimitAttribute(2048)).RequireRateLimiting("invitations");
        portal.MapPost("/requests/{id:guid}/prospect", ChangeErpProspect)
            .WithMetadata(new RequestSizeLimitAttribute(2048)).RequireRateLimiting("invitations");
    }

    private static bool SupportsProspects(Tenant tenant, IConfiguration config) => tenant.Company.Edition == Editions.Erp &&
        ErpOnboarding.Enabled(config) && ErpOnboarding.MailBase(config) is not null;

    private static async Task<ErpProspectPolicy> ReadProspectPolicy(ServiceDb db, Tenant tenant, CancellationToken ct) =>
        ErpProspectPolicy.Read(await ErpPortals(db, tenant).AsNoTracking()
            .Select(row => row.ProspectJson).SingleOrDefaultAsync(ct), Json);

    private static bool CanReviewProspect(Actor actor, ErpProspectPolicy policy) => actor.BranchId is null &&
        (actor.Membership?.Role == "admin" || actor.Membership?.Role == "dispatcher" && policy.Reviewers == "company");

    private static async Task<IResult> ReadErpProspectSettings(ServiceDb db, string slug, HttpContext http, IConfiguration config,
        CancellationToken ct)
    {
        PrivateErpResponse(http);
        if (!http.Request.IsHttps || await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } tenant)
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        if (!CanEditErpPortal(config, tenant, await Actor.Read(db, tenant, http, ct))) return ApiProblem.Denied();
        var row = await ErpPortals(db, tenant).AsNoTracking().Select(x => new { x.Revision, x.ProspectJson }).SingleOrDefaultAsync(ct);
        http.Response.Headers.ETag = Tag(row?.Revision ?? 0);
        return Results.Ok(new { revision = row?.Revision ?? 0, policy = ErpProspectPolicy.Read(row?.ProspectJson, Json),
            available = SupportsProspects(tenant, config) && await ProspectMapped(db, tenant, ct) });
    }

    private static Task<IResult> SaveErpProspectSettings(ServiceDb db, string slug, ErpProspectPolicy policy, HttpContext http,
        IConfiguration config, CancellationToken ct)
    {
        PrivateErpResponse(http);
        if (!http.Request.IsHttps) return Task.FromResult(ApiProblem.NotFound());
        if (!policy.Valid()) return Task.FromResult(ApiProblem.Error(422, "invalid_prospect_policy",
            "Prüfe Freigabe, Weiterleitung und Aufbewahrungsfrist."));
        return EditErpPortal(db, slug, http, config, ct, async (tenant, row) =>
        {
            if (policy.Enabled && (!SupportsProspects(tenant, config) || !await ProspectMapped(db, tenant, ct)))
                return ApiProblem.Denied();
            row.ProspectJson = JsonSerializer.Serialize(policy, Json);
            return null;
        });
    }

    private static Task<bool> ProspectMapped(ServiceDb db, Tenant tenant, CancellationToken ct) =>
        db.Set<ErpTenantLink>().AnyAsync(link => link.TenantId == tenant.Id && link.CompanyId == tenant.CompanyId, ct);

    private static async Task<IResult> ClaimErpProspect(ServiceDb db, string slug, Guid id, ClaimBody body,
        HttpContext http, IConfiguration config, CancellationToken ct)
    {
        PrivateErpResponse(http);
        if (!http.Request.IsHttps || IdentitySessions.IsWorkforce(http.User) ||
            ErpOnboarding.LinkDigest(body.Token) is not { } digest ||
            await FindTenant(db, slug, ct) is not { } tenant || !SupportsProspects(tenant, config))
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await Lock(db, $"{tenant.Id}:request:{id}", ct);
        await LockFeaturePolicy(db, slug, ct);
        await LockCompanyForOperation(db, tenant.CompanyId, ct);
        if (await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } live || live.Id != tenant.Id ||
            !(await ReadProspectPolicy(db, live, ct)).Enabled || !await ProspectMapped(db, live, ct))
            return ApiProblem.NotFound();
        var request = await FindRequest(db, live, id, ct);
        var claim = await db.Claims.FindAsync([live.Id, id], ct);
        var now = DateTimeOffset.UtcNow;
        if (request is not { ProspectState: "unverified", CustomerKey: null } || claim is not { ConsumedAt: null } ||
            claim.ExpiresAt <= now || !CryptographicOperations.FixedTimeEquals(claim.Digest, digest))
            return ApiProblem.NotFound();

        var email = request.ContactEmail;
        await Lock(db, $"erp-email:{email}", ct);
        var accounts = await db.NativeAccounts.FromSqlInterpolated($"SELECT * FROM ts.native_accounts WHERE email={email} FOR UPDATE").ToListAsync(ct);
        var account = accounts.SingleOrDefault();
        var signedIn = NativeIdentity.CustomerSubject(http.User);
        if (account is not null && (account.Workforce || account.Id != signedIn) || account is null && signedIn is not null)
            return ErpExchangeConflict("prospect_account_required", "Melde dich mit einem passenden Kundenkonto an, um die Anfrage zu bestätigen.");
        if (account is null)
        {
            if (!NativeIdentity.ValidPassword(body.Password)) return ApiProblem.Error(422, "prospect_password_required",
                "Lege ein Passwort mit 12 bis 128 Zeichen fest.");
            if (!NativeIdentity.TryHashCustomerPassword(email, body.Password!, out account)) return Results.StatusCode(429);
            var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO ts.native_accounts (id,email,password_hash) VALUES ({account.Id},{account.Email},{account.PasswordHash})
                ON CONFLICT (email) DO NOTHING
                """, ct);
            if (inserted != 1) return ErpExchangeConflict("prospect_account_required",
                "Melde dich mit einem passenden Kundenkonto an, um die Anfrage zu bestätigen.");
        }
        await db.NativeAccounts.Where(x => x.Id == account.Id && x.VerifiedAt == null).ExecuteUpdateAsync(set => set
            .SetProperty(x => x.VerifiedAt, now).SetProperty(x => x.MailTenantId, live.Id), ct);
        var session = new NativeSession(Guid.NewGuid(), account.Id, false, now.AddHours(4));
        db.NativeSessions.Add(session);
        claim.ConsumedAt = now;
        request.CustomerKey = Actor.SubjectKey(NativeIdentity.Issuer, account.Id.ToString("D"));
        request.ProspectState = "review";
        request.Revision++;
        Workflow.Record(db, request, new(request.CustomerKey, null), "erp.prospect.verified");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        account.VerifiedAt ??= now;
        await NativeIdentity.SignIn(http, account, session);
        return Results.NoContent();
    }

    private static async Task<IResult> ChangeErpProspect(ServiceDb db, string slug, Guid id, ProspectCommand body, HttpContext http,
        IConfiguration config, CancellationToken ct)
    {
        PrivateErpResponse(http);
        if (!http.Request.IsHttps || await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } tenant)
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await Lock(db, $"{tenant.Id}:request:{id}", ct);
        await LockFeaturePolicy(db, slug, ct);
        await LockCompanyForOperation(db, tenant.CompanyId, ct);
        if (await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } live || live.Id != tenant.Id)
            return ApiProblem.NotFound();
        await Lock(db, $"{live.Id}:erp-exchange", ct);
        var actor = await Actor.Read(db, live, http, ct);
        var policy = await ReadProspectPolicy(db, live, ct);
        if (!CanReviewProspect(actor, policy)) return ApiProblem.Denied();
        if (await FindRequest(db, live, id, ct) is not { ProspectState: not null and not "unverified" and not "anonymized" } request)
            return ApiProblem.NotFound();
        if (http.Request.Headers.IfMatch.ToString() != Tag(request.Revision))
            return ApiProblem.Error(412, "stale_revision", "Lade den aktuellen Stand der Anfrage.");
        var now = DateTimeOffset.UtcNow;
        var canForward = (await ElectricalFeatures.LoadPolicy(db, live, ct)).AvailableFor(actor, ElectricalFeatures.IntegrationInbox, true) &&
            await ProspectMapped(db, live, ct);

        switch (body.Action)
        {
            case "accept" when request.ProspectState == "review":
                if (policy.Forwarding == "on_acceptance" && !canForward) return ApiProblem.Denied();
                request.ProspectState = "accepted";
                if (policy.Forwarding == "on_acceptance") ForwardProspect(db, live, request, now);
                break;
            case "forward" when request is { ProspectState: "accepted", ProspectForwardedAt: null }:
                if (!canForward) return ApiProblem.Denied();
                ForwardProspect(db, live, request, now);
                break;
            case "reject" or "spam" when request.ProspectForwardedAt is null && request.ProspectState is "review" or "accepted":
                request.ProspectState = body.Action == "spam" ? "spam" : "rejected";
                request.ProspectDisposedAt = now;
                request.State = "cancelled";
                break;
            case "hold" or "release":
                if (!CanEditErpPortal(config, live, actor)) return ApiProblem.Denied();
                request.ProspectRetentionHold = body.Action == "hold";
                break;
            case "approve_conversion" when request is { ProspectState: "accepted", ProspectForwardedAt: not null }:
                if (!CanEditErpPortal(config, live, actor) || !canForward) return ApiProblem.Denied();
                if (await ApproveProspectConversion(db, live, request, body, config, now, ct) is { } problem) return problem;
                break;
            default:
                return ErpExchangeConflict("invalid_prospect_action", "Dieser Bearbeitungsschritt ist für die Anfrage nicht verfügbar.");
        }
        request.Revision++;
        Workflow.Record(db, request, actor, "erp.prospect." + body.Action);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        http.Response.Headers.ETag = Tag(request.Revision);
        return Results.NoContent();
    }

    private static void ForwardProspect(ServiceDb db, Tenant tenant, ServiceRequest request, DateTimeOffset now)
    {
        request.ProspectForwardedAt = now;
        request.State = "verified";
        QueueErpRequest(db, tenant, request);
    }

    private static async Task<IResult> AnonymizeErpProspects(ServiceDb db, string slug, HttpContext http, IConfiguration config,
        CancellationToken ct)
    {
        PrivateErpResponse(http);
        if (!http.Request.IsHttps || await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } tenant)
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await LockFeaturePolicy(db, slug, ct);
        await LockCompanyForOperation(db, tenant.CompanyId, ct);
        if (await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } live || live.Id != tenant.Id)
            return ApiProblem.NotFound();
        var actor = await Actor.Read(db, live, http, ct);
        if (!CanEditErpPortal(config, live, actor)) return ApiProblem.Denied();
        if ((await ReadProspectPolicy(db, live, ct)).RetentionDays is not { } days)
            return ErpExchangeConflict("prospect_retention_disabled", "Lege zuerst eine freigegebene Aufbewahrungsfrist fest.");
        var cutoff = DateTimeOffset.UtcNow.AddDays(-days);
        var candidates = await db.Requests.AsNoTracking().Where(r => r.TenantId == live.Id &&
            (r.ProspectState == "unverified" || r.ProspectState == "rejected" || r.ProspectState == "spam") &&
            r.ProspectForwardedAt == null && !r.ProspectRetentionHold && (r.ProspectDisposedAt ?? r.CreatedAt) <= cutoff &&
            !db.PrivacyCases.Any(p => p.TenantId == r.TenantId && p.RequestId == r.Id))
            .OrderBy(r => r.ProspectDisposedAt ?? r.CreatedAt).ThenBy(r => r.Id).Select(r => r.Id).Take(25).ToArrayAsync(ct);
        var count = 0;
        foreach (var id in candidates)
        {
            if (await db.Database.SqlQuery<bool>($"""
                SELECT CASE WHEN pg_try_advisory_xact_lock(hashtextextended({$"{live.Id}:request:{id}"}, 0))
                  AND pg_try_advisory_xact_lock(hashtextextended({$"{live.Id}:privacy-request:{id}"}, 0))
                  THEN ts.anonymize_erp_prospect({live.Id}, {id}, {actor.Key}) ELSE false END AS "Value"
                """).SingleAsync(ct))
                count++;
        }
        await tx.CommitAsync(ct);
        return Results.Ok(new { anonymized = count });
    }

    private sealed record ProspectCommand(string? Action, string? CustomerNumber, string? ContactReference, string? Role);
}
