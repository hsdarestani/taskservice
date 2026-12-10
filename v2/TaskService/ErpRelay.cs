using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace TaskService;

// Only the provisional synthetic protocol is implemented. Its credentials are separate from ERP ingress.
internal sealed class ErpRelay(IHttpClientFactory clients, IConfiguration config)
{
    internal const string ClientName = "erp-relay";
    internal const int MaxPdfBytes = 16 * 1024 * 1024;
    internal const int MaxItems = 50;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static bool Enabled(IConfiguration config, Guid company) =>
        config["Erp:Relay:Protocol"] == "synthetic-v1" &&
        config.GetValue<bool>($"Erp:Relay:Companies:{company:D}:Enabled");

    internal Binding? Bind(Guid companyId, Guid installation, Guid tenant, string externalTenant)
    {
        if (!Enabled(config, companyId)) return null;
        var route = config.GetSection($"Erp:Relay:Installations:{installation:D}");
        var tenantConfig = route.GetSection($"Tenants:{tenant:D}");
        if (!TryOrigin(route["Origin"], out var origin) ||
            !config.GetSection("Erp:Relay:AllowedOrigins").GetChildren()
                .Any(item => TryOrigin(item.Value, out var allowed) && origin == allowed) ||
            tenantConfig["TenantReference"] != externalTenant ||
            ErpAuthentication.Decode(tenantConfig["Secret"], 32) is not { } secret)
            return null;
        return new(origin!, installation, tenant, externalTenant, secret);
    }

    private static bool TryOrigin(string? input, out Uri? origin)
    {
        origin = null;
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return false;
        origin = uri;
        return true;
    }

    internal async Task<RelayDocument[]> List(Binding route, RelayCustomer customer, string[] categories, CancellationToken ct)
    {
        using var response = await Send(route, customer, categories, null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return [];
        const int maxMetadataBytes = 65_536;
        if (response.Content.Headers.ContentType?.MediaType != "application/json" ||
            response.Content.Headers.ContentLength is not (>= 2 and <= maxMetadataBytes) ||
            response.Content.Headers.ContentEncoding.Count != 0 || response.Headers.TransferEncoding.Count != 0)
            throw new ErpRelayUnavailable();
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        if (bytes.Length > maxMetadataBytes) throw new ErpRelayUnavailable();
        var documents = JsonSerializer.Deserialize<RelayDocument[]>(bytes, Json);
        if (documents is null || documents.Length > MaxItems ||
            documents.Any(d => d is null || d.Id == Guid.Empty || d.Title is not { Length: > 0 and <= 160 } ||
                d.Title.Any(char.IsControl) || d.IssuedOn == default || !categories.Contains(d.Category)) ||
            documents.Select(d => d.Id).Distinct().Count() != documents.Length)
            throw new ErpRelayUnavailable();
        return documents;
    }

    internal async Task<HttpResponseMessage> Send(Binding route, RelayCustomer customer, string[] categories,
        Guid? document, CancellationToken ct)
    {
        using var client = clients.CreateClient(ClientName);
        for (var attempt = 0; ; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                using var request = Request();
                var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound) return response;
                var retryable = response.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable
                    or HttpStatusCode.GatewayTimeout;
                response.Dispose();
                if (attempt != 0 || !retryable) throw new ErpRelayUnavailable();
            }
            catch (HttpRequestException) when (attempt == 0) { }
            catch (OperationCanceledException) when (attempt == 0 && !ct.IsCancellationRequested) { }
            await Task.Delay(TimeSpan.FromMilliseconds(150), ct);
        }

        HttpRequestMessage Request()
        {
            var operation = document is null ? "list" : "download";
            var endpoint = new Uri(route.Origin, $"/synthetic-relay/v1/installations/{route.Installation:D}/tenants/{route.Tenant:D}/documents/{operation}");
            var message = new HttpRequestMessage(HttpMethod.Post, endpoint);
            var claims = new { audience = ClientName + "-synthetic-v1", route.Installation, route.Tenant,
                tenantReference = route.ExternalTenant, customer.CustomerNumber, customer.ContactReference, customer.Role,
                categories, operation, document, expires = DateTimeOffset.UtcNow.AddSeconds(30).ToUnixTimeSeconds() };
            var payload = WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(claims, Json));
            var proof = HMACSHA256.HashData(route.Secret, Encoding.ASCII.GetBytes(payload));
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", $"{payload}.{WebEncoders.Base64UrlEncode(proof)}");
            message.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
            return message;
        }
    }

    internal sealed class Binding(Uri origin, Guid installation, Guid tenant, string externalTenant, byte[] secret)
    {
        internal Uri Origin { get; } = origin;
        internal Guid Installation { get; } = installation;
        internal Guid Tenant { get; } = tenant;
        internal string ExternalTenant { get; } = externalTenant;
        internal byte[] Secret { get; } = secret;
    }
}

internal sealed record RelayCustomer(string CustomerNumber, string ContactReference, string Role);
internal sealed record RelayDocument(Guid Id, string Category, string Title, DateOnly IssuedOn);
internal sealed class ErpRelayUnavailable : Exception;
