using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static void MapPlatform(WebApplication app)
    {
        var group = app.MapGroup("/api/v1/platform").AddEndpointFilter<CsrfFilter>();
        MapCompanyBranding(group);
        MapDomainClaims(group);
        MapErpAdministration(group);
        group.MapGet("/policies/{scope}", ReadPolicy);
        group.MapPost("/policies/{scope}", SavePolicy).WithMetadata(new RequestSizeLimitAttribute(8192));
        group.MapGet("/access", (HttpContext http, IConfiguration config) =>
            Operator(http, config) is null ? ApiProblem.Denied() : Results.Ok(new { authorized = true }));
        group.MapGet("/overview", Platform);
        group.MapGet("/companies/{slug}/summary", ReadCompanySummary);
        group.MapGet("/system-status", ReadPlatformSystemStatus).RequireRateLimiting("platform-status");
        group.MapGet("/companies/{slug}/features", CompanyFeatures);
        group.MapGet("/companies/{slug}/edition", ReadPlatformEdition);
        group.MapGet("/companies/{slug}/scoped-features", ScopedFeatures);
        group.MapGet("/companies/{slug}/branches", CompanyBranches);
        group.MapGet("/audit", PlatformAuditLog);
        group.MapGet("/companies/{slug}/setup", AdminSetupStatus);
        group.MapPost("/companies/{slug}/setup", InviteInitialAdmin).WithMetadata(new RequestSizeLimitAttribute(4096)).RequireRateLimiting("invitations");
        group.MapPost("/companies/{slug}/setup/{id:guid}/revoke", RevokeInitialAdmin).RequireRateLimiting("invitations");
        group.MapPost("/companies", CreateCompany).WithMetadata(new RequestSizeLimitAttribute(4096));
        group.MapPost("/companies/{slug}/commands", ModifyCompany).WithMetadata(new RequestSizeLimitAttribute(16384));
    }

    private static async Task<IResult> ReadPlatformSystemStatus(ServiceDb db, HttpContext http, IConfiguration config,
        IOptionsMonitor<OpenIdConnectOptions> oidc, ReleaseGate gate, CancellationToken ct)
    {
        if (Operator(http, config) is null) return ApiProblem.Denied();

        var blockedAt = await gate.Check(db, config, oidc, ct);
        return Results.Ok(new
        {
            readiness = blockedAt is null ? "ready" : "blocked",
            blockedAt,
            checkedAt = DateTimeOffset.UtcNow,
            enforced = config.GetValue<bool>("Operations:RequireProductionReadiness"),
            demo = NativeIdentity.Demo(config),
            mailHeld = NativeIdentity.MailHeld(config),
            pushHeld = !PushSettings.Available(config)
        });
    }

    private static async Task<IResult> Platform(Guid? cursor, string? q, string? lifecycle, string? edition,
        string? view, bool? includeInternal, bool? includeArchived,
        HttpContext http, IConfiguration config, CancellationToken ct)
    {
        if (Operator(http, config) is null)
            return ApiProblem.Denied();
        if (q is { Length: > 120 } || lifecycle is not (null or "active" or "suspended" or "deactivated") ||
            edition is not (null or "standalone" or "erp") || view is not (null or "directory" or "dashboard"))
            return ApiProblem.Error(422, "invalid_company_filter", "Prüfe Suchbegriff und Portalstatus.");
        await using var db = OpenPlatform(config);
        if (db is null)
            return PlatformUnavailable();
        var internalSlugs = config.GetSection("Demo:InternalTenants").Get<string[]>() ?? [];
        var presentationSlugs = new[] { config["Routing:DefaultTenantSlug"], config["Demo:Presentation:StandaloneTenant"],
            config["Demo:Presentation:ErpTenant"] }
            .OfType<string>().ToArray();
        var demo = NativeIdentity.Demo(config);
        var all = db.Tenants.AsNoTracking();
        var internalPortals = all.Where(t => internalSlugs.Contains(t.Slug) ||
            demo && !presentationSlugs.Contains(t.Slug) &&
            (t.Slug.StartsWith("qa-") || t.Slug.StartsWith("erp-smoke-") || t.Slug.StartsWith("release-fixture")));
        var query = all;
        if (view is not null && includeInternal != true)
            query = query.Where(t => !internalPortals.Any(hidden => hidden.Id == t.Id));
        if (view is not null && includeArchived != true && lifecycle != "deactivated")
            query = query.Where(t => t.Lifecycle != "deactivated");
        var totals = view == "dashboard"
            ? await query.GroupBy(_ => 1).Select(rows => new
            {
                portals = rows.Count(),
                active = rows.Count(t => t.Lifecycle == "active" && t.Company.Active),
                suspended = rows.Count(t => t.Lifecycle == "suspended" || !t.Company.Active),
                erp = rows.Count(t => t.Company.Edition == Editions.Erp)
            }).SingleOrDefaultAsync(ct)
            : null;
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            query = query.Where(t => t.Name.ToLower().Contains(term) || t.Slug.Contains(term));
        }
        if (lifecycle is not null)
            query = view is null ? query.Where(t => t.Lifecycle == lifecycle) : lifecycle switch
            {
                "active" => query.Where(t => t.Lifecycle == "active" && t.Company.Active),
                "suspended" => query.Where(t => t.Lifecycle == "suspended" || t.Lifecycle == "active" && !t.Company.Active),
                _ => query.Where(t => t.Lifecycle == "deactivated")
            };
        if (edition is not null)
            query = query.Where(t => t.Company.Edition == edition);
        if (cursor is { } after)
            query = query.Where(x => x.Id.CompareTo(after) > 0);
        var rows = await query.OrderBy(x => x.Id).Take(view == "dashboard" ? 5 : 51).ToArrayAsync(ct);
        return Results.Ok(new
        {
            items = rows.Take(50).Select(CompanyView),
            totals,
            erpRegistrationEnabled = config.GetValue<bool>("Erp:Enabled"),
            nextCursor = rows.Length == 51 ? rows[49].Id : (Guid?)null
        });
    }

    private static async Task<IResult> ReadCompanySummary(string slug, HttpContext http, IConfiguration config,
        CancellationToken ct)
    {
        if (Operator(http, config) is null)
            return ApiProblem.Denied();
        await using var db = OpenPlatform(config);
        if (db is null)
            return PlatformUnavailable();
        var tenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(t => t.Slug == slug, ct);
        return tenant is null ? ApiProblem.NotFound() : Results.Ok(CompanyView(tenant));
    }

    private static async Task<IResult> PlatformAuditLog(DateTimeOffset? before, Guid? cursor, string? slug, HttpContext http,
        IConfiguration config, CancellationToken ct)
    {
        if (Operator(http, config) is null)
            return ApiProblem.Denied();
        await using var db = OpenPlatform(config);
        if (db is null)
            return PlatformUnavailable();
        var query = db.PlatformAudit.AsNoTracking();
        if (slug is not null)
        {
            var tenant = await db.Tenants.AsNoTracking().Where(t => t.Slug == slug)
                .Select(t => new { t.Id, t.CompanyId }).SingleOrDefaultAsync(ct);
            if (tenant is null)
                return ApiProblem.NotFound();
            query = query.Where(x => x.TenantId == tenant.Id || x.TenantId == null && x.CompanyId == tenant.CompanyId);
        }
        if (before is { } time && cursor is { } id)
        {
            var utc = time.ToUniversalTime();
            query = query.Where(x => x.RecordedAt < utc || x.RecordedAt == utc && x.Id.CompareTo(id) < 0);
        }
        var rows = await (from action in query
            join tenant in db.Tenants.AsNoTracking() on action.TenantId equals (Guid?)tenant.Id into tenants
            from tenant in tenants.DefaultIfEmpty()
            join company in db.Set<Company>().AsNoTracking() on action.CompanyId equals (Guid?)company.Id into companies
            from company in companies.DefaultIfEmpty()
            orderby action.RecordedAt descending, action.Id descending
            select new { action.Id, Slug = tenant.Slug ?? company.ExternalReference ?? action.CompanyId.ToString(),
                action.Action, action.Reason, action.RecordedAt, action.Actor, action.CompanyId, action.TargetId })
            .Take(51).ToArrayAsync(ct);
        return Results.Ok(new
        {
            items = rows.Take(50),
            next = rows.Length == 51 ? new { id = rows[49].Id, before = rows[49].RecordedAt } : null
        });
    }

    private static Task<IResult> CreateCompany(NewCompany body, HttpContext http, IConfiguration config, CancellationToken ct) =>
        ApplyCompany(http, config, body.Slug, new CompanyCommand("provision", body.Name, body.Accent, null, ParentSlug: body.ParentSlug), ct);

    private static Task<IResult> ModifyCompany(string slug, CompanyCommand body, HttpContext http, IConfiguration config,
        CancellationToken ct) =>
        body.Action is "brand" or "suspend" or "activate" or "deactivate" or "feature" or "features" or "scoped_feature" or "branch" or "branch_assignment" or "plan" or "form" or "edition"
            ? ApplyCompany(http, config, slug, body, ct)
            : Task.FromResult(ApiProblem.Error(422, "invalid_company_action", "Diese Unternehmensaktion ist ungültig."));

    private static async Task<IResult> ApplyCompany(HttpContext http, IConfiguration config, string? slug, CompanyCommand body,
        CancellationToken ct, InvoiceScanner? logoScanner = null)
    {
        if (Operator(http, config) is not { } actor)
            return ApiProblem.Denied();
        if (slug is not { Length: > 0 and <= 63 } || !TenantSlug().IsMatch(slug))
            return ApiProblem.Error(422, "invalid_slug", "Die Portaladresse darf aus Kleinbuchstaben, Ziffern und Bindestrichen bestehen.");
        if (body.Action is "provision" or "brand" &&
            !ValidPortalBrand(body.Name, body.Accent))
            return ApiProblem.Error(422, "invalid_brand", "Bitte geben Sie einen Namen und eine gültige Markenfarbe an.");
        if (body.Action is "suspend" or "activate" or "deactivate" && !ValidMultilineText(body.Reason, 500))
            return ApiProblem.Error(422, "missing_reason", "Bitte begründen Sie diese Statusänderung.");

        if (body.Action == "edition" && (body.Edition is not { } edition || !ValidEditionChange(edition)))
            return ApiProblem.Error(422, "invalid_edition", "Bitte prüfen Sie die Edition und die ERP-Zuordnung.");
        if (body.ParentSlug is { } parent && (body.Action != "provision" || !TenantSlug().IsMatch(parent) || parent.Length > 63))
            return ApiProblem.Error(422, "invalid_parent_company", "Bitte prüfen Sie die übergeordnete Portaladresse.");

        if (body.Action == "form" && !ServiceForms.Valid(body.Form))
            return ApiProblem.Error(422, "invalid_service_form", "Bitte prüfen Sie die Felder und Anzeigebedingungen.");
        if (body.Action == "plan" && (body.Plan is null || !PlanScopes.Contains(body.Plan) || body.Plan == "global"))
            return ApiProblem.Error(422, "invalid_plan", "Der gewählte Tarif ist ungültig.");
        if (body.Action == "feature" && (body.Feature is not { Key: { Length: > 0 and <= 64 }, State: "enabled" or "disabled" or "default" } feature ||
            !ElectricalFeatures.IsKnown(feature.Key)))
            return ApiProblem.Error(422, "invalid_feature", "Die gewählte Funktion oder Einstellung ist ungültig.");

        if (body.Action == "features" && (body.Features is not { Length: > 0 } changes || changes.Length > ElectricalFeatures.Registry.Count ||
            changes.Any(change => change is null || !ValidFeatureChange(change)) ||
            changes.Select(change => change.Key).Distinct(StringComparer.Ordinal).Count() != changes.Length))
            return ApiProblem.Error(422, "invalid_features", "Die Funktionsauswahl ist ungültig.");
        if (body.Action == "feature" && body.Features is not null || body.Action == "features" && body.Feature is not null)
            return ApiProblem.Error(422, "invalid_features", "Bitte verwenden Sie eine eindeutige Funktionsaktion.");

        if (body.Action == "scoped_feature" && (body.ScopedFeature is not { } scoped || !ValidScopedFeature(scoped)))
            return ApiProblem.Error(422, "invalid_scoped_feature", "Die Rolle, Person oder Funktion ist ungültig.");

        if (body.Action == "branch" && (body.Branch is not { } branchChange || !ValidBranchChange(branchChange)))
            return ApiProblem.Error(422, "invalid_branch", "Bitte prüfen Sie den Standort.");
        if (body.Action == "branch_assignment" && (body.BranchAssignment is not { } assignment || assignment.Member == Guid.Empty || assignment.Branch == Guid.Empty))
            return ApiProblem.Error(422, "invalid_assignment", "Bitte prüfen Sie die Standortzuordnung.");

        var tag = http.Request.Headers.IfMatch.ToString();
        if (tag.Length == 0)
            return ApiProblem.Error(428, "precondition_required", "Bitte laden Sie den aktuellen Stand des Unternehmens.");
        if (!Guid.TryParseExact(http.Request.Headers["Idempotency-Key"], "D", out var key))
            return ApiProblem.Error(400, "invalid_idempotency_key", "Ein gültiger Idempotenzschlüssel ist erforderlich.");
        await using var db = OpenPlatform(config);
        if (db is null)
            return PlatformUnavailable();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var operation = $"platform:{slug}";
        await Lock(db, operation, ct);
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { body, slug, tag }, Json));
        if (await db.PlatformCommands.FindAsync([actor, operation, key], ct) is { } previous)
            return PlatformResponse(http, previous, fingerprint);

        var tenant = await db.Tenants.SingleOrDefaultAsync(x => x.Slug == slug, ct);
        var creating = body.Action == "provision";
        if (creating && tenant is not null)
            return ApiProblem.Error(409, "slug_taken", "Diese Portaladresse ist bereits belegt.");
        if (!creating && tenant is null)
            return ApiProblem.NotFound();
        if (tag != Tag(tenant?.Revision ?? 0))
            return ApiProblem.Error(412, "stale_revision", "Das Unternehmen wurde inzwischen geändert.");

        if (creating)
        {
            Company owner;
            if (body.ParentSlug is { } parentSlug)
            {
                var parentTenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(x => x.Slug == parentSlug, ct);
                if (parentTenant is null)
                    return ApiProblem.NotFound();
                await LockCompany(db, parentTenant.CompanyId, ct);
                var company = await db.Set<Company>().SingleAsync(x => x.Id == parentTenant.CompanyId, ct);
                if (company.Edition != Editions.Erp || !company.Active)
                    return ApiProblem.Error(409, "parent_not_available", "Das übergeordnete Unternehmen muss aktiv sein und die ERP Edition verwenden.");
                owner = company;
            }
            else
            {
                owner = new(Guid.NewGuid());
            }
            tenant = await ProvisionPortal(db, owner, slug, body.Name!, body.Accent!, ct,
                owner.Edition == Editions.Standalone ? owner.Id : null);
        }
        else
        {
            var next = (tenant!.Lifecycle, body.Action) switch
            {
                ("active", "suspend") => "suspended",
                ("suspended", "activate") => "active",
                ("active" or "suspended", "deactivate") => "deactivated",
                ("active" or "suspended", "brand" or "feature" or "features" or "scoped_feature" or "branch" or "branch_assignment" or "plan" or "form" or "logo_publish" or "logo_remove" or "edition") => tenant.Lifecycle,
                _ => null
            };
            if (next is null)
                return ApiProblem.Error(409, "invalid_company_transition", "Diese Änderung ist im aktuellen Zustand nicht möglich.");
            tenant.Lifecycle = next;
            tenant.Active = next == "active";
            if (body.Action == "brand")
            {
                tenant.Name = body.Name!.Trim();
                tenant.Accent = body.Accent!.ToLowerInvariant();
            }
            if (body.Action == "logo_publish" && await PublishCompanyLogo(db, tenant, body.Logo!, logoScanner!, ct) is { } logoError)
                return logoError;
            if (body.Action == "logo_remove")
                tenant.LogoVersion = null;
            if (body.Action == "edition" && await ConfigureCompanyEdition(db, tenant, body.Edition!, ct) is { } editionError)
                return editionError;
            if (body.Action == "form")
                ServiceForms.Save(tenant, body.Form!);
            if (body.Action == "plan")
                tenant.PlanCode = body.Plan!;
            if (body.Action == "feature")
                SetFeatureOverride(tenant, body.Feature!);
            if (body.Action is "branch" or "branch_assignment" or "scoped_feature")
                await ScopePlatformTenant(db, tenant.Id, ct);
            if (body.Action == "branch" && await ApplyBranchChange(db, tenant, body.Branch!, ct) is { } branchError)
                return branchError;
            if (body.Action == "branch_assignment" && await ApplyBranchAssignment(db, tenant, body.BranchAssignment!, ct) is { } assignmentError)
                return assignmentError;
            if (body.Action == "scoped_feature")
            {
                var change = body.ScopedFeature!;
                if (change.Member is Guid member && change.State == "disabled" && (await FeatureStaff(db, tenant.Id, "", member, ct)).Count != 1)
                    return ApiProblem.Error(422, "invalid_member", "Bitte wählen Sie eine aktive Person dieses Unternehmens.");
                if (change.Branch is Guid branchId && change.State == "disabled" && !await db.Set<Branch>().AnyAsync(b => b.TenantId == tenant.Id && b.Id == branchId && b.Active, ct))
                    return ApiProblem.Error(422, "invalid_branch", "Bitte wählen Sie einen aktiven Standort dieses Unternehmens.");
                if (change.State == "disabled" && tenant.ScopedFeatureDenials.Length >= 3000 && !tenant.ScopedFeatureDenials.Contains(ScopedFeatureKey(change)))
                    return ApiProblem.Error(422, "scope_limit", "Zu viele individuelle Einschränkungen.");
                SetScopedFeature(tenant, change);
            }
            if (body.Action == "features")
                foreach (var change in body.Features!) SetFeatureOverride(tenant, change);
            tenant.Revision++;
        }

        db.PlatformAudit.Add(new(Guid.NewGuid(), tenant!.Id, actor, body.Action,
            body.Action is "suspend" or "activate" or "deactivate" ? body.Reason!.Trim() :
                body.Action == "edition" ? body.Edition!.Edition :
                body.Action == "form" ? body.Form!.Service : body.Action == "plan" ? body.Plan :
                body.Action == "branch" ? $"{body.Branch!.Operation}: {body.Branch.Id} {body.Branch.Name}" :
                body.Action == "branch_assignment" ? $"{body.BranchAssignment!.Member:D} -> {body.BranchAssignment.Branch}" :
                body.Action == "scoped_feature" ? $"{ScopedFeatureKey(body.ScopedFeature!)} = {body.ScopedFeature!.State}" :
                body.Action == "features" ? $"{body.Features!.Length} Funktionen aktualisiert" : body.Feature is { } singleChange && body.Action == "feature" ? $"{singleChange.Key} = {singleChange.State}" : null, DateTimeOffset.UtcNow));
        if (body.Action == "features")
            foreach (var change in body.Features!)
                db.PlatformAudit.Add(new(Guid.NewGuid(), tenant.Id, actor, "feature",
                    $"{change.Key} = {change.State}", DateTimeOffset.UtcNow));
        var command = new PlatformCommand(actor, operation, key, fingerprint,
            JsonSerializer.Serialize(CompanyView(tenant), Json), tenant.Revision, creating ? 201 : 200);
        db.PlatformCommands.Add(command);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return PlatformResponse(http, command, fingerprint);
    }

    private static bool ValidPortalBrand(string? name, string? accent) =>
        ValidMultilineText(name, 120) && !name!.Any(char.IsControl) &&
        accent is { Length: 7 } && accent[0] == '#' && accent.Skip(1).All(Uri.IsHexDigit);

    private static async Task<Tenant> ProvisionPortal(ServiceDb db, Company company, string slug, string name, string accent,
        CancellationToken ct, Guid? id = null)
    {
        var tenant = new Tenant(id ?? Guid.NewGuid(), slug, name.Trim(), accent.ToLowerInvariant(), true)
        {
            Company = company,
            CompanyId = company.Id
        };
        db.Tenants.Add(tenant);
        await db.SaveChangesAsync(ct);
        return tenant;
    }

    private static string? Operator(HttpContext http, IConfiguration config) =>
        IdentitySessions.HasPrivilegedAssurance(http.User, config) &&
        !http.User.HasClaim(IdentitySessions.AssuranceClaim, NativeIdentity.DemoPasswordOnlyAssurance) &&
        (http.User.HasClaim("taskservice_role", "platform_admin") ||
         config["Identity:PlatformAdminSubject"] is { Length: > 0 } subject && http.User.HasClaim("sub", subject))
            ? Actor.Subject(http.User)
            : null;

    private static ServiceDb? OpenPlatform(IConfiguration config) =>
        config.GetConnectionString("Platform") is { Length: > 0 } connection
            ? new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(connection).Options)
            : null;

    private static IResult PlatformUnavailable() =>
        ApiProblem.Error(503, "platform_unavailable", "Die Plattformverwaltung ist vorübergehend nicht verfügbar.");

    private static PlatformCompany CompanyView(Tenant row) =>
        new(row.Slug, row.Name, row.Accent, row.Active, row.Lifecycle, row.Revision, row.PlanCode, row.LogoVersion, row.Company.Edition, row.Company.Active);

    private static IResult PlatformResponse(HttpContext http, PlatformCommand previous, byte[] fingerprint)
    {
        if (!CryptographicOperations.FixedTimeEquals(previous.Fingerprint, fingerprint))
            return ApiProblem.Error(409, "idempotency_conflict", "Dieser Schlüssel wurde bereits für eine andere Anfrage verwendet.");
        http.Response.Headers.ETag = Tag(previous.Revision);
        return Results.Content(previous.Response, "application/json", statusCode: previous.Status);
    }

    [GeneratedRegex("^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex TenantSlug();
}

public sealed record NewCompany(string Slug, string Name, string Accent, string? ParentSlug = null);
public sealed record CompanyCommand(string Action, string? Name, string? Accent, string? Reason,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    FeatureChange? Feature = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Plan = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    FormChange? Form = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    FeatureChange[]? Features = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    ScopedFeatureChange? ScopedFeature = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    BranchChange? Branch = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    BranchAssignmentChange? BranchAssignment = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Logo = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    CompanyEditionChange? Edition = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? ParentSlug = null);
public sealed record PlatformCompany(string Slug, string Name, string Accent, bool Active, string Lifecycle, int Revision, string PlanCode, int? LogoVersion, string Edition, bool CompanyActive);
