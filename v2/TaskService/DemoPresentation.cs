using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

internal static class DemoPresentation
{
    internal const string TenantClaim = "ts:demo_tenant";
    private const string RoleClaim = "ts:demo_role";
    private const string SlugClaim = "ts:demo_slug";
    internal const string WorkforceAssurance = "presenter-demo-workforce";

    private sealed record Role(string Id, bool Erp, string? WorkforceRole, bool ErpCustomer = false)
    {
        public bool Workforce => WorkforceRole is not null;
    }

    private static readonly Role[] Roles =
    [
        new("standalone-admin", false, "admin"), new("standalone-technician", false, "technician"),
        new("standalone-customer", false, null), new("erp-admin", true, "admin"),
        new("erp-customer", true, null, true), new("erp-prospect", true, null)
    ];

    private static bool Enabled(IConfiguration configuration) => NativeIdentity.Enabled(configuration) &&
        NativeIdentity.Demo(configuration) && NativeIdentity.MailHeld(configuration) &&
        configuration.GetValue<bool>("Demo:Presentation:Enabled");

    private static string? Slug(IConfiguration config, bool erp) =>
        config[erp ? "Demo:Presentation:ErpTenant" : "Demo:Presentation:StandaloneTenant"];

    private static string? Email(IConfiguration config, Role role)
    {
        var email = NativeIdentity.NormalizeEmail(config["Demo:Presentation:Accounts:" + role.Id.Replace('-', '_')]);
        return email?.EndsWith("@taskservice-demo.invalid", StringComparison.Ordinal) == true ? email : null;
    }

    internal static void Map(WebApplication app)
    {
        app.MapGet("/api/v1/demo", (IConfiguration config) =>
        {
            if (!NativeIdentity.Demo(config)) return ApiProblem.NotFound();
            return Results.Ok(new
            {
                standalone = Enabled(config) ? Slug(config, false) : config["Routing:DefaultTenantSlug"],
                erp = Enabled(config) ? Slug(config, true) : null,
                presenterAccess = Enabled(config)
            });
        });
        Endpoints.MapDemoPresenter(app);
    }

    internal static bool ValidPrincipal(ClaimsPrincipal principal, IConfiguration config, bool workforce)
    {
        if (!Enabled(config) || !Guid.TryParse(principal.FindFirstValue(TenantClaim), out _) ||
            Roles.SingleOrDefault(r => r.Id == principal.FindFirstValue(RoleClaim)) is not { } role ||
            role.Workforce != workforce || principal.HasClaim("taskservice_role", "platform_admin"))
            return false;
        return Email(config, role) is { } email && principal.FindFirstValue("email") == email &&
            Slug(config, role.Erp) is { } slug && principal.FindFirstValue(SlugClaim) == slug;
    }

    internal static bool AllowsMembership(ClaimsPrincipal principal, string membershipRole) =>
        !principal.HasClaim(claim => claim.Type == TenantClaim) ||
        Roles.Any(role => role.Id == principal.FindFirstValue(RoleClaim) && role.WorkforceRole == membershipRole);

    internal static bool AllowsRequest(HttpContext http)
    {
        if (!http.User.HasClaim(claim => claim.Type == TenantClaim)) return true;
        var path = http.Request.Path;
        return path == "/api/v1/session" || path == "/api/v1/logout" || path == "/hubs/conversations" ||
            path.StartsWithSegments("/api/v1/tenants/" + http.User.FindFirstValue(SlugClaim));
    }

    internal static IResult Status(HttpContext http, IConfiguration config, IAntiforgery antiforgery)
    {
        if (!Enabled(config)) return ApiProblem.NotFound();
        return Results.Ok(new
        {
            csrfToken = antiforgery.GetAndStoreTokens(http).RequestToken,
            roles = Roles.Where(role => Slug(config, role.Erp) is not null && Email(config, role) is not null).Select(role => role.Id)
        });
    }

    internal static async Task<IResult> Enter(string id, HttpContext http, ServiceDb db, IConfiguration config,
        ILoggerFactory logs, CancellationToken ct)
    {
        if (!http.Request.IsHttps || !Enabled(config) || Roles.SingleOrDefault(role => role.Id == id) is not { } selected ||
            Slug(config, selected.Erp) is not { } slug || Email(config, selected) is not { } email)
            return ApiProblem.NotFound();
        var tenant = await Endpoints.FindTenant(db, slug, ct);
        if (tenant is null || tenant.Company.Edition != (selected.Erp ? Editions.Erp : Editions.Standalone))
            return ApiProblem.NotFound();
        var account = await db.NativeAccounts.AsNoTracking().SingleOrDefaultAsync(x => x.Email == email, ct);
        if (account is null || account.PlatformAdmin || account.ErpManaged ||
            account.Workforce != selected.Workforce || account.SetupExpiresAt is not null ||
            account.LockUntil > DateTimeOffset.UtcNow)
            return ApiProblem.Denied();

        await using var tx = await db.ForTenant(tenant.Id, ct);
        var subject = Actor.SubjectKey(NativeIdentity.Issuer, account.Id.ToString("D"));
        if (selected.Workforce)
        {
            if (!await db.Members.AnyAsync(x => x.TenantId == tenant.Id && x.SubjectKey == subject &&
                x.Role == selected.WorkforceRole && x.Active, ct))
                return ApiProblem.Denied();
        }
        else if (selected.Erp)
        {
            if (account.VerifiedAt is null ||
                await ErpCustomerAccess.ActiveGrants(db, tenant, subject).AnyAsync(ct) != selected.ErpCustomer)
                return ApiProblem.Denied();
        }

        var session = new NativeSession(Guid.NewGuid(), account.Id, selected.Workforce, DateTimeOffset.UtcNow.AddMinutes(45));
        db.NativeSessions.Add(session);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var claims = new System.Security.Claims.Claim[] { new(TenantClaim, tenant.Id.ToString("D")), new(RoleClaim, id), new(SlugClaim, slug) };
        await NativeIdentity.SignIn(http, account, session, selected.Workforce ? WorkforceAssurance : null,
            selected.Workforce ? IdentitySessions.DemoWorkforceCookie : IdentitySessions.DemoCustomerCookie, claims);
        logs.CreateLogger(nameof(DemoPresentation)).LogInformation("Presenter opened {DemoRole} in {DemoTenant}", id, slug);

        var destination = selected.WorkforceRole == "technician" ? "/technik" : selected.Workforce ? "/betrieb" : "/konto";
        return Results.Ok(new { slug, path = "/unternehmen/" + slug + destination, workforce = selected.Workforce });
    }
}

public static partial class Endpoints
{
    internal static void MapDemoPresenter(WebApplication app)
    {
        var presenter = app.MapGroup("/api/v1/platform/demo").AddEndpointFilter<CsrfFilter>();
        presenter.MapGet("", (HttpContext http, IConfiguration config, IAntiforgery antiforgery) =>
            Operator(http, config) is null ? ApiProblem.Denied() : DemoPresentation.Status(http, config, antiforgery));
        presenter.MapPost("/{id}", (string id, HttpContext http, ServiceDb db, IConfiguration config,
            ILoggerFactory logs, CancellationToken ct) => Operator(http, config) is null
                ? Task.FromResult(ApiProblem.Denied()) : DemoPresentation.Enter(id, http, db, config, logs, ct))
            .RequireRateLimiting("native-auth").WithMetadata(new RequestSizeLimitAttribute(1024));
    }
}
