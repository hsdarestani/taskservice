using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public sealed record PortalTopic(string? Id, string Label, string? English, bool Active);
public sealed record PortalAppearance(string? Name, string? Accent, string? Heading, string? Introduction,
    string? EnglishHeading, string? EnglishIntroduction, PortalTopic[]? Topics);

public static partial class Endpoints
{
    private static void MapErpPortal(RouteGroupBuilder group)
    {
        group.MapGet("/erp-portal", LookUpErpPortal);
        group.MapPost("/erp-portal", SaveErpPortal).WithMetadata(new RequestSizeLimitAttribute(24000));
        group.MapPost("/erp-portal/logo", SaveErpPortalLogo)
            .WithMetadata(new RequestSizeLimitAttribute(176000)).RequireRateLimiting("logo-upload");
        group.MapGet("/brand/erp-logo/{id:guid}", DownloadErpPortalLogo);
    }

    private static IQueryable<ErpPortalRow> ErpPortals(ServiceDb db, Tenant tenant) =>
        db.Set<ErpPortalRow>().Where(row => row.TenantId == tenant.Id);

    private static async Task<PortalAppearance?> ReadPortalAppearance(ServiceDb db, Tenant tenant, CancellationToken ct) =>
        tenant.Company.Edition != Editions.Erp ? null : DecodePortal(await ErpPortals(db, tenant).AsNoTracking()
            .Select(row => row.AppearanceJson).SingleOrDefaultAsync(ct));

    private static PortalAppearance? DecodePortal(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<PortalAppearance>(json, Json);

    private static IEnumerable<ElectricalService> PortalServices(FeaturePolicy policy, PortalAppearance? appearance)
    {
        if (appearance?.Topics is not { } topics)
            return ElectricalFeatures.Services.Where(policy.Offered);
        return topics.Where(topic => topic.Active && policy.IntakeEnabled)
            .Select(topic => (Topic: topic, Standard: ElectricalFeatures.Services.FirstOrDefault(service => service.Id == topic.Id)))
            .Where(item => item.Standard is null || policy.Offered(item.Standard))
            .Select(item => new ElectricalService(item.Topic.Id!, item.Topic.Label, item.Topic.English ?? item.Topic.Label,
                item.Standard?.SearchTerms ?? "", true));
    }

    private static string? PortalCategoryLabel(PortalAppearance? appearance, string? id) =>
        appearance?.Topics?.FirstOrDefault(topic => topic.Id == id)?.Label ?? ElectricalFeatures.CategoryLabel(id);

    private static bool CanEditErpPortal(IConfiguration config, Tenant tenant, Actor actor) =>
        tenant.Company.Edition == Editions.Erp && actor.Membership?.Role == "admin" && actor.BranchId is null &&
        (config.GetValue<bool?>($"Erp:Companies:{tenant.CompanyId:D}:AllowPortalEditing")
            ?? config.GetValue("Erp:Portal:AllowEditing", true));

    private static async Task<IResult> LookUpErpPortal(ServiceDb db, string slug, HttpContext http, IConfiguration config,
        CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        if (!CanEditErpPortal(config, tenant, await Actor.Read(db, tenant, http, ct))) return ApiProblem.Denied();
        var row = await ErpPortals(db, tenant).AsNoTracking()
            .Select(row => new { row.Revision, row.AppearanceJson, row.LogoId, row.HideDefaultLogo }).SingleOrDefaultAsync(ct);
        var appearance = DecodePortal(row?.AppearanceJson);
        var policy = await ElectricalFeatures.LoadPolicy(db, tenant, ct);
        var topics = appearance?.Topics ?? ElectricalFeatures.Services.Where(policy.Offered)
            .Select(service => new PortalTopic(service.Id, service.Label, service.English, true)).ToArray();
        http.Response.Headers.ETag = Tag(row?.Revision ?? 0);
        return Results.Ok(new { revision = row?.Revision ?? 0, tenant.Name, tenant.Accent,
            logoVersion = row?.HideDefaultLogo == true ? null : tenant.LogoVersion, row?.LogoId,
            appearance = new PortalAppearance(appearance?.Name, appearance?.Accent, appearance?.Heading, appearance?.Introduction,
                appearance?.EnglishHeading, appearance?.EnglishIntroduction, topics) });
    }

    private static Task<IResult> SaveErpPortal(ServiceDb db, string slug, PortalAppearance appearance, HttpContext http,
        IConfiguration config, CancellationToken ct) => EditErpPortal(db, slug, http, config, ct, (_, row) =>
    {
        var existing = DecodePortal(row.AppearanceJson)?.Topics ?? [];
        if (appearance.Topics is not { Length: <= 32 } topics ||
            !OptionalPortalText(appearance.Name, 120) || !OptionalPortalText(appearance.Heading, 120) ||
            !OptionalPortalText(appearance.EnglishHeading, 120) || !OptionalPortalText(appearance.Introduction, 400, multiline: true) ||
            !OptionalPortalText(appearance.EnglishIntroduction, 400, multiline: true) ||
            appearance.Accent is { } accent && (accent.Length != 7 || accent[0] != '#' || !accent.Skip(1).All(char.IsAsciiHexDigit)) ||
            topics.Any(topic => topic is null || !Valid(topic.Label, 80) || !OptionalPortalText(topic.Label, 80) ||
                !OptionalPortalText(topic.English, 80) || topic.Id is not null &&
                !existing.Any(saved => saved.Id == topic.Id) && !ElectricalFeatures.Services.Any(service => service.Id == topic.Id)) ||
            topics.Where(topic => topic.Id is not null).GroupBy(topic => topic.Id).Any(group => group.Count() > 1))
            return Task.FromResult<IResult?>(InvalidErpPortal());
        var savedTopics = topics.Select(topic => new PortalTopic(topic.Id ?? $"custom-{RandomNumberGenerator.GetHexString(16, lowercase: true)}",
            topic.Label.Trim(), PortalText(topic.English), topic.Active))
            .Concat(existing.Where(saved => topics.All(topic => topic.Id != saved.Id)).Select(saved => saved with { Active = false }))
            .ToArray();
        if (savedTopics.Length > 32) return Task.FromResult<IResult?>(InvalidErpPortal());
        row.AppearanceJson = JsonSerializer.Serialize(new PortalAppearance(PortalText(appearance.Name), appearance.Accent?.ToLowerInvariant(),
            PortalText(appearance.Heading), PortalText(appearance.Introduction), PortalText(appearance.EnglishHeading),
            PortalText(appearance.EnglishIntroduction), savedTopics), Json);
        return Task.FromResult<IResult?>(null);
    });

    private static Task<IResult> SaveErpPortalLogo(ServiceDb db, string slug, LogoCommand command, HttpContext http,
        IConfiguration config, InvoiceScanner scanner, CancellationToken ct) => EditErpPortal(db, slug, http, config, ct, async (_, row) =>
    {
        if (command is { Action: "publish", Content: not null })
        {
            var (content, error) = await CheckCompanyLogo(command.Content, scanner, ct);
            if (error is not null) return error;
            row.LogoId = Guid.NewGuid();
            row.Logo = content!;
            row.LogoChecksum = SHA256.HashData(content!);
            row.HideDefaultLogo = false;
        }
        else if (command is { Action: "remove", Content: null })
        {
            row.LogoId = null;
            row.Logo = null;
            row.LogoChecksum = null;
            row.HideDefaultLogo = true;
        }
        else return InvalidErpPortal();
        return null;
    });

    private static async Task<IResult> EditErpPortal(ServiceDb db, string slug, HttpContext http, IConfiguration config,
        CancellationToken ct, Func<Tenant, ErpPortalRow, Task<IResult?>> apply)
    {
        if (await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await Lock(db, $"platform:{slug}", ct);
        await LockCompanyForOperation(db, tenant.CompanyId, ct);
        if (await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } live) return ApiProblem.NotFound();
        var actor = await Actor.Read(db, live, http, ct);
        if (!CanEditErpPortal(config, live, actor)) return ApiProblem.Denied();

        var row = await ErpPortals(db, live).SingleOrDefaultAsync(ct);
        if (http.Request.Headers.IfMatch.ToString() != Tag(row?.Revision ?? 0))
            return ApiProblem.Error(412, "stale_revision", "Das Portal wurde inzwischen geändert. Lade die Einstellungen neu.");
        if (row is null)
        {
            row = new(live.Id);
            db.Add(row);
        }
        if (await apply(live, row) is { } error) return error;
        row.Revision++;
        db.Audit.Add(new(live.Id, Guid.NewGuid(), actor.Key, "erp.portal.updated", live.Id, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        http.Response.Headers.ETag = Tag(row.Revision);
        return Results.NoContent();
    }

    private static async Task<IResult> DownloadErpPortalLogo(ServiceDb db, string slug, Guid id, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var image = await ErpPortals(db, tenant).AsNoTracking().Where(row => row.LogoId == id)
            .Select(row => new { row.Logo, row.LogoChecksum }).SingleOrDefaultAsync(ct);
        return image?.Logo is { } logo && image.LogoChecksum is { } checksum &&
            CryptographicOperations.FixedTimeEquals(checksum, SHA256.HashData(logo))
            ? Results.File(logo, "image/png") : ApiProblem.NotFound();
    }

    private static bool OptionalPortalText(string? value, int limit, bool multiline = false) =>
        value is null || value.Length <= limit && !value.Any(c => char.IsControl(c) && !(multiline && c is '\n' or '\r'));

    private static string? PortalText(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IResult InvalidErpPortal() =>
        ApiProblem.Error(422, "invalid_erp_portal", "Prüfe die Portaltexte, die Farbe und die Anfragekategorien.");
}
