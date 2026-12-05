using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static void MapDomainClaims(RouteGroupBuilder group)
    {
        group.MapGet("/companies/{slug}/domains", ReadDomainClaims);
        group.MapPost("/companies/{slug}/domains", ChangeDomainClaim)
            .WithMetadata(new RequestSizeLimitAttribute(2048)).RequireRateLimiting("domain-proof");
    }

    private static async Task<IResult> ReadDomainClaims(string slug, string? after, HttpContext http,
        IConfiguration config, CancellationToken ct)
    {
        if (Operator(http, config) is null) return ApiProblem.Denied();
        if (!config.GetValue<bool>("TenantDomains:RegistryEnabled")) return Results.Ok(new { available = false });
        if (after is not null && TenantHostBoundary.NormalizeHostname(after) != after)
            return ApiProblem.Error(422, "invalid_domain", "Prüfen Sie den Domainnamen.");
        await using var db = OpenPlatform(config);
        if (db is null) return PlatformUnavailable();
        if (await db.Tenants.AsNoTracking().SingleOrDefaultAsync(tenant => tenant.Slug == slug, ct) is not { } company)
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(company.Id, ct);
        var records = await db.Set<TenantDomainClaim>().AsNoTracking()
            .Where(item => item.TenantId == company.Id && (after == null || string.Compare(item.Hostname, after) > 0))
            .OrderBy(item => item.Hostname).Take(51).ToListAsync(ct);
        return Results.Ok(new { available = true, items = records.Take(50).Select(DomainView),
            nextCursor = records.Count == 51 ? records[49].Hostname : null });
    }

    private static async Task<IResult> ChangeDomainClaim(string slug, DomainClaimCommand body,
        HttpContext http, IConfiguration config, DomainOwnershipResolver resolver, CancellationToken ct)
    {
        if (Operator(http, config) is not { } actor) return ApiProblem.Denied();
        if (!config.GetValue<bool>("TenantDomains:RegistryEnabled")) return ApiProblem.NotFound();
        if (TenantHostBoundary.NormalizeHostname(body.Hostname) is not { } name || !ClaimableDomain(name, config) ||
            body.Action is not ("reserve" or "renew" or "verify" or "retire"))
            return ApiProblem.Error(422, "invalid_domain", "Prüfen Sie den Domainnamen und die gewählte Aktion.");
        var tag = http.Request.Headers.IfMatch.ToString();
        if (tag.Length == 0)
            return ApiProblem.Error(428, "precondition_required", "Bitte laden Sie den aktuellen Stand der Domain.");
        await using var db = OpenPlatform(config);
        if (db is null) return PlatformUnavailable();
        var tenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(item => item.Slug == slug, ct);
        if (tenant is null) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await Lock(db, $"platform:{slug}", ct);
        await Lock(db, $"domain:{name}", ct);
        var active = await db.Tenants.AnyAsync(item => item.Id == tenant.Id && item.Active, ct);
        if (!active && body.Action != "retire") return ApiProblem.NotFound();
        var claims = db.Set<TenantDomainClaim>();
        var row = await claims.SingleOrDefaultAsync(item => item.TenantId == tenant.Id && item.Hostname == name, ct);
        var created = body.Action == "reserve";
        if (created && row is not null)
            return ApiProblem.Error(409, "domain_unavailable", "Die Domain ist bereits reserviert.");
        if (!created && row is null) return ApiProblem.NotFound();
        if (tag != Tag(row?.Revision ?? 0))
            return ApiProblem.Error(412, "stale_domain_revision", "Die Domain wurde inzwischen geändert.");
        if (row?.RetiredAt is not null) return ApiProblem.NotFound();

        var now = DateTimeOffset.UtcNow;
        string? proof = null;
        if (created)
        {
            row = new(name, tenant.Id);
            claims.Add(row);
        }
        else row!.Revision++;

        if (body.Action is "reserve" or "renew")
        {
            if (row!.VerifiedAt is not null)
                return ApiProblem.Error(409, "domain_already_verified", "Die bestehende DNS-Prüfung kann erneut ausgeführt werden.");
            proof = "taskservice-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
            row.ProofDigest = DomainOwnershipResolver.ProofDigest(proof);
            row.ExpiresAt = now.AddHours(24);
        }
        else if (body.Action == "verify")
        {
            if (row!.VerifiedAt is null && row.ExpiresAt <= now)
                return ApiProblem.Error(409, "domain_proof_expired", "Erstellen Sie einen neuen DNS-Nachweis.");
            var verified = await resolver.Verify(name, row.ProofDigest, config, ct);
            if (verified is null)
                return ApiProblem.Error(503, "domain_resolver_unavailable", "Der freigegebene DNS-Resolver ist nicht verfügbar.");
            if (verified == false)
                return ApiProblem.Error(422, "domain_proof_missing", "Der erwartete DNS-TXT-Eintrag wurde nicht gefunden.");
            row.VerifiedAt = DateTimeOffset.UtcNow;
        }
        else
        {
            row!.VerifiedAt = null;
            row.RetiredAt = now;
        }

        db.PlatformAudit.Add(new(Guid.NewGuid(), tenant.Id, actor, $"domain.{body.Action}", name, now));
        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { return ApiProblem.Error(409, "domain_unavailable", "Die Domain ist bereits reserviert."); }
        http.Response.Headers.ETag = Tag(row!.Revision);
        return Results.Json(new { domain = DomainView(row), txtName = DomainOwnershipResolver.ProofName(name), txtValue = proof },
            statusCode: created ? 201 : 200);
    }

    private static bool ClaimableDomain(string name, IConfiguration config)
    {
        if (DomainOwnershipResolver.ProofName(name).Length > 253) return false;
        var canonical = Uri.TryCreate(config["PublicBaseUrl"], UriKind.Absolute, out var url) ? url.IdnHost : null;
        var platform = TenantHostBoundary.NormalizeHostname(config["TenantDomains:PlatformSuffix"]);
        return !Within(canonical) && !Within(platform);

        bool Within(string? suffix) => suffix is not null && (name == suffix || name.EndsWith('.' + suffix, StringComparison.Ordinal));
    }

    private static object DomainView(TenantDomainClaim item) => new
    { item.Hostname, item.Revision, item.ExpiresAt, item.VerifiedAt, item.RetiredAt };
}

public sealed record DomainClaimCommand(string? Action, string? Hostname);

internal sealed class DomainOwnershipResolver(IHttpClientFactory clients)
{
    internal static string ProofName(string hostname) => "_taskservice-verification." + hostname;
    internal static byte[] ProofDigest(string value) => SHA256.HashData(Encoding.ASCII.GetBytes(value));

    internal async Task<bool?> Verify(string hostname, byte[] digest, IConfiguration config, CancellationToken ct)
    {
        if (!Uri.TryCreate(config["TenantDomains:OwnershipResolver"], UriKind.Absolute, out var resolver) ||
            resolver.Scheme != Uri.UriSchemeHttps || resolver.Port != 443 || resolver.UserInfo.Length != 0 ||
            resolver.Query.Length != 0 || resolver.Fragment.Length != 0 || TenantHostBoundary.NormalizeHostname(resolver.IdnHost) is null)
            return null;
        var query = ProofName(hostname);
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new UriBuilder(resolver) { Query = "name=" + Uri.EscapeDataString(query) + "&type=TXT" }.Uri);
        request.Headers.Accept.ParseAdd("application/dns-json");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var http = clients.CreateClient("domain-ownership");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is > 16384) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var bytes = new byte[16385];
            var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, timeout.Token);
            if (length == bytes.Length) return null;
            using var json = JsonDocument.Parse(bytes.AsMemory(0, length), new JsonDocumentOptions { MaxDepth = 8 });
            var root = json.RootElement;
            if (!root.TryGetProperty("Status", out var status) || !status.TryGetInt32(out var code)) return null;
            if (code == 3) return false;
            if (code != 0 || root.TryGetProperty("TC", out var truncated) && truncated.ValueKind == JsonValueKind.True) return null;
            if (!root.TryGetProperty("Answer", out var answers)) return false;
            return answers.EnumerateArray().Any(answer =>
                answer.TryGetProperty("name", out var owner) && owner.GetString()?.TrimEnd('.').Equals(query, StringComparison.OrdinalIgnoreCase) == true &&
                answer.TryGetProperty("type", out var type) && type.TryGetInt32(out var typeCode) && typeCode == 16 &&
                answer.TryGetProperty("data", out var data) && data.GetString() is { Length: 62 } txt &&
                txt.StartsWith("\"taskservice-", StringComparison.Ordinal) && txt.EndsWith('"') &&
                CryptographicOperations.FixedTimeEquals(ProofDigest(txt[1..^1]), digest));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or HttpRequestException or IOException ||
            error is OperationCanceledException && !ct.IsCancellationRequested)
        { return null; }
    }
}
