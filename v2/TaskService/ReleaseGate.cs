using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net.Mail;
using System.Net.Sockets;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaskService.Database;

namespace TaskService;

public sealed class ReleaseGate
{
    internal const string MeterName = "TaskService.Operations";
    private readonly ILogger<ReleaseGate> logger;
    private readonly Counter<long> checks;
    private readonly Histogram<double> duration;

    public ReleaseGate(IMeterFactory meters, ILogger<ReleaseGate> logger)
    {
        this.logger = logger;
        var meter = meters.Create(MeterName);
        checks = meter.CreateCounter<long>("taskservice.readiness.checks", "{check}");
        duration = meter.CreateHistogram<double>("taskservice.readiness.duration", "s");
    }

    private static DateTimeOffset lastFailure;

    public static string? PrivacyNotice(IConfiguration config) => HttpsUrl(config["Privacy:NoticeUrl"])?.AbsoluteUri;

    public static bool HasSettings(IConfiguration config) =>
        PrivacyNotice(config) is not null &&
        HttpsUrl(config["PublicBaseUrl"]) is { AbsolutePath: "/", Query.Length: 0, Fragment.Length: 0 } &&
        (NativeIdentity.Enabled(config) ? NativeIdentity.Demo(config) &&
            !string.IsNullOrWhiteSpace(config["DataProtection:KeyDirectory"]) && ProxyTrust.Options(config) is not null
            : HttpsUrl(config["Identity:Authority"]) is not null) &&
        IdentitySessions.HasPrivilegedSettings(config) &&
        !string.IsNullOrWhiteSpace(config.GetConnectionString("Platform")) &&
        config["Routing:DefaultTenantSlug"] is { Length: > 0 and <= 63 } &&
        (NativeIdentity.Enabled(config) && NativeIdentity.Demo(config) && NativeIdentity.MailHeld(config) ||
         !string.IsNullOrWhiteSpace(config["Mail:Host"]) && MailAddress.TryCreate(config["Mail:From"], out _)) &&
        !string.IsNullOrWhiteSpace(config["ClamAv:Host"]);

    private static Uri? HttpsUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.UserInfo.Length == 0 ? uri : null;

    public async Task<string?> Check(ServiceDb db, IConfiguration config, IOptionsMonitor<OpenIdConnectOptions> oidc,
        CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var blockedAt = await FindBlocker(db, config, oidc, ct);
        var tags = new TagList { { "outcome", blockedAt is null ? "ready" : "blocked" }, { "stage", blockedAt ?? "complete" } };
        checks.Add(1, tags);
        duration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, tags);
        return blockedAt;
    }

    private async Task<string?> FindBlocker(ServiceDb db, IConfiguration config,
        IOptionsMonitor<OpenIdConnectOptions> oidc, CancellationToken ct)
    {
        if (!HasSettings(config))
            return Unavailable("configuration", "Missing");
        var phase = "tenant";

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var token = deadline.Token;
            var slug = config["Routing:DefaultTenantSlug"];
            if (!await db.Tenants.AnyAsync(t => t.Active && t.Slug == slug, token))
                return Unavailable(phase, "Missing");

            phase = "identity";
            if (NativeIdentity.Enabled(config))
            {
                if (!await db.NativeAccounts.AnyAsync(a => a.Workforce && a.PlatformAdmin && a.TotpCipher != null, token))
                    return Unavailable(phase, "Missing");
            }
            else
            {
                var identities = await oidc.Get(OpenIdConnectDefaults.AuthenticationScheme).ConfigurationManager!
                    .GetConfigurationAsync(token).WaitAsync(token);
                if (HttpsUrl(identities.AuthorizationEndpoint) is null || HttpsUrl(identities.TokenEndpoint) is null ||
                    identities.SigningKeys.Count == 0)
                    return Unavailable(phase, "InvalidMetadata");
            }

            phase = "scanner";
            using var scanner = new TcpClient();
            await scanner.ConnectAsync(config["ClamAv:Host"]!, config.GetValue("ClamAv:Port", 3310), token);
            await using var stream = scanner.GetStream();
            await stream.WriteAsync("zPING\0"u8.ToArray(), token);
            var reply = new byte[5];
            await stream.ReadExactlyAsync(reply, token);
            if (!reply.AsSpan().SequenceEqual("PONG\0"u8))
                return Unavailable(phase, "InvalidReply");
            phase = "scanner-signatures";
            await ClamAvScanner.RequireCurrentSignatures(config, token);
            return null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is not OutOfMemoryException)
        {
            return Unavailable(phase, ex.GetType().Name);
        }
    }

    private static readonly object FailureLogLock = new();

    private string Unavailable(string phase, string kind)
    {
        lock (FailureLogLock)
        {
            var now = DateTimeOffset.UtcNow;
            if (now - lastFailure >= TimeSpan.FromSeconds(30))
            {
                lastFailure = now;
                logger.LogWarning("TaskService readiness blocked at {Phase} ({ReasonType})", phase, kind);
            }
        }
        return phase;
    }
}
