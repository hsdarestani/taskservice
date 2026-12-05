using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

internal sealed partial class TenantHostBoundary(Uri canonical, IReadOnlyDictionary<string, string> aliases,
    bool requireClaim, string? platformSuffix)
{
    internal static readonly object CanonicalTenantUrl = new();

    [GeneratedRegex("^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex TenantSlug();

    internal static TenantHostBoundary? FromConfiguration(IConfiguration configuration)
    {
        if (!configuration.GetValue<bool>("TenantDomains:EnforceHostBindings")) return null;
        if (!Uri.TryCreate(configuration["PublicBaseUrl"], UriKind.Absolute, out var canonical) ||
            canonical.Scheme != Uri.UriSchemeHttps || canonical.AbsolutePath != "/" || canonical.UserInfo.Length != 0 ||
            canonical.Query.Length != 0 || canonical.Fragment.Length != 0)
            throw new InvalidOperationException("Tenant host bindings require a canonical HTTPS origin.");

        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        var platformSuffix = NormalizeHostname(configuration["TenantDomains:PlatformSuffix"]);
        if (configuration["TenantDomains:PlatformSuffix"] is not null && platformSuffix is null)
            throw new InvalidOperationException("The platform DNS suffix must be a DNS hostname.");
        foreach (var binding in configuration.GetSection("TenantDomains:VerifiedAliases").GetChildren())
        {
            var hostname = NormalizeHostname(binding["Host"]);
            if (hostname is null || hostname == canonical.IdnHost ||
                binding["TenantSlug"] is not { Length: > 0 and <= 63 } slug || !TenantSlug().IsMatch(slug) ||
                hostname.EndsWith('.' + canonical.IdnHost, StringComparison.Ordinal) &&
                  (hostname != $"{slug}.{canonical.IdnHost}" || slug is "admin" or "api" or "platform" or "www") ||
                platformSuffix is not null && (hostname == platformSuffix || hostname.EndsWith('.' + platformSuffix, StringComparison.Ordinal) &&
                  (hostname != $"{slug}.{platformSuffix}" || slug is "admin" or "api" or "platform" or "www")) ||
                !aliases.TryAdd(hostname, slug))
                throw new InvalidOperationException("Each verified alias requires a unique DNS hostname and one company slug.");
        }
        return new(canonical, aliases, configuration.GetValue<bool>("TenantDomains:RegistryEnabled"), platformSuffix);
    }

    internal static string? NormalizeHostname(string? value)
    {
        if (value is not { Length: > 0 and <= 253 } || value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) ||
            value.EndsWith('.')) return null;
        string ascii;
        try { ascii = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(value).ToLowerInvariant(); }
        catch (ArgumentException) { return null; }
        var parts = ascii.Split('.');
        if (ascii.Length > 253 || parts.Length < 2 || parts[^1].All(char.IsAsciiDigit) || IPAddress.TryParse(ascii, out _))
            return null;
        return parts.All(label => label is { Length: > 0 and <= 63 } && label[0] != '-' && label[^1] != '-' &&
            label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) ? ascii : null;
    }

    internal async Task Invoke(HttpContext http, RequestDelegate next)
    {
        var request = http.Request;
        var hostname = request.Host.Host;
        var port = request.Host.Port ?? (request.IsHttps ? 443 : 80);
        if (request.IsHttps && hostname.Equals(canonical.IdnHost, StringComparison.OrdinalIgnoreCase) && port == canonical.Port ||
            LocalHealthProbe(http, hostname))
        {
            await next(http);
            return;
        }

        http.Response.Headers.CacheControl = "no-store";
        if (!request.IsHttps || port != 443 || NormalizeHostname(hostname) is not { } normalized ||
            !aliases.TryGetValue(normalized, out var slug) || !(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)))
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var home = $"/unternehmen/{slug}";
        var api = $"/api/v1/tenants/{slug}";
        var path = request.Path;
        var tenantEntry = path == "/" || path == home || path == home + "/";
        var tenantAccount = path == home + "/konto" || path.StartsWithSegments(home + "/anfragen");
        var publicTenantApi = path == api || path == api + "/catalog" || path == api + "/manifest.webmanifest" ||
            path.StartsWithSegments(api + "/brand/logo");
        var publicAsset = path == "/sw.js" || path.StartsWithSegments("/assets") ||
            path.StartsWithSegments("/services") || path.StartsWithSegments("/icons");
        var customerLogin = path == "/api/v1/login";
        if (!(tenantEntry || tenantAccount || publicTenantApi || publicAsset || customerLogin || path == "/api/v1/session") ||
            !await AliasAvailable(http, normalized, slug))
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (path == "/") { http.Response.Redirect(home); return; }
        if (tenantAccount || customerLogin)
        {
            http.Response.Redirect(new Uri(canonical, home + "/konto").AbsoluteUri);
            return;
        }

        // The approved alias serves only public information. Authenticate on the existing canonical origin.
        request.Headers.Remove("Cookie");
        request.Headers.Remove("Authorization");
        request.Headers.Remove(IdentitySessions.ScopeHeader);
        http.Items[CanonicalTenantUrl] = new Uri(canonical, home).AbsoluteUri;
        await next(http);
    }

    private async Task<bool> AliasAvailable(HttpContext http, string hostname, string slug)
    {
        var db = http.RequestServices.GetRequiredService<ServiceDb>();
        var ct = http.RequestAborted;
        var tenant = await Endpoints.FindTenant(db, slug, ct);
        if (tenant is null) return false;
        if (!requireClaim || platformSuffix is not null && hostname == $"{slug}.{platformSuffix}") return true;
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var oldest = DateTimeOffset.UtcNow.AddDays(-7);
        return await db.Set<TenantDomainClaim>().AnyAsync(claim => claim.TenantId == tenant.Id && claim.Hostname == hostname &&
            claim.RetiredAt == null && claim.VerifiedAt >= oldest, ct);
    }

    private static bool LocalHealthProbe(HttpContext http, string hostname) =>
        http.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote) &&
        hostname is "localhost" or "127.0.0.1" or "[::1]" &&
        (http.Request.Path == "/health/live" || http.Request.Path == "/health/ready") && HttpMethods.IsGet(http.Request.Method);
}
