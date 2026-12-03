using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TaskService.Samples;

public static class InboundEventRequest
{
    public const int MaxBytes = 131_072;

    public static HttpRequestMessage Create(Guid connectionId, byte[] rawJson, string secret, DateTimeOffset now)
    {
        if (connectionId == Guid.Empty || rawJson.Length is < 2 or > MaxBytes)
            throw new ArgumentException("An authorized connection ID and bounded JSON event are required.");
        using var body = JsonDocument.Parse(rawJson, new JsonDocumentOptions { MaxDepth = 18 });
        if (body.RootElement.ValueKind != JsonValueKind.Object || !body.RootElement.TryGetProperty("id", out var property) ||
            property.ValueKind != JsonValueKind.String || !Guid.TryParseExact(property.GetString(), "D", out var eventId) ||
            eventId == Guid.Empty)
            throw new ArgumentException("The event requires a stable canonical UUID.");
        Span<byte> key = stackalloc byte[64];
        if (!secret.StartsWith("whsec_", StringComparison.Ordinal) || secret.Length > 94 ||
            !Convert.TryFromBase64Chars(secret.AsSpan(6), key, out var decoded) || decoded < 24)
            throw new ArgumentException("The connection key is malformed.");

        var id = eventId.ToString("D");
        var timestamp = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var prefix = Encoding.ASCII.GetBytes(id + "." + timestamp + ".");
        var signed = new byte[prefix.Length + rawJson.Length];
        prefix.CopyTo(signed, 0);
        rawJson.CopyTo(signed, prefix.Length);
        var signature = HMACSHA256.HashData(key[..decoded], signed);
        CryptographicOperations.ZeroMemory(key);

        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/inbound/{connectionId:D}")
        {
            Content = new ByteArrayContent(rawJson)
        };
        request.Headers.Add("webhook-id", id);
        request.Headers.Add("webhook-timestamp", timestamp);
        request.Headers.Add("webhook-signature", "v1," + Convert.ToBase64String(signature));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return request;
    }
}
