using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaskService.Database;
using Xunit;

namespace TaskService.Tests;

public sealed partial class PlatformTests
{
    [Fact]
    public void SyntheticRelayAcceptsOnlyAnApprovedInstallationAndTenantOrigin()
    {
        var company = Guid.NewGuid();
        var tenant = Guid.NewGuid();
        var installation = Guid.NewGuid();
        var route = $"Erp:Relay:Installations:{installation:D}";
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Erp:Relay:Protocol"] = "synthetic-v1",
            [$"Erp:Relay:Companies:{company:D}:Enabled"] = "true",
            ["Erp:Relay:AllowedOrigins:0"] = "https://relay.example.invalid/",
            [$"{route}:Origin"] = "https://relay.example.invalid",
            [$"{route}:Tenants:{tenant:D}:TenantReference"] = "001",
            [$"{route}:Tenants:{tenant:D}:Secret"] = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32)),
        }).Build();
        using var services = new ServiceCollection().AddHttpClient().BuildServiceProvider();
        var relay = new ErpRelay(services.GetRequiredService<IHttpClientFactory>(), settings);
        Assert.NotNull(relay.Bind(company, installation, tenant, "001"));
        Assert.Null(relay.Bind(company, installation, tenant, "002"));
        Assert.Null(relay.Bind(company, Guid.NewGuid(), tenant, "001"));
        Assert.Null(relay.Bind(company, installation, Guid.NewGuid(), "001"));
        Assert.Null(relay.Bind(Guid.NewGuid(), installation, tenant, "001"));
        foreach (var invalid in new[] { "http://relay.example.invalid", "https://relay.example.invalid/path",
            "https://relay.example.invalid:444", "https://relay.example.invalid.evil.invalid",
            "https://staff@relay.example.invalid", "https://relay.example.invalid/?value=endpoint" })
        {
            settings[$"{route}:Origin"] = invalid;
            Assert.Null(relay.Bind(company, installation, tenant, "001"));
        }
        using var handler = PushTransport.CreateHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseProxy);
        Assert.False(handler.UseCookies);
        Assert.False(PushTransport.IsPublic(IPAddress.Loopback));
        Assert.False(PushTransport.IsPublic(IPAddress.IPv6Loopback));
        Assert.False(PushTransport.IsPublic(IPAddress.Parse("169.254.169.254")));
    }

    [Fact]
    public async Task ErpStageTwoRelayAndBrowser()
    {
        var browser = Environment.GetEnvironmentVariable("TASKSERVICE_ERP_STAGE_TWO_BROWSER");
        if (browser is null && Environment.GetEnvironmentVariable("TASKSERVICE_ERP_DEMO_BROWSER") is { } demoBrowser)
            browser = Path.Combine(Path.GetDirectoryName(demoBrowser)!, "erp_stage_two_browser.py");
        if (browser is null) return;

        var (settings, token) = OnboardingFixture();
        settings["Erp:Onboarding:AllowSelfRegistration"] = "true";
        settings["Erp:Relay:Protocol"] = "synthetic-v1";
        using var rsa = RSA.Create(2048);
        var certRequest = new CertificateRequest("CN=TaskService relay fixture", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        certRequest.CertificateExtensions.Add(names.Build());
        using var relayCert = certRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        var scratch = Directory.CreateTempSubdirectory("taskservice-erp-stage-two-");
        var connector = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(browser)!, "../samples/ErpConnector/smoke.mjs"));
        var offline = Path.Combine(scratch.FullName, "erp-offline");
        Process? simulator = null;
        Guid testedTenant = default;
        try
        {
            await lab.RunBrowser(browser, invoice: false, appSettings: settings, nativeSessions: true,
                configureServices: services => services.AddHttpClient(ErpRelay.ClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => PinFixtureCertificate(relayCert.GetCertHashString())),
                prepare: async (services, origin, certificate) =>
                {
                    const string slug = "erp-stage-two";
                    const string foreignSlug = "erp-stage-two-foreign";
                    const string customerNumber = "00042";
                    var configuration = services.GetRequiredService<IConfiguration>();
                    configuration["PublicBaseUrl"] = origin;
                    using var portalCert = X509Certificate2.CreateFromPem(certificate);
                    using var machine = new HttpClient(PinFixtureCertificate(portalCert.GetCertHashString())) { BaseAddress = new Uri(origin) };
                    using var erp = new HttpClient(PinFixtureCertificate(portalCert.GetCertHashString())) { BaseAddress = new Uri(origin) };
                    machine.DefaultRequestHeaders.Authorization = new("Bearer", token);

                    var (company, tenant) = await ConnectExchangeFixture(machine, erp, "stage-two-primary", slug);
                    testedTenant = tenant;
                    var email = "stage-two-owner@taskservice-demo.invalid";
                    var additional = "stage-two-existing@taskservice-demo.invalid";
                    var preview = "stage-two-review@taskservice-demo.invalid";
                    var admin = "stage-two-admin@taskservice-demo.invalid";
                    var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
                    var captureKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                    var batch = new { customers = new[]
                    {
                        new { customerNumber, revision = 1, name = "Muster Servicekunden", active = true,
                            contacts = new[] { Contact("owner", "Mara Muster", email), Contact("existing", "Robin Beispiel", additional),
                                Contact("review", "Lena Beispiel", preview) } }
                    }};
                    Assert.Equal(HttpStatusCode.OK, (await erp.PostAsJsonAsync($"{ErpApi}/tenants/{tenant:D}/customers/sync", batch)).StatusCode);
                    var (_, foreign) = await ConnectExchangeFixture(machine, erp, "stage-two-secondary", foreignSlug);
                    Assert.Equal(HttpStatusCode.OK, (await erp.PostAsJsonAsync($"{ErpApi}/tenants/{foreign:D}/customers/sync", batch)).StatusCode);
                    await lab.OperateNativeAccount(services, new
                    {
                        action = "provision", email = admin, password, role = "admin", tenant = slug, name = "Muster Service Admin",
                        totpSecretHex = Convert.ToHexString(RandomNumberGenerator.GetBytes(20))
                    });
                    await lab.OperateNativeAccount(services, new { action = "provision", email = additional, password, role = "customer" });

                    await using var db = lab.OpenFixtureDatabase();
                    var installation = await db.Set<ErpTenantLink>().AsNoTracking().Where(x => x.TenantId == tenant)
                        .Select(x => x.InstallationId).SingleAsync();
                    var secret = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
                    var isolatedDocument = Guid.NewGuid();
                    var relayFixture = new { offlineFlag = offline, bindings = new[] { new { installation, tenant, tenantReference = "001", secret,
                        documents = new[]
                        {
                            Document(customerNumber, "invoice", "Rechnung 2026-0042", "owner", "primary"),
                            Document(customerNumber, "service-information", "Serviceinformationen zur Anlage", "owner", "primary"),
                            Document(customerNumber, "quote", "Angebot · nicht freigegeben", "owner", "primary"),
                            Document("00999", "invoice", "Fremde Rechnung", "owner", "primary", isolatedDocument),
                            Document(customerNumber, "invoice", "Beleg für Zusatzkontakt", "existing", "contact")
                        } } } };
                    var certPath = Path.Combine(scratch.FullName, "relay.pem");
                    var keyPath = Path.Combine(scratch.FullName, "relay-key.pem");
                    var fixturePath = Path.Combine(scratch.FullName, "relay.json");
                    var caPath = Path.Combine(scratch.FullName, "portal-ca.pem");
                    await File.WriteAllTextAsync(certPath, relayCert.ExportCertificatePem());
                    await File.WriteAllTextAsync(keyPath, rsa.ExportPkcs8PrivateKeyPem());
                    await File.WriteAllTextAsync(fixturePath, JsonSerializer.Serialize(relayFixture));
                    await File.WriteAllTextAsync(caPath, certificate);

                    var relayStart = Connector(connector, "--relay-simulator", new Dictionary<string, string>
                    {
                        ["TASKSERVICE_RELAY_CERT"] = certPath, ["TASKSERVICE_RELAY_KEY"] = keyPath, ["TASKSERVICE_RELAY_FIXTURE"] = fixturePath
                    });
                    simulator = Process.Start(relayStart) ?? throw new InvalidOperationException("Could not start the Relay simulator.");
                    var relayOrigin = await simulator.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
                    Assert.StartsWith("https://127.0.0.1:", relayOrigin!);
                    configuration["Erp:Relay:AllowedOrigins:0"] = relayOrigin;
                    configuration[$"Erp:Relay:Companies:{company:D}:Enabled"] = "true";
                    var binding = $"Erp:Relay:Installations:{installation:D}";
                    configuration[$"{binding}:Origin"] = relayOrigin;
                    configuration[$"{binding}:Tenants:{tenant:D}:TenantReference"] = "001";
                    configuration[$"{binding}:Tenants:{tenant:D}:Secret"] = secret;

                    var relay = services.GetRequiredService<ErpRelay>();
                    var route = relay.Bind(company, installation, tenant, "001")!;
                    using (var probe = await relay.Send(route, new(customerNumber, "owner", "primary"), ["invoice"],
                        isolatedDocument, CancellationToken.None))
                        Assert.Equal(HttpStatusCode.NotFound, probe.StatusCode);
                    Assert.Empty(await relay.List(route, new(customerNumber, "unknown", "primary"), ["invoice"], CancellationToken.None));

                    using var capture = new HttpListener();
                    using var socket = new TcpListener(IPAddress.Loopback, 0);
                    socket.Start();
                    var captureUrl = $"http://127.0.0.1:{((IPEndPoint)socket.LocalEndpoint).Port}/";
                    socket.Stop();
                    capture.Prefixes.Add(captureUrl);
                    capture.Start();
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(80));
                    var serve = ServeDisposableMailbox(capture, services, [email, additional, preview], captureKey, timeout.Token);
                    var inputs = new Dictionary<string, string>
                    {
                        ["NODE_EXTRA_CA_CERTS"] = caPath, ["TASKSERVICE_ERP_BASE_URL"] = origin,
                        ["TASKSERVICE_ERP_CAPTURE_URL"] = captureUrl, ["TASKSERVICE_ERP_CAPTURE_KEY"] = captureKey,
                        ["TASKSERVICE_STAGE_TWO_SLUG"] = slug, ["TASKSERVICE_STAGE_TWO_FOREIGN_SLUG"] = foreignSlug,
                        ["TASKSERVICE_STAGE_TWO_STANDALONE_SLUG"] = "lab", ["TASKSERVICE_STAGE_TWO_OFFLINE"] = offline,
                        ["TASKSERVICE_STAGE_TWO_CUSTOMER"] = email, ["TASKSERVICE_STAGE_TWO_ADMIN"] = admin,
                        ["TASKSERVICE_STAGE_TWO_EXISTING"] = additional, ["TASKSERVICE_STAGE_TWO_PREVIEW"] = preview,
                        ["TASKSERVICE_ERP_CUSTOMER_PASSWORD"] = password
                    };
                    try
                    {
                        using var journey = Process.Start(Connector(connector, "--stage-two", inputs))
                            ?? throw new InvalidOperationException("Could not start the Stage 2 journey.");
                        var result = journey.StandardOutput.ReadToEndAsync(timeout.Token);
                        var errors = journey.StandardError.ReadToEndAsync(timeout.Token);
                        try { await journey.WaitForExitAsync(timeout.Token); }
                        finally { if (!journey.HasExited) journey.Kill(entireProcessTree: true); }
                        Assert.True(journey.ExitCode == 0, await errors);
                        var report = JsonSerializer.Deserialize<JsonElement>(await result);
                        Assert.All(report.EnumerateObject(), item => Assert.Equal("passed", item.Value.GetString()));
                    }
                    finally
                    {
                        await timeout.CancelAsync();
                        try { await serve; } catch (OperationCanceledException) { }
                    }
                    return inputs;
                });
            await using var verified = lab.OpenFixtureDatabase();
            Assert.Equal(2, await verified.Set<ErpCustomerGrant>().CountAsync(grant => grant.TenantId == testedTenant));
            Assert.Equal(2, await verified.Set<ErpSelfRegistration>().CountAsync(r => r.TenantId == testedTenant && r.InvitationId != null));
            Assert.Equal(1, await verified.NativeAccounts.CountAsync(a => a.Email == "stage-two-existing@taskservice-demo.invalid"));
            Assert.Empty(await verified.Set<InvoiceVersion>().Where(row => row.TenantId == testedTenant).ToArrayAsync());
        }
        finally
        {
            if (simulator is not null)
            {
                if (!simulator.HasExited) simulator.Kill(entireProcessTree: true);
                await simulator.WaitForExitAsync();
                simulator.Dispose();
            }
            scratch.Delete(recursive: true);
        }
    }

    private static object Contact(string contactReference, string name, string email) =>
        new { contactReference, revision = 1, name, email, active = true };

    private static object Document(string customerNumber, string category, string title, string reference, string role, Guid? id = null) =>
        new { id = id ?? Guid.NewGuid(), customerNumber, category, title, issuedOn = "2026-12-09", contacts = new[] { new { reference, role } } };

    private static ProcessStartInfo Connector(string connector, string command, Dictionary<string, string> inputs)
    {
        var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(connector);
        start.ArgumentList.Add(command);
        foreach (var (name, value) in inputs) start.Environment[name] = value;
        return start;
    }

    private static SocketsHttpHandler PinFixtureCertificate(string fingerprint) => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == 0 && certificate?.GetCertHashString() == fingerprint
        }
    };
}
