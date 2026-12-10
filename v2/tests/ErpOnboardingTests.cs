using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaskService.Database;
using Xunit;

namespace TaskService.Tests;

public sealed partial class PlatformTests
{
    [Fact]
    public async Task ErpOnboardingInvitationAndRecoveryLifecycle()
    {
        var (settings, managementToken) = OnboardingFixture();
        settings["Identity:CustomerLinksEnabled"] = "true";
        using var native = new TestEnvironment(new() { ["Identity__Mode"] = "native", ["Mail__DeliveryMode"] = "disabled" });
        await using var host = lab.IsolatedHost().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
            builder.ConfigureServices(services => services.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = IdentitySessions.Selector));
        });
        var options = new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") };
        using var machine = host.CreateClient(options);
        using var erp = host.CreateClient(options);
        using var customer = host.CreateClient(options);
        using var magicBrowser = host.CreateClient(options);
        machine.DefaultRequestHeaders.Authorization = new("Bearer", managementToken);
        var (_, tenant) = await ConnectExchangeFixture(machine, erp, "onboard-company", "onboard-tenant");
        var exchange = $"{ErpApi}/tenants/{tenant}";
        var portal = Lab.TenantUrl("onboard-tenant");
        var email = $"customer-{Guid.NewGuid():N}@example.invalid";
        var oldPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(18));
        var nextPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(18));
        await lab.OperateNativeAccount(host.Services, new { action = "provision", email, role = "customer", password = oldPassword });
        var batch = new { customers = new[] { new { customerNumber = "0001", revision = 1, name = "Organization", active = true,
            contacts = new[] { new { contactReference = "contact-1", revision = 1, name = "Contact", email, active = true } } } } };
        Assert.Equal(HttpStatusCode.OK, (await erp.PostAsJsonAsync(exchange + "/customers/sync", batch)).StatusCode);
        var invite = new { customerNumber = "0001", contactReference = "contact-1", isPrimary = true };
        var issued = await ReadErpJson(await erp.PostAsJsonAsync(exchange + "/customer-invitations", invite), HttpStatusCode.Created);
        var inviteId = issued.GetProperty("id").GetGuid();
        var link = await CaptureMailLink(host.Services, email, "invite");
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(customer, portal + $"/erp-customers/invitations/{inviteId:D}/accept", new
            { token = link.Fragment[1..], password = nextPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await erp.PostAsJsonAsync(exchange + "/customer-invitations", new
            { invite.customerNumber, invite.contactReference, invite.isPrimary, resend = true })).StatusCode);
        await using var fixture = lab.OpenFixtureDatabase();
        await fixture.Set<ErpCustomerInvite>().Where(x => x.TenantId == tenant && x.Id == inviteId)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.IssuedAt, DateTimeOffset.UtcNow.AddMinutes(-3)));
        var resent = await ReadErpJson(await erp.PostAsJsonAsync(exchange + "/customer-invitations", new
            { invite.customerNumber, invite.contactReference, invite.isPrimary, resend = true }), HttpStatusCode.Created);
        var resentId = resent.GetProperty("id").GetGuid();
        Assert.NotEqual(inviteId, resentId);
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(customer, portal + $"/erp-customers/invitations/{inviteId:D}/accept", new
            { token = link.Fragment[1..] })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await erp.PostAsync(exchange + $"/customer-invitations/{resentId:D}/revoke", null)).StatusCode);
        var expired = await ReadErpJson(await erp.PostAsJsonAsync(exchange + "/customer-invitations", invite), HttpStatusCode.Created);
        var expiredId = expired.GetProperty("id").GetGuid();
        var expiredLink = await CaptureMailLink(host.Services, email, "invite");
        await fixture.Set<ErpCustomerInvite>().Where(x => x.TenantId == tenant && x.Id == expiredId)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-10)));
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(customer, portal + $"/erp-customers/invitations/{expiredId:D}/accept", new
            { token = expiredLink.Fragment[1..] })).StatusCode);
        var validInvite = await ReadErpJson(await erp.PostAsJsonAsync(exchange + "/customer-invitations", invite), HttpStatusCode.Created);
        var validId = validInvite.GetProperty("id").GetGuid();
        var validLink = await CaptureMailLink(host.Services, email, "invite");
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(customer, "/api/v1/auth/login", new { email, password = oldPassword })).StatusCode);
        var account = await fixture.NativeAccounts.AsNoTracking().SingleAsync(x => x.Email == email);
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(customer, portal + $"/erp-customers/invitations/{validId:D}/accept", new
            { token = validLink.Fragment[1..] })).StatusCode);
        Assert.Equal(account.Id, (await fixture.NativeAccounts.AsNoTracking().SingleAsync(x => x.Email == email)).Id);
        Assert.True((await fixture.Set<ErpCustomerGrant>().SingleAsync(x => x.TenantId == tenant)).IsPrimary);
        Assert.Equal(HttpStatusCode.Accepted, (await lab.Post(magicBrowser, "/api/v1/auth/customer-links/magic", new { email })).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await lab.Post(magicBrowser, "/api/v1/auth/customer-links/magic", new { email = "missing@example.invalid" })).StatusCode);
        var timedOut = (await CaptureMailLink(host.Services, email, "magic")).Fragment[1..].Split('.');
        var expiredMagic = Guid.Parse(timedOut[0]);
        await fixture.Set<NativeCustomerLink>().Where(x => x.Id == expiredMagic).ExecuteUpdateAsync(set => set
            .SetProperty(x => x.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1))
            .SetProperty(x => x.IssuedAt, DateTimeOffset.UtcNow.AddMinutes(-3)));
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(magicBrowser, "/api/v1/auth/customer-links/magic/consume",
            new { id = expiredMagic, token = timedOut[1] })).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await lab.Post(magicBrowser, "/api/v1/auth/customer-links/magic", new { email })).StatusCode);
        var magic = (await CaptureMailLink(host.Services, email, "magic")).Fragment[1..].Split('.');
        var magicBody = new { id = Guid.Parse(magic[0]), token = magic[1] };
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(magicBrowser, "/api/v1/auth/customer-links/magic/consume", magicBody)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(magicBrowser, "/api/v1/auth/customer-links/magic/consume", magicBody)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await lab.Post(customer, "/api/v1/auth/customer-links/recovery", new { email })).StatusCode);
        var recovery = (await CaptureMailLink(host.Services, email, "recovery")).Fragment[1..].Split('.');
        var recoveryBody = new { id = Guid.Parse(recovery[0]), token = recovery[1], password = nextPassword };
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(customer, "/api/v1/auth/customer-links/magic/consume", recoveryBody)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(customer, "/api/v1/auth/customer-links/recovery/consume", recoveryBody)).StatusCode);
        Assert.False((await magicBrowser.GetFromJsonAsync<JsonElement>("/api/v1/session")).GetProperty("signedIn").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, (await lab.Post(customer, "/api/v1/auth/login", new { email, password = oldPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(customer, "/api/v1/auth/login", new { email, password = nextPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await customer.GetAsync("/api/v1/auth/customer-sessions")).StatusCode);

        var (_, otherTenant) = await ConnectExchangeFixture(machine, erp, "onboard-other-company", "onboard-foreign");
        Assert.Equal(HttpStatusCode.OK, (await erp.PostAsJsonAsync($"{ErpApi}/tenants/{otherTenant}/customers/sync", batch)).StatusCode);
        var foreignInvite = await ReadErpJson(await erp.PostAsJsonAsync($"{ErpApi}/tenants/{otherTenant}/customer-invitations", invite), HttpStatusCode.Created);
        var foreignLink = await CaptureMailLink(host.Services, email, "invite");
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(customer,
            Lab.TenantUrl("onboard-foreign") + $"/erp-customers/invitations/{foreignInvite.GetProperty("id").GetGuid():D}/accept",
            new { token = foreignLink.Fragment[1..] })).StatusCode);
        var tenants = await ReadErpJson(await customer.GetAsync(portal + "/erp-customers/tenants"), HttpStatusCode.OK);
        Assert.Equal("onboard-tenant", Assert.Single(tenants.EnumerateArray()).GetProperty("slug").GetString());
    }

    [Fact]
    public Task ErpOnboardingConnectorAndBrowser() =>
        RunOnboardingBrowser("TASKSERVICE_ERP_ONBOARDING_BROWSER", demo: false);

    [Fact]
    public Task ErpPortalDemoJourneys() =>
        RunOnboardingBrowser("TASKSERVICE_ERP_DEMO_BROWSER", demo: true);

    private async Task RunOnboardingBrowser(string browserVariable, bool demo)
    {
        if (Environment.GetEnvironmentVariable(browserVariable) is not { } browser) return;
        var (settings, managementToken) = OnboardingFixture();
        settings["Identity:CustomerLinksEnabled"] = "true";
        await lab.RunBrowser(browser, invoice: false, appSettings: settings, nativeSessions: true,
            prepare: async (services, origin, certificate) =>
            {
                services.GetRequiredService<IConfiguration>()["PublicBaseUrl"] = origin;
                var suffix = Guid.NewGuid().ToString("N")[..10];
                var email = $"onboarding-owner-{suffix}@taskservice-demo.invalid";
                var additional = $"onboarding-additional-{suffix}@taskservice-demo.invalid";
                var preview = $"onboarding-preview-{suffix}@taskservice-demo.invalid";
                var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
                var captureKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                var operatorEmail = $"demo-operator-{suffix}@taskservice-demo.invalid";
                var totp = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
                if (demo)
                    await lab.OperateNativeAccount(services, new
                    {
                        action = "provision", email = operatorEmail, role = "platform", password, totpSecretHex = totp
                    });
                using var capture = new HttpListener();
                var socket = new TcpListener(IPAddress.Loopback, 0);
                socket.Start();
                var port = ((IPEndPoint)socket.LocalEndpoint).Port;
                socket.Stop();
                var captureUrl = $"http://127.0.0.1:{port}/";
                capture.Prefixes.Add(captureUrl);
                capture.Start();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                var serve = ServeDisposableMailbox(capture, services, [email, additional, preview], captureKey, timeout.Token);
                var local = Directory.CreateTempSubdirectory("taskservice-erp-onboarding-");
                try
                {
                    var script = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(browser)!, "../samples/ErpConnector/smoke.mjs"));
                    var certPath = Path.Combine(local.FullName, "ca.pem");
                    var browserInputs = Path.Combine(local.FullName, "browser.json");
                    await File.WriteAllTextAsync(certPath, certificate);
                    var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true };
                    start.ArgumentList.Add(script);
                    foreach (var (name, value) in new Dictionary<string, string>
                    {
                        ["NODE_EXTRA_CA_CERTS"] = certPath, ["TASKSERVICE_ERP_BASE_URL"] = origin, ["TASKSERVICE_ERP_ISSUER"] = ErpIssuer,
                        ["TASKSERVICE_ERP_MANAGEMENT_TOKEN"] = managementToken, ["TASKSERVICE_ERP_CUSTOMER_EMAIL"] = email,
                        ["TASKSERVICE_ERP_CUSTOMER_PASSWORD"] = password, ["TASKSERVICE_ERP_ADDITIONAL_EMAIL"] = additional,
                        ["TASKSERVICE_ERP_PREVIEW_EMAIL"] = preview, ["TASKSERVICE_ERP_CAPTURE_URL"] = captureUrl,
                        ["TASKSERVICE_ERP_CAPTURE_KEY"] = captureKey, ["TASKSERVICE_ERP_BROWSER_OUTPUT"] = browserInputs,
                        ["TASKSERVICE_ERP_ONBOARDING"] = "1", ["TASKSERVICE_ERP_DEMO"] = demo ? "1" : "0"
                    }) start.Environment[name] = value;
                    start.Environment.Remove("TASKSERVICE_ERP_REGISTRATION_ONLY");
                    start.Environment.Remove("TASKSERVICE_ERP_DEMO_STATE");
                    if (demo)
                    {
                        start.Environment["TASKSERVICE_ERP_COMPANY_REFERENCE"] = "synthetic-browser-" + suffix;
                        start.Environment["TASKSERVICE_ERP_DEMO_STATE"] = Path.Combine(local.FullName, "private-state.json");
                    }
                    using var connector = Process.Start(start) ?? throw new InvalidOperationException("Could not start the synthetic connector.");
                    var output = connector.StandardOutput.ReadToEndAsync(timeout.Token);
                    var errors = connector.StandardError.ReadToEndAsync(timeout.Token);
                    try { await connector.WaitForExitAsync(timeout.Token); }
                    finally { if (!connector.HasExited) connector.Kill(entireProcessTree: true); }
                    Assert.True(connector.ExitCode == 0, await errors);
                    var result = JsonSerializer.Deserialize<JsonElement>(await output);
                    Assert.Equal("passed", result.GetProperty("onboarding").GetString());
                    var links = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(browserInputs));
                    var inputs = new Dictionary<string, string>
                    {
                        ["ERP_ONBOARDING_TENANT"] = result.GetProperty("slug").GetString()!,
                        ["ERP_ONBOARDING_SIBLING"] = result.GetProperty("siblingSlug").GetString()!,
                        ["ERP_ONBOARDING_INVITE"] = links.GetProperty("invite").GetString()!, ["ERP_ONBOARDING_LAUNCH"] = links.GetProperty("launch").GetString()!,
                        ["ERP_ONBOARDING_EMAIL"] = email, ["ERP_ONBOARDING_PASSWORD"] = password
                    };
                    if (demo)
                    {
                        Assert.Equal("passed", result.GetProperty("customerToErp").GetString());
                        using var replay = Process.Start(start) ?? throw new InvalidOperationException("Could not verify the persistent demo.");
                        var replayOutput = replay.StandardOutput.ReadToEndAsync(timeout.Token);
                        var replayErrors = replay.StandardError.ReadToEndAsync(timeout.Token);
                        try { await replay.WaitForExitAsync(timeout.Token); }
                        finally { if (!replay.HasExited) replay.Kill(entireProcessTree: true); }
                        Assert.True(replay.ExitCode == 0, await replayErrors);
                        Assert.Equal(result.GetRawText(), JsonSerializer.Deserialize<JsonElement>(await replayOutput).GetRawText());
                        inputs["ERP_DEMO_COMPANY"] = result.GetProperty("companyId").GetString()!;
                        inputs["ERP_DEMO_TENANT_ID"] = result.GetProperty("tenantId").GetString()!;
                        inputs["ERP_DEMO_ACCESS_TOKEN"] = links.GetProperty("accessToken").GetString()!;
                        inputs["ERP_DEMO_PLATFORM_EMAIL"] = operatorEmail;
                        inputs["ERP_DEMO_PLATFORM_TOTP"] = totp;
                    }
                    return inputs;
                }
                finally
                {
                    await timeout.CancelAsync();
                    capture.Stop();
                    try { await serve; } catch (OperationCanceledException) { }
                    local.Delete(recursive: true);
                }
            });
    }

    private async Task ServeDisposableMailbox(HttpListener listener, IServiceProvider services, string[] recipients,
        string key, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var context = await listener.GetContextAsync().WaitAsync(ct);
            using var response = context.Response;
            var email = context.Request.QueryString["email"];
            var purpose = context.Request.QueryString["purpose"];
            if (context.Request.Headers["Authorization"] != "Bearer " + key || !recipients.Contains(email) ||
                purpose is not ("invite" or "magic" or "recovery" or "self-registration" or "prospect")) { response.StatusCode = 404; continue; }
            var link = await CaptureMailLink(services, email!, purpose);
            response.ContentType = "application/json";
            await JsonSerializer.SerializeAsync(response.OutputStream, new { url = link.AbsoluteUri }, cancellationToken: ct);
        }
    }

    private async Task<Uri> CaptureMailLink(IServiceProvider services, string email, string purpose)
    {
        var subject = purpose switch { "magic" => "TaskService-Anmeldelink", "recovery" => "TaskService-Passwort zurücksetzen",
            "self-registration" => "E-Mail-Adresse für das Kundenportal bestätigen",
            "prospect" => "Bitte bestätigen Sie Ihre Serviceanfrage",
            _ => "Einladung zum TaskService-Kundenportal" };
        var protection = services.GetRequiredService<IDataProtectionProvider>().CreateProtector("taskservice-outbox-mail-v1");
        await using var db = lab.OpenFixtureDatabase();
        var rows = await db.Outbox.AsNoTracking().Where(x => x.Kind == "mail_held").OrderByDescending(x => x.AvailableAt)
            .ThenByDescending(x => x.Id).Take(100).Select(x => x.Payload).ToArrayAsync();
        var mail = rows.Select(x => JsonSerializer.Deserialize<MailPayload>(protection.Unprotect(x), new JsonSerializerOptions(JsonSerializerDefaults.Web)))
            .First(x => x?.To == email && x.Subject == subject)!;
        return new Uri(mail.Content.Split(' ').Last());
    }

    private static (Dictionary<string, string?> Settings, string ManagementToken) OnboardingFixture()
    {
        var (settings, token) = ErpFixture();
        foreach (var option in new[] { "Enabled", "AllowAdditionalContacts", "AllowDelegation", "AllowTenantSwitching", "StaffLaunch", "AllowStaffProvisioning" })
            settings["Erp:Onboarding:" + option] = "true";
        settings["Erp:Onboarding:StaffRoles:service_admin"] = "admin";
        settings["Erp:Onboarding:StaffRoles:service_clerk"] = "dispatcher";
        return (settings, token);
    }
}
