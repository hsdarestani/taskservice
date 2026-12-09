using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using TaskService.Database;
using Xunit;

namespace TaskService.Tests;

public sealed partial class PlatformTests
{
    [Fact]
    public async Task ErpExchangeSynchronizesIsolatedCustomersAndProcessesLeasedRequestsExactlyOnce()
    {
        var (settings, managementToken) = ErpFixture();
        settings["Erp:Exchange:StatusMap:work_started"] = "in_progress";
        await using var host = lab.IsolatedHost().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings)));
        var clientOptions = new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") };
        using var machine = host.CreateClient(clientOptions);
        using var erp = host.CreateClient(clientOptions);
        using var otherErp = host.CreateClient(clientOptions);
        machine.DefaultRequestHeaders.Authorization = new("Bearer", managementToken);
        var (company, tenant) = await ConnectExchangeFixture(machine, erp, "exchange-company", "exchange-tenant");
        var (_, otherTenant) = await ConnectExchangeFixture(machine, otherErp, "exchange-other-company", "exchange-other-tenant");
        var sibling = await ProvisionExchangeTenant(erp, "exchange-sibling", "002");
        var endpoint = $"{ErpApi}/tenants/{tenant}";
        var foreign = $"{ErpApi}/tenants/{otherTenant}";
        var siblingEndpoint = $"{ErpApi}/tenants/{sibling}";
        var customer = new { customerNumber = "0001", revision = 2, name = "Fixture Organization", active = true,
            contacts = new[] { new { contactReference = "002", revision = 2, name = "Fixture Contact", email = "qa@example.invalid", active = true } } };
        var batch = new { customers = new[] { customer } };
        Assert.Equal(HttpStatusCode.NotFound, (await erp.PostAsJsonAsync(foreign + "/customers/sync", batch)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherErp.PostAsJsonAsync(endpoint + "/requests/pull", new { })).StatusCode);
        var first = await ReadErpJson(await erp.PostAsJsonAsync(endpoint + "/customers/sync", batch), HttpStatusCode.OK);
        Assert.Equal(1, first.GetProperty("customersApplied").GetInt32());
        Assert.Equal(1, first.GetProperty("contactsApplied").GetInt32());
        var repeat = await ReadErpJson(await erp.PostAsJsonAsync(endpoint + "/customers/sync", batch), HttpStatusCode.OK);
        Assert.Equal(0, repeat.GetProperty("customersApplied").GetInt32());
        Assert.Equal(0, repeat.GetProperty("contactsApplied").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await erp.PostAsJsonAsync(siblingEndpoint + "/customers/sync", batch)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await otherErp.PostAsJsonAsync(foreign + "/customers/sync", batch)).StatusCode);
        var conflict = new { customers = new[] { new { customer.customerNumber, customer.revision, name = "Conflicting Name", customer.active, customer.contacts } } };
        Assert.Equal(HttpStatusCode.Conflict, (await erp.PostAsJsonAsync(endpoint + "/customers/sync", conflict)).StatusCode);
        var staleBatch = new { customers = new object[] {
            new { customerNumber = "new-with-stale", revision = 1, name = "Rolled Back", active = true },
            new { customer.customerNumber, revision = 3, customer.name, active = false,
                contacts = new[] { new { contactReference = "002", revision = 1, name = "Old", active = true } } } } };
        Assert.Equal(HttpStatusCode.Conflict, (await erp.PostAsJsonAsync(endpoint + "/customers/sync", staleBatch)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await erp.PostAsJsonAsync(endpoint + "/customers/sync",
            new { customers = new[] { customer, customer } })).StatusCode);
        await using var fixture = lab.OpenFixtureDatabase();
        Assert.True((await fixture.Set<ErpCustomer>().AsNoTracking().SingleAsync(x => x.TenantId == tenant)).Active);
        Assert.Single(await fixture.Set<ErpContact>().Where(x => x.TenantId == tenant).ToArrayAsync());
        Assert.Empty(await fixture.Set<ErpCustomerGrant>().Where(x => x.TenantId == tenant).ToArrayAsync());
        Assert.Equal(HttpStatusCode.OK, (await erp.PostAsJsonAsync(endpoint + "/customers/sync", new { customers = new[]
            { new { customer.customerNumber, revision = 3, customer.name, active = false } } })).StatusCode);
        Assert.False((await fixture.Set<ErpCustomer>().AsNoTracking().SingleAsync(x => x.TenantId == tenant)).Active);
        Assert.True((await fixture.Set<ErpContact>().SingleAsync(x => x.TenantId == tenant)).Active);

        var verified = await lab.Insert("verified", tenant: tenant);
        var unverified = await lab.Insert("received", tenant: tenant);
        var pulled = await ReadErpJson(await erp.PostAsJsonAsync(endpoint + "/requests/pull", new { limit = 1 }), HttpStatusCode.OK);
        var item = Assert.Single(pulled.GetProperty("items").EnumerateArray());
        Assert.Equal(verified, item.GetProperty("id").GetGuid());
        Assert.NotEqual(unverified, item.GetProperty("id").GetGuid());
        var lease = item.GetProperty("leaseId").GetGuid();
        Assert.Equal(1, item.GetProperty("attempt").GetInt32());
        Assert.Empty((await ReadErpJson(await erp.PostAsJsonAsync(endpoint + "/requests/pull", new { }), HttpStatusCode.OK))
            .GetProperty("items").EnumerateArray());
        await fixture.Outbox.Where(x => x.TenantId == tenant && x.ErpRequestId == verified)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.LeasedUntil, DateTimeOffset.UtcNow.AddSeconds(-1)));
        var second = await ReadErpJson(await erp.PostAsJsonAsync(endpoint + "/requests/pull", new { }), HttpStatusCode.OK);
        var retried = Assert.Single(second.GetProperty("items").EnumerateArray());
        Assert.Equal(verified, retried.GetProperty("id").GetGuid());
        Assert.Equal(2, retried.GetProperty("attempt").GetInt32());
        var requestPath = endpoint + "/requests/" + verified;
        var externalReference = "fixture-0001";
        Assert.Equal(HttpStatusCode.Conflict, (await erp.PostAsJsonAsync(requestPath + "/acknowledge",
            new { leaseId = lease, externalReference })).StatusCode);
        var ack = new { leaseId = retried.GetProperty("leaseId").GetGuid(), externalReference };
        var acknowledged = await ReadErpJson(await erp.PostAsJsonAsync(requestPath + "/acknowledge", ack), HttpStatusCode.OK);
        var ackReplay = await ReadErpJson(await erp.PostAsJsonAsync(requestPath + "/acknowledge", ack), HttpStatusCode.OK);
        Assert.Equal(acknowledged.GetProperty("acknowledgedAt").GetString(), ackReplay.GetProperty("acknowledgedAt").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await erp.PostAsJsonAsync(siblingEndpoint + "/requests/" + verified + "/acknowledge", ack)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherErp.PostAsJsonAsync(requestPath + "/acknowledge", ack)).StatusCode);
        var update = new { eventId = Guid.NewGuid(), revision = 3, externalReference, status = "work_started", customerResponse = "Public ERP reply" };
        Assert.Equal(HttpStatusCode.NotFound, (await erp.PostAsJsonAsync(siblingEndpoint + "/requests/" + verified + "/updates", update)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await erp.PostAsJsonAsync(requestPath + "/updates", new
            { update.eventId, update.revision, update.externalReference, update.status, internalNote = "Private ERP note" })).StatusCode);
        Assert.Equal("applied", (await ReadErpJson(await erp.PostAsJsonAsync(requestPath + "/updates", update), HttpStatusCode.OK))
            .GetProperty("disposition").GetString());
        Assert.Equal("duplicate", (await ReadErpJson(await erp.PostAsJsonAsync(requestPath + "/updates", update), HttpStatusCode.OK))
            .GetProperty("disposition").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await erp.PostAsJsonAsync(requestPath + "/updates", new
            { update.eventId, update.revision, update.externalReference, update.status, customerResponse = "Changed event" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await erp.PostAsJsonAsync(requestPath + "/updates", new
            { eventId = Guid.NewGuid(), revision = 2, externalReference, status = "cancelled" })).StatusCode);
        Assert.Empty((await ReadErpJson(await erp.GetAsync(requestPath + "/replies"), HttpStatusCode.OK)).GetProperty("items").EnumerateArray());
        using var customerBrowser = lab.Client("customer-a", customerRealm: true);
        using var otherBrowser = lab.Client("customer-b", customerRealm: true);
        var portal = Lab.TenantUrl("exchange-tenant");
        var detail = await ReadErpJson(await customerBrowser.GetAsync(portal + "/requests/" + verified), HttpStatusCode.OK);
        Assert.Equal("in_progress", detail.GetProperty("state").GetString());
        Assert.Empty(detail.GetProperty("actions").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await otherBrowser.GetAsync(portal + "/requests/" + verified)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await customerBrowser.GetAsync(portal + "/rooms/internal?requestId=" + verified)).StatusCode);
        var room = await ReadErpJson(await customerBrowser.GetAsync(portal + "/rooms/customer?requestId=" + verified), HttpStatusCode.OK);
        Assert.Equal("Public ERP reply", Assert.Single(room.GetProperty("items").EnumerateArray()).GetProperty("body").GetString());
        using var admin = host.CreateClient(clientOptions);
        admin.DefaultRequestHeaders.Add("X-Test-Subject", "admin-a");
        admin.DefaultRequestHeaders.Add("X-Test-Mfa", "1");
        fixture.Members.Add(new(tenant, Guid.NewGuid(), Actor.SubjectKey(FixtureIssuer, "admin-a"), "Example Admin", "admin", true));
        await fixture.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(admin, portal + "/requests/" + verified + "/commands",
            new { action = "request_information" }, revision: 2)).StatusCode);

        var failing = await lab.Insert("verified", tenant: tenant);
        var lastDelivery = await ReadErpJson(await erp.PostAsJsonAsync(endpoint + "/requests/pull", new { }), HttpStatusCode.OK);
        var failingItem = Assert.Single(lastDelivery.GetProperty("items").EnumerateArray());
        Assert.Equal(failing, failingItem.GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await erp.PostAsJsonAsync(endpoint + "/requests/" + failing + "/acknowledge",
            new { leaseId = failingItem.GetProperty("leaseId").GetGuid(), externalReference })).StatusCode);
        await fixture.Outbox.Where(x => x.TenantId == tenant && x.ErpRequestId == failing).ExecuteUpdateAsync(set =>
            set.SetProperty(x => x.Attempts, 8).SetProperty(x => x.LeasedUntil, DateTimeOffset.UtcNow.AddSeconds(-1)));
        Assert.Empty((await ReadErpJson(await erp.PostAsJsonAsync(endpoint + "/requests/pull", new { }), HttpStatusCode.OK))
            .GetProperty("items").EnumerateArray());
        var dashboard = await ReadErpJson(await admin.GetAsync(portal + "/integrations/erp"), HttpStatusCode.OK);
        Assert.Equal(1, dashboard.GetProperty("acknowledged").GetInt64());
        Assert.Equal(0, dashboard.GetProperty("pending").GetInt64());
        Assert.Equal(1, dashboard.GetProperty("failedDeliveries").GetInt64());
        Assert.True(dashboard.GetProperty("failedOperations").GetInt64() > 0);
        using var unprivileged = host.CreateClient(clientOptions);
        unprivileged.DefaultRequestHeaders.Add("X-Test-Subject", "customer-a");
        unprivileged.DefaultRequestHeaders.Add("X-Test-Customer", "1");
        Assert.Equal(HttpStatusCode.Forbidden, (await unprivileged.GetAsync(portal + "/integrations/erp")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SetErpFixtureState(machine, ManagementApi + "/" + company + "/state", false, 2)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await erp.PostAsJsonAsync(endpoint + "/requests/pull", new { })).StatusCode);
    }

    [Fact]
    public async Task ErpExchangeConnectorAndPortalBrowser()
    {
        if (Environment.GetEnvironmentVariable("TASKSERVICE_ERP_EXCHANGE_BROWSER") is not { } browser) return;
        var (settings, managementToken) = ErpFixture();
        await lab.RunBrowser(browser, invoice: false, appSettings: settings, nativeSessions: true,
            prepare: async (services, origin, certificate) =>
            {
                var suffix = Guid.NewGuid().ToString("N")[..10];
                var customerEmail = $"exchange-customer-{suffix}@taskservice-demo.invalid";
                var adminEmail = $"exchange-admin-{suffix}@taskservice-demo.invalid";
                var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
                await lab.OperateNativeAccount(services, new { action = "provision", email = customerEmail, role = "customer", password });
                var script = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(browser)!, "../samples/ErpConnector/smoke.mjs"));
                var certificatePath = Path.GetTempFileName();
                try
                {
                    await File.WriteAllTextAsync(certificatePath, certificate);
                    var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true };
                    start.ArgumentList.Add(script);
                    start.Environment["NODE_EXTRA_CA_CERTS"] = certificatePath;
                    start.Environment["TASKSERVICE_ERP_BASE_URL"] = origin;
                    start.Environment["TASKSERVICE_ERP_ISSUER"] = ErpIssuer;
                    start.Environment["TASKSERVICE_ERP_MANAGEMENT_TOKEN"] = managementToken;
                    start.Environment["TASKSERVICE_ERP_CUSTOMER_EMAIL"] = customerEmail;
                    start.Environment["TASKSERVICE_ERP_CUSTOMER_PASSWORD"] = password;
                    start.Environment.Remove("TASKSERVICE_ERP_REGISTRATION_ONLY");
                    using var connector = Process.Start(start) ?? throw new InvalidOperationException("Could not start the synthetic connector.");
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    var output = connector.StandardOutput.ReadToEndAsync(timeout.Token);
                    var errors = connector.StandardError.ReadToEndAsync(timeout.Token);
                    try { await connector.WaitForExitAsync(timeout.Token); }
                    finally { if (!connector.HasExited) connector.Kill(entireProcessTree: true); }
                    Assert.True(connector.ExitCode == 0, await errors);
                    var result = JsonSerializer.Deserialize<JsonElement>(await output);
                    Assert.Equal("passed", result.GetProperty("result").GetString());
                    var slug = result.GetProperty("slug").GetString()!;
                    await lab.OperateNativeAccount(services, new { action = "provision", email = adminEmail, role = "admin", tenant = slug,
                        password, name = "Synthetic ERP Administrator", totpSecretHex = Convert.ToHexString(RandomNumberGenerator.GetBytes(20)) });
                    return new Dictionary<string, string>
                    {
                        ["ERP_BROWSER_TENANT"] = slug, ["ERP_BROWSER_REQUEST"] = result.GetProperty("requestId").GetString()!,
                        ["ERP_BROWSER_REPLY"] = result.GetProperty("customerResponse").GetString()!,
                        ["ERP_BROWSER_CUSTOMER_EMAIL"] = customerEmail, ["ERP_BROWSER_ADMIN_EMAIL"] = adminEmail,
                        ["ERP_BROWSER_PASSWORD"] = password
                    };
                }
                finally { File.Delete(certificatePath); }
            });
    }

    private static async Task<(Guid Company, Guid Tenant)> ConnectExchangeFixture(HttpClient machine, HttpClient connector,
        string reference, string slug)
    {
        var company = await CreateErpFixtureCompany(machine, reference);
        var path = ManagementApi + "/" + company;
        Assert.Equal(HttpStatusCode.OK, (await SetErpFixtureState(machine, path + "/state", true, 1)).StatusCode);
        var enrollment = await Enrollment(machine, path, "exchange-installation");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var registration = Registration(company, "exchange-installation", enrollment.GetProperty("code").GetString()!, key);
        Assert.Equal(HttpStatusCode.OK, (await connector.PostAsJsonAsync(ErpApi + "/register", registration)).StatusCode);
        var token = await ReadErpJson(await connector.PostAsJsonAsync(ErpApi + "/token",
            SignedProof(enrollment.GetProperty("installationId").GetGuid(), key)), HttpStatusCode.OK);
        connector.DefaultRequestHeaders.Authorization = new("Bearer", token.GetProperty("accessToken").GetString());
        return (company, await ProvisionExchangeTenant(connector, slug, "001"));
    }

    private static async Task<Guid> ProvisionExchangeTenant(HttpClient connector, string slug, string reference) =>
        (await ReadErpJson(await connector.PostAsJsonAsync(ErpApi + "/tenants", new
            { slug, externalReference = reference, name = "Synthetic Exchange Company", accent = "#123456" }), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
}
