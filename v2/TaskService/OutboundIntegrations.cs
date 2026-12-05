using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using TaskService.Database;

namespace TaskService;

internal static class OutboundIntegrations
{
    internal const string Kind = "webhook_outbound";
    private const string Completion = "request.completed";
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static bool Enabled(IConfiguration configuration) => !NativeIdentity.Demo(configuration) &&
        configuration.GetValue<bool>("Integration:Outbound:Enabled");

    internal static OutboundDestination? Destination(IConfiguration configuration, string connection, string tenant)
    {
        if (!Enabled(configuration) || !Guid.TryParseExact(connection, "D", out _)) return null;
        var target = configuration.GetSection("Integration:Outbound:Destinations:" + connection);
        if (!target.GetValue<bool>("Verified") || target["TenantSlug"] != tenant ||
            !target.GetSection("AllowedEventTypes").GetChildren().Any(entry => entry.Value == Completion) ||
            !Uri.TryCreate(target["Endpoint"], UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttps ||
            endpoint.Port != 443 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 || endpoint.UserInfo.Length != 0 ||
            TenantHostBoundary.NormalizeHostname(endpoint.IdnHost) is null ||
            target["Secret"] is not { Length: >= 38 and <= 94 } secret || !secret.StartsWith("whsec_", StringComparison.Ordinal))
            return null;
        Span<byte> bytes = stackalloc byte[64];
        if (!Convert.TryFromBase64String(secret[6..], bytes, out var length) || length < 24) return null;
        var key = bytes[..length].ToArray();
        CryptographicOperations.ZeroMemory(bytes);
        return new(endpoint, key);
    }

    internal static IDataProtector Protector(IDataProtectionProvider protection) =>
        protection.CreateProtector("taskservice-outbound-event-v1");

    internal static bool HasDestination(IConfiguration configuration, string tenant)
    {
        foreach (var target in configuration.GetSection("Integration:Outbound:Destinations").GetChildren())
        {
            if (Destination(configuration, target.Key, tenant) is not { } valid) continue;
            CryptographicOperations.ZeroMemory(valid.Key);
            return true;
        }
        return false;
    }

    internal static void QueueCompletion(ServiceDb db, Tenant tenant, ServiceRequest request,
        IDataProtectionProvider protection, IConfiguration configuration)
    {
        if (!Enabled(configuration)) return;
        foreach (var target in configuration.GetSection("Integration:Outbound:Destinations").GetChildren())
        {
            if (Destination(configuration, target.Key, tenant.Slug) is not { } destination) continue;
            CryptographicOperations.ZeroMemory(destination.Key);
            var id = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var data = JsonSerializer.SerializeToElement(new { state = request.State }, Json);
            var payload = new ExternalEvent(id, Completion, 1, now, tenant.Slug, request.Id, request.Revision, data);
            var job = new OutboundJob(target.Key, destination.Endpoint.AbsoluteUri, payload);
            db.Outbox.Add(new(tenant.Id, id, Kind, Protector(protection).Protect(JsonSerializer.Serialize(job, Json)), now));
        }
    }
}

internal sealed record OutboundDestination(Uri Endpoint, byte[] Key);
internal sealed record OutboundJob(string Connection, string BoundEndpoint, ExternalEvent Event);
internal enum OutboundOutcome { Sent, Retry, Rejected, Disabled }
internal sealed record OutboundResult(OutboundOutcome Outcome, TimeSpan? RetryAfter = null);

internal sealed class OutboundTransport(IHttpClientFactory clients, IConfiguration configuration)
{
    internal async Task<OutboundResult> Send(OutboundJob job, CancellationToken ct)
    {
        if (OutboundIntegrations.Destination(configuration, job.Connection, job.Event.Tenant) is not { } target)
            return new(OutboundOutcome.Disabled);
        try
        {
            if (target.Endpoint.AbsoluteUri != job.BoundEndpoint) return new(OutboundOutcome.Disabled);
            var body = JsonSerializer.SerializeToUtf8Bytes(job.Event, OutboundIntegrations.Json);
            var stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var eventId = job.Event.Id.ToString("D");
            using var request = new HttpRequestMessage(HttpMethod.Post, target.Endpoint) { Content = new ByteArrayContent(body) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Headers.Add("webhook-id", eventId);
            request.Headers.Add("webhook-timestamp", stamp);
            using var digest = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, target.Key);
            digest.AppendData(Encoding.ASCII.GetBytes($"{eventId}.{stamp}."));
            digest.AppendData(body);
            request.Headers.Add("webhook-signature", "v1," + Convert.ToBase64String(digest.GetHashAndReset()));
            using var http = clients.CreateClient("outbound-integrations");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var code = (int)response.StatusCode;
            if (response.IsSuccessStatusCode) return new(OutboundOutcome.Sent);
            if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || code is >= 500 and <= 599)
            {
                var header = response.Headers.RetryAfter;
                return new(OutboundOutcome.Retry, header?.Delta ?? header?.Date - DateTimeOffset.UtcNow);
            }
            return new(OutboundOutcome.Rejected);
        }
        catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return new(OutboundOutcome.Retry);
        }
        finally { CryptographicOperations.ZeroMemory(target.Key); }
    }
}
