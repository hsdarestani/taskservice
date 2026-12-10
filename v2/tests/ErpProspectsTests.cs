using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaskService.Database;
using Xunit;

namespace TaskService.Tests;

public sealed partial class PlatformTests
{
    [Fact]
    public async Task ErpProspectIntakeConversionAndRetention()
    {
        var browser = Environment.GetEnvironmentVariable("TASKSERVICE_ERP_PROSPECTS_BROWSER");
        if (browser is null && Environment.GetEnvironmentVariable("TASKSERVICE_ERP_DEMO_BROWSER") is { } demoBrowser)
            browser = Path.Combine(Path.GetDirectoryName(demoBrowser)!, "erp_prospects_browser.py");
        if (browser is null) return;

        var (settings, token) = OnboardingFixture();
        settings["Erp:Relay:Protocol"] = "synthetic-v1";
        var scratch = Directory.CreateTempSubdirectory("taskservice-erp-prospects-");
        try
        {
            await lab.RunBrowser(browser, invoice: false, appSettings: settings, nativeSessions: true,
                prepare: async (services, origin, certificate) =>
                {
                    const string slug = "erp-prospects";
                    const string foreignSlug = "erp-prospects-foreign";
                    const string email = "prospect-owner@taskservice-demo.invalid";
                    const string known = "prospect-known@taskservice-demo.invalid";
                    const string expired = "prospect-expired@taskservice-demo.invalid";
                    const string admin = "prospect-admin@taskservice-demo.invalid";
                    var configuration = services.GetRequiredService<IConfiguration>();
                    configuration["PublicBaseUrl"] = origin;
                    using var cert = X509Certificate2.CreateFromPem(certificate);
                    using var machine = new HttpClient(PinFixtureCertificate(cert.GetCertHashString())) { BaseAddress = new Uri(origin) };
                    using var erp = new HttpClient(PinFixtureCertificate(cert.GetCertHashString())) { BaseAddress = new Uri(origin) };
                    using var foreignErp = new HttpClient(PinFixtureCertificate(cert.GetCertHashString())) { BaseAddress = new Uri(origin) };
                    machine.DefaultRequestHeaders.Authorization = new("Bearer", token);
                    var (company, tenant) = await ConnectExchangeFixture(machine, erp, "prospect-company", slug);
                    var (_, foreign) = await ConnectExchangeFixture(machine, foreignErp, "prospect-foreign-company", foreignSlug);
                    configuration[$"Erp:Relay:Companies:{company:D}:Enabled"] = "true";

                    var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
                    var captureKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                    await lab.OperateNativeAccount(services, new
                    {
                        action = "provision", email = admin, password, role = "admin", tenant = slug, name = "Muster Service Admin",
                        totpSecretHex = Convert.ToHexString(RandomNumberGenerator.GetBytes(20))
                    });
                    await lab.OperateNativeAccount(services, new { action = "provision", email = known, password, role = "customer" });
                    await using var db = lab.OpenFixtureDatabase();
                    var knownAccountId = await db.NativeAccounts.Where(a => a.Email == known).Select(a => a.Id).SingleAsync();
                    using var capture = new HttpListener();
                    using var socket = new TcpListener(IPAddress.Loopback, 0);
                    socket.Start();
                    var captureUrl = $"http://127.0.0.1:{((IPEndPoint)socket.LocalEndpoint).Port}/";
                    socket.Stop();
                    capture.Prefixes.Add(captureUrl);
                    capture.Start();
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(80));
                    var serving = ServeDisposableMailbox(capture, services, [email, known, expired], captureKey, timeout.Token);
                    var caPath = Path.Combine(scratch.FullName, "portal-ca.pem");
                    await File.WriteAllTextAsync(caPath, certificate);
                    var input = new Dictionary<string, string>
                    {
                        ["NODE_EXTRA_CA_CERTS"] = caPath, ["TASKSERVICE_ERP_BASE_URL"] = origin,
                        ["TASKSERVICE_ERP_CAPTURE_URL"] = captureUrl, ["TASKSERVICE_ERP_CAPTURE_KEY"] = captureKey,
                        ["TASKSERVICE_PROSPECT_SLUG"] = slug, ["TASKSERVICE_PROSPECT_FOREIGN_SLUG"] = foreignSlug,
                        ["TASKSERVICE_PROSPECT_TENANT"] = tenant.ToString("D"), ["TASKSERVICE_PROSPECT_FOREIGN_TENANT"] = foreign.ToString("D"),
                        ["TASKSERVICE_PROSPECT_TOKEN"] = erp.DefaultRequestHeaders.Authorization!.Parameter!,
                        ["TASKSERVICE_PROSPECT_FOREIGN_TOKEN"] = foreignErp.DefaultRequestHeaders.Authorization!.Parameter!,
                        ["TASKSERVICE_PROSPECT_EMAIL"] = email, ["TASKSERVICE_PROSPECT_KNOWN"] = known,
                        ["TASKSERVICE_PROSPECT_EXPIRED"] = expired, ["TASKSERVICE_PROSPECT_ADMIN"] = admin,
                        ["TASKSERVICE_ERP_CUSTOMER_PASSWORD"] = password,
                        ["TASKSERVICE_PROSPECT_PHOTO"] = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(browser)!, "../web/public/services/electric.webp"))
                    };
                    JsonElement result;
                    try
                    {
                        var connector = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(browser)!, "../samples/ErpConnector/smoke.mjs"));
                        using var journey = Process.Start(Connector(connector, "--prospects", input))
                            ?? throw new InvalidOperationException("Could not start the synthetic prospect connector.");
                        var output = journey.StandardOutput.ReadToEndAsync(timeout.Token);
                        var errors = journey.StandardError.ReadToEndAsync(timeout.Token);
                        try { await journey.WaitForExitAsync(timeout.Token); }
                        finally { if (!journey.HasExited) journey.Kill(entireProcessTree: true); }
                        Assert.True(journey.ExitCode == 0, await errors);
                        result = JsonSerializer.Deserialize<JsonElement>(await output);
                        Assert.Equal("passed", result.GetProperty("result").GetString());
                    }
                    finally
                    {
                        await timeout.CancelAsync();
                        try { await serving; } catch (OperationCanceledException) { }
                    }

                    Assert.Equal(knownAccountId, await db.NativeAccounts.Where(x => x.Email == known).Select(x => x.Id).SingleAsync());
                    Assert.Equal(2, await db.Set<ErpCustomerGrant>().CountAsync(g => g.TenantId == tenant));
                    Assert.Equal(2, await db.Set<ErpProspectConversion>().CountAsync(g => g.TenantId == tenant && g.CompletedAt != null));

                    using var adminClient = new HttpClient(PinFixtureCertificate(cert.GetCertHashString())) { BaseAddress = new Uri(origin) };
                    adminClient.DefaultRequestHeaders.Add(IdentitySessions.ScopeHeader, "workforce");
                    var portal = Lab.TenantUrl(slug);
                    Assert.Equal(HttpStatusCode.NoContent, (await PostProspectFixture(adminClient, origin, "/api/v1/auth/login",
                        new { email = admin, password, workforce = true })).StatusCode);
                    await VerifyProspectRetention(db, adminClient, origin, portal, tenant, result);
                    return new Dictionary<string, string>
                    {
                        ["TASKSERVICE_PROSPECT_SLUG"] = slug, ["TASKSERVICE_PROSPECT_EMAIL"] = email,
                        ["TASKSERVICE_PROSPECT_ADMIN"] = admin, ["TASKSERVICE_ERP_CUSTOMER_PASSWORD"] = password,
                        ["TASKSERVICE_PROSPECT_CONVERTED"] = result.GetProperty("converted").GetString()!,
                        ["TASKSERVICE_PROSPECT_PENDING"] = result.GetProperty("pending").GetString()!
                    };
                });
        }
        finally { scratch.Delete(recursive: true); }
    }

    private static async Task VerifyProspectRetention(ServiceDb db, HttpClient admin, string origin, string portal,
        Guid tenant, JsonElement journey)
    {
        var spam = journey.GetProperty("spam").GetGuid();
        var held = journey.GetProperty("held").GetGuid();
        var expired = journey.GetProperty("expired").GetGuid();
        var converted = journey.GetProperty("converted").GetGuid();
        var past = DateTimeOffset.UtcNow.AddDays(-3);
        await db.Requests.Where(r => r.TenantId == tenant && (r.Id == spam || r.Id == held || r.Id == converted))
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.ProspectDisposedAt, past));
        await db.Requests.Where(r => r.TenantId == tenant && r.Id == expired)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.CreatedAt, past));

        var retention = portal + "/erp-prospects/retention";
        var response = await ReadErpJson(await PostProspectFixture(admin, origin, retention, new { }), HttpStatusCode.OK);
        Assert.Equal(2, response.GetProperty("anonymized").GetInt32());
        var records = await db.Requests.AsNoTracking().Where(r => r.TenantId == tenant).ToDictionaryAsync(r => r.Id);
        Assert.Equal("anonymized", records[spam].ProspectState);
        Assert.Equal("anonymized", records[expired].ProspectState);
        Assert.Equal("rejected", records[held].ProspectState);
        Assert.Equal("converted", records[converted].ProspectState);
        Assert.Null(records[spam].CustomerKey);
        Assert.Empty(records[spam].Description);
        Assert.Single(await db.RequestPhotos.Where(p => p.TenantId == tenant && p.RequestId == converted).ToArrayAsync());
        Assert.False(await db.RequestPhotoFiles.AnyAsync(p => p.TenantId == tenant && p.RequestId == spam));
        Assert.False(await db.Messages.AnyAsync(m => m.TenantId == tenant && m.RequestId == spam));
        Assert.Equal(2, await db.Audit.CountAsync(a => a.TenantId == tenant && a.Action == "erp.prospect.anonymized"));

        db.PrivacyCases.Add(new(tenant, Guid.NewGuid(), held, records[held].CustomerKey!, "restriction", DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await PostProspectFixture(admin, origin, portal + $"/requests/{held:D}/prospect",
            new { action = "release" }, records[held].Revision)).StatusCode);
        var retained = await ReadErpJson(await PostProspectFixture(admin, origin, retention, new { }), HttpStatusCode.OK);
        Assert.Equal(0, retained.GetProperty("anonymized").GetInt32());
    }

    private static async Task<HttpResponseMessage> PostProspectFixture(HttpClient client, string origin, string path, object body,
        int? revision = null)
    {
        var session = await client.GetFromJsonAsync<JsonElement>("/api/v1/session");
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("Origin", origin);
        request.Headers.Add("X-CSRF-Token", session.GetProperty("csrfToken").GetString());
        if (revision is not null) request.Headers.TryAddWithoutValidation("If-Match", $"\"r{revision}\"");
        return await client.SendAsync(request);
    }
}
