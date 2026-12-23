using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

internal sealed record ErpVisibility(bool Documents, string[]? Categories, string[]? Roles, bool SelfRegistration)
{
    internal static readonly string[] CategoryOptions = ["invoice", "quote", "report", "service-information"];
    internal static readonly string[] RoleOptions = ["primary", "contact"];
    internal static readonly ErpVisibility Disabled = new(false, [], [], false);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static ErpVisibility Read(string? json)
    {
        if (json is null || JsonSerializer.Deserialize<ErpVisibility>(json, Json) is not { } policy) return Disabled;
        return policy with { Categories = policy.Categories ?? [], Roles = policy.Roles ?? [] };
    }

    internal bool Allows(string role) => Documents && Categories is { Length: > 0 } && Roles?.Contains(role) == true;

    internal bool Valid() => Categories is { } categories && Roles is { } roles &&
        categories.Length <= CategoryOptions.Length && categories.Distinct().Count() == categories.Length &&
        categories.All(CategoryOptions.Contains) && roles.Length <= RoleOptions.Length &&
        roles.Distinct().Count() == roles.Length && roles.All(RoleOptions.Contains) &&
        (!Documents || categories.Length != 0 && roles.Length != 0);
}

public static partial class Endpoints
{
    private static void MapErpStageTwo(RouteGroupBuilder portal)
    {
        var settings = portal.MapGroup("/erp-visibility").WithMetadata(new RequestSizeLimitAttribute(2048));
        settings.MapGet("", ReadErpVisibility);
        settings.MapPost("", SaveErpVisibility);
        var documents = portal.MapGroup("/erp-documents").RequireRateLimiting("erp-documents");
        documents.MapGet("", ListErpDocuments);
        documents.MapGet("/{reference}", ReadErpDocument);
        MapErpSelfRegistration(portal);
    }

    private static async Task<ErpVisibility> ReadVisibility(ServiceDb db, Tenant tenant, CancellationToken ct) =>
        ErpVisibility.Read(await ErpPortals(db, tenant).AsNoTracking().Select(row => row.StageTwoJson).SingleOrDefaultAsync(ct));

    private static bool RegistrationAvailable(IConfiguration config, Tenant tenant) =>
        tenant.Company.Edition == Editions.Erp && ErpOnboarding.Enabled(config) && ErpOnboarding.MailBase(config) is not null &&
        ErpOnboarding.CompanyOption(config, tenant.CompanyId, "AllowSelfRegistration");

    private static async Task<IResult> ReadErpVisibility(ServiceDb db, string slug, HttpContext http, IConfiguration config,
        CancellationToken ct)
    {
        PrivateErpResponse(http);
        if (!http.Request.IsHttps || await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } tenant)
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        if (!CanEditErpPortal(config, tenant, await Actor.Read(db, tenant, http, ct))) return ApiProblem.Denied();
        var row = await ErpPortals(db, tenant).AsNoTracking().Select(x => new { x.Revision, x.StageTwoJson }).SingleOrDefaultAsync(ct);
        http.Response.Headers.ETag = Tag(row?.Revision ?? 0);
        return Results.Ok(new { revision = row?.Revision ?? 0, policy = ErpVisibility.Read(row?.StageTwoJson),
            documentsAllowed = ErpRelay.Enabled(config, tenant.CompanyId), registrationAllowed = RegistrationAvailable(config, tenant),
            additionalContactsAllowed = ErpOnboarding.CompanyOption(config, tenant.CompanyId, "AllowAdditionalContacts") });
    }

    private static Task<IResult> SaveErpVisibility(ServiceDb db, string slug, ErpVisibility policy, HttpContext http,
        IConfiguration config, CancellationToken ct)
    {
        PrivateErpResponse(http);
        if (!http.Request.IsHttps) return Task.FromResult(ApiProblem.NotFound());
        if (!policy.Valid()) return Task.FromResult(ApiProblem.Error(422, "invalid_erp_visibility",
            "Wähle gültige Kategorien und Kundenrollen."));
        return EditErpPortal(db, slug, http, config, ct, (tenant, row) =>
        {
            if (policy.Documents && !ErpRelay.Enabled(config, tenant.CompanyId) ||
                policy.SelfRegistration && !RegistrationAvailable(config, tenant))
                return Task.FromResult<IResult?>(ApiProblem.Denied());
            row.StageTwoJson = JsonSerializer.Serialize(policy, Json);
            return Task.FromResult<IResult?>(null);
        });
    }

    private sealed record DocumentAccess(ErpRelay.Binding? Binding, Guid TenantId, string Subject, RelayCustomer Customer, string[] Categories);
    private sealed record DocumentReference(Guid Tenant, string Subject, RelayCustomer Customer, Guid Document, string Category);

    private static async Task<DocumentAccess?> ResolveDocumentAccess(ServiceDb db, string slug, HttpContext http,
        IConfiguration config, ErpRelay relay, CancellationToken ct)
    {
        if (!http.Request.IsHttps || NativeIdentity.CustomerSubject(http.User) is null ||
            Actor.Subject(http.User) is not { } subject || await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } tenant ||
            !ErpRelay.Enabled(config, tenant.CompanyId)) return null;
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var policy = await ReadVisibility(db, tenant, ct);
        if (!policy.Documents) return null;
        var grants = await (
            from grant in ErpCustomerAccess.ActiveGrants(db, tenant, subject)
            join customer in db.Set<ErpCustomer>().AsNoTracking() on new { grant.TenantId, grant.CustomerId }
                equals new { customer.TenantId, CustomerId = customer.Id }
            join contact in db.Set<ErpContact>().AsNoTracking() on new { grant.TenantId, grant.CustomerId, grant.ContactId }
                equals new { contact.TenantId, contact.CustomerId, ContactId = (Guid?)contact.Id }
            where customer.SourceRevision > 0 && contact.SourceRevision > 0
            select new RelayCustomer(customer.ExternalNumber, contact.ExternalId, grant.IsPrimary ? "primary" : "contact"))
            .Take(2).ToArrayAsync(ct);
        if (grants.Length != 1 || !policy.Allows(grants[0].Role)) return null;
        var mapping = await db.Set<ErpTenantLink>().AsNoTracking()
            .Where(link => link.TenantId == tenant.Id && link.CompanyId == tenant.CompanyId)
            .Select(link => new { link.InstallationId, link.ExternalId }).SingleOrDefaultAsync(ct);
        ErpRelay.Binding? binding = null;
        if (mapping is not null)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT set_config('taskservice.erp_installation', {mapping.InstallationId.ToString("D")}, true)", ct);
            if (await db.Database.SqlQuery<bool>($"""
                SELECT ts.erp_relay_ready({tenant.Id}, {mapping.InstallationId}) AS "Value"
                """).SingleAsync(ct))
                binding = relay.Bind(tenant.CompanyId, mapping.InstallationId, tenant.Id, mapping.ExternalId);
        }
        return new(binding, tenant.Id, subject, grants[0], policy.Categories!);
    }

    private static async Task<IResult> ListErpDocuments(ServiceDb db, string slug, HttpContext http,
        IConfiguration config, ErpRelay relay, IDataProtectionProvider protection, CancellationToken ct)
    {
        PrivateErpResponse(http);
        var access = await ResolveDocumentAccess(db, slug, http, config, relay, ct);
        if (access is null) return ApiProblem.NotFound();
        if (access.Binding is null) return ErpOffline();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(9));
        try
        {
            var documents = await relay.List(access.Binding, access.Customer, access.Categories, budget.Token);
            var protector = DocumentProtector(protection);
            return Results.Ok(new { items = documents.Select(doc => new { doc.Title, doc.Category, doc.IssuedOn,
                reference = protector.Protect(JsonSerializer.Serialize(new DocumentReference(access.TenantId, access.Subject,
                    access.Customer, doc.Id, doc.Category), Json), TimeSpan.FromMinutes(10)) }).ToArray() });
        }
        catch (Exception error) when (RelayFailed(error, ct)) { return ErpOffline(); }
    }

    private static async Task<IResult> ReadErpDocument(ServiceDb db, string slug, string reference, bool? download,
        HttpContext http, IConfiguration config, ErpRelay relay, IDataProtectionProvider protection, CancellationToken ct)
    {
        PrivateErpResponse(http);
        if (reference.Length is < 40 or > 2048) return ApiProblem.NotFound();
        DocumentReference? document;
        try { document = JsonSerializer.Deserialize<DocumentReference>(DocumentProtector(protection).Unprotect(reference), Json); }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException)
        { return ApiProblem.NotFound(); }
        var access = await ResolveDocumentAccess(db, slug, http, config, relay, ct);
        if (access is null || document is null || document.Tenant != access.TenantId || document.Subject != access.Subject ||
            document.Customer != access.Customer || !access.Categories.Contains(document.Category)) return ApiProblem.NotFound();
        if (access.Binding is null) return ErpOffline();

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            using var response = await relay.Send(access.Binding, access.Customer, [document.Category], document.Document, budget.Token);
            if (response.StatusCode == HttpStatusCode.NotFound) return ApiProblem.NotFound();
            if (response.Content.Headers.ContentType?.MediaType != "application/pdf" ||
                response.Content.Headers.ContentLength is not (>= 5 and <= ErpRelay.MaxPdfBytes) ||
                response.Content.Headers.ContentEncoding.Count != 0 || response.Headers.TransferEncoding.Count != 0) return ErpOffline();
            await using var stream = await response.Content.ReadAsStreamAsync(budget.Token);
            var header = new byte[5];
            await stream.ReadExactlyAsync(header, budget.Token);
            if (!header.AsSpan().SequenceEqual("%PDF-"u8)) return ErpOffline();

            http.Response.ContentType = "application/pdf";
            http.Response.ContentLength = response.Content.Headers.ContentLength;
            http.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue(download == true ? "attachment" : "inline")
                { FileName = "erp-document.pdf" }.ToString();
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
            await http.Response.Body.WriteAsync(header, budget.Token);
            await stream.CopyToAsync(http.Response.Body, budget.Token);
            return Results.Empty;
        }
        catch (Exception error) when (RelayFailed(error, ct))
        {
            if (!http.Response.HasStarted)
            {
                http.Response.ContentLength = null;
                http.Response.Headers.Remove("Content-Disposition");
                return ErpOffline();
            }
            http.Abort();
            return Results.Empty;
        }
    }

    private static ITimeLimitedDataProtector DocumentProtector(IDataProtectionProvider protection) =>
        protection.CreateProtector("TaskService.ErpDocuments.Synthetic.v1").ToTimeLimitedDataProtector();

    private static bool RelayFailed(Exception error, CancellationToken request) => !request.IsCancellationRequested &&
        error is ErpRelayUnavailable or HttpRequestException or IOException or JsonException or OperationCanceledException;

    private static IResult ErpOffline() =>
        ApiProblem.Error(503, "erp_unavailable", "Das ERP ist derzeit nicht erreichbar. Versuche es später erneut.");

    private static void PrivateErpResponse(HttpContext http)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        http.Response.Headers.Pragma = "no-cache";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
    }
}
