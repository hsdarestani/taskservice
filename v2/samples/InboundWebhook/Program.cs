using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using TaskService.Samples;

if (args is not [var endpoint, var connection, var filename] ||
    !Uri.TryCreate(endpoint, UriKind.Absolute, out var origin) || origin.Scheme != "https" ||
    origin.UserInfo.Length != 0 || origin.AbsolutePath != "/" || origin.Query.Length != 0 || origin.Fragment.Length != 0 ||
    !Guid.TryParseExact(connection, "D", out var connectionId) || connectionId == Guid.Empty)
{
    Console.Error.WriteLine("Usage: InboundWebhook https://authorized-host/ connection-uuid event.json");
    return 2;
}

var secret = Environment.GetEnvironmentVariable("TASKSERVICE_SAMPLE_INBOUND_KEY");
if (secret is null)
{
    Console.Error.WriteLine("Set TASKSERVICE_SAMPLE_INBOUND_KEY from the authorized sandbox secret store.");
    return 2;
}

using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
using var client = new HttpClient(handler) { BaseAddress = origin, Timeout = TimeSpan.FromSeconds(15) };
try
{
    await using var file = File.OpenRead(filename);
    if (file.Length is < 2 or > InboundEventRequest.MaxBytes)
    {
        Console.Error.WriteLine("Event size must be within 128 KiB.");
        return 2;
    }
    var raw = new byte[file.Length];
    await file.ReadExactlyAsync(raw);
    using var request = InboundEventRequest.Create(connectionId, raw, secret, DateTimeOffset.UtcNow);
    using var response = await client.SendAsync(request);
    if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Accepted)
    {
        var acknowledgement = await response.Content.ReadFromJsonAsync<Acknowledgement>();
        if (acknowledgement is { State: "received" or "duplicate" })
        {
            Console.WriteLine($"{acknowledgement.State} {acknowledgement.Id:D}");
            return 0;
        }
    }
    Console.Error.WriteLine($"TaskService returned HTTP {(int)response.StatusCode}.");
    return 1;
}
catch (Exception error) when (error is IOException or HttpRequestException or JsonException or ArgumentException or TaskCanceledException)
{
    Console.Error.WriteLine($"The sample did not complete ({error.GetType().Name}). Retry with the same unchanged event file.");
    return 1;
}

internal sealed record Acknowledgement(Guid Id, string State);
