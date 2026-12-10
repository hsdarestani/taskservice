using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaskService.Database;
using Xunit;

namespace TaskService.Tests;

public sealed partial class PlatformTests
{
    private const string DemoPlatformEmail = "commercial-platform@taskservice-demo.invalid";
    private const string DemoAdminEmail = "commercial-admin@taskservice-demo.invalid";
    private const string DemoCustomerEmail = "commercial-customer@taskservice-demo.invalid";
    private const string DemoTechEmail = "commercial-technician@taskservice-demo.invalid";
    private const string DemoPath = "/api/v1/platform/demo";

    [Fact]
    public async Task CommercialDemoRequiresPlatformMfaAndPreservesSessionAndTenantBoundaries()
    {
        using var settings = new TestEnvironment(new()
        {
            ["Identity__Mode"] = "native", ["Demo__Enabled"] = "true", ["Mail__DeliveryMode"] = "disabled",
            ["Demo__Presentation__Enabled"] = "true", ["Demo__Presentation__StandaloneTenant"] = "lab",
            ["Demo__Presentation__Accounts__standalone_admin"] = DemoAdminEmail,
            ["Demo__Presentation__Accounts__standalone_customer"] = DemoCustomerEmail,
            ["Demo__Presentation__Accounts__standalone_technician"] = DemoPlatformEmail,
            ["Demo__InternalTenants__0"] = "other"
        });
        await using var host = lab.IsolatedHost().WithWebHostBuilder(web => web.ConfigureServices(services =>
            services.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = IdentitySessions.Selector)));
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var mfa = RandomNumberGenerator.GetBytes(20);
        await CreateCommercialIdentities(lab, host.Services, password, Convert.ToHexString(mfa));

        using var client = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add(IdentitySessions.ScopeHeader, IdentitySessions.WorkforceClaim);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(DemoPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(client, DemoPath + "/standalone-admin", new {})).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await lab.Post(client, "/api/v1/auth/login",
            new { email = DemoPlatformEmail, password, workforce = true })).StatusCode);
        var code = NativeIdentity.CodeAt(mfa, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(client, "/api/v1/auth/login",
            new { email = DemoPlatformEmail, password, workforce = true, code })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(DemoPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(DemoPath + "/standalone-admin", new {})).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(client, DemoPath + "/standalone-technician", new {})).StatusCode);

        var dashboard = await client.GetFromJsonAsync<JsonElement>("/api/v1/platform/overview?view=dashboard");
        var unfiltered = await client.GetFromJsonAsync<JsonElement>("/api/v1/platform/overview?view=dashboard&includeInternal=true");
        Assert.True(dashboard.GetProperty("totals").GetProperty("portals").GetInt32() <
            unfiltered.GetProperty("totals").GetProperty("portals").GetInt32());
        var directory = await client.GetFromJsonAsync<JsonElement>("/api/v1/platform/overview?view=directory&includeInternal=true&q=other");
        Assert.Contains(directory.GetProperty("items").EnumerateArray(), row => row.GetProperty("slug").GetString() == "other");

        var launch = await lab.Post(client, DemoPath + "/standalone-admin", new {});
        Assert.Equal(HttpStatusCode.OK, launch.StatusCode);
        var cookie = launch.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("__Host-taskservice-demo-workforce="));
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(client, DemoPath + "/standalone-customer", new {})).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/platform/overview")).StatusCode);

        using var demo = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        demo.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);
        Assert.Equal(HttpStatusCode.Forbidden, (await demo.GetAsync("/api/v1/platform/overview?session=demo-workforce")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await demo.GetAsync(lab.Base() + "/requests?view=staff")).StatusCode);
        demo.DefaultRequestHeaders.Add(IdentitySessions.ScopeHeader, IdentitySessions.DemoWorkforce);
        var tenant = await demo.GetFromJsonAsync<JsonElement>(lab.Base());
        Assert.Equal("admin", tenant.GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await demo.GetAsync(Lab.TenantUrl("other"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await demo.GetAsync("/api/v1/auth/recovery")).StatusCode);
    }

    [Fact]
    public async Task CommercialDemoBrowser()
    {
        if (Environment.GetEnvironmentVariable("TASKSERVICE_COMMERCIAL_BROWSER") is not { } browser)
            return;
        using var shared = Lab.PreserveConnectionEnvironment();
        await using var isolated = new Lab();
        await isolated.InitializeAsync();
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var mfa = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
        await isolated.RunBrowser(browser, invoice: false, nativeSessions: true,
            appSettings: new()
            {
                ["Demo:Presentation:Enabled"] = "true",
                ["Demo:Presentation:StandaloneTenant"] = "lab",
                ["Demo:Presentation:Accounts:standalone_admin"] = DemoAdminEmail,
                ["Demo:Presentation:Accounts:standalone_customer"] = DemoCustomerEmail,
                ["Demo:Presentation:Accounts:standalone_technician"] = DemoTechEmail,
                ["Demo:InternalTenants:0"] = "other"
            },
            prepare: async (services, _, _) =>
            {
                await CreateCommercialIdentities(isolated, services, password, mfa);
                await SeedCommercialRequests(isolated);
                return new()
                {
                    ["DEMO_PLATFORM_EMAIL"] = DemoPlatformEmail,
                    ["DEMO_PLATFORM_PASSWORD"] = password,
                    ["DEMO_PLATFORM_TOTP"] = mfa
                };
            });
    }

    private static async Task SeedCommercialRequests(Lab fixture)
    {
        await using var db = fixture.OpenFixtureDatabase();
        var technician = await db.Members.SingleAsync(m => m.TenantId == fixture.TenantA && m.Name == "Jakob Stein");
        var customer = await db.NativeAccounts.SingleAsync(a => a.Email == DemoCustomerEmail);
        var customerKey = Actor.SubjectKey(NativeIdentity.Issuer, customer.Id.ToString("D"));
        var now = DateTimeOffset.UtcNow;
        var scheduled = Guid.NewGuid();
        var startsAt = now.AddMinutes(40);
        db.Requests.AddRange(
            Request(scheduled, "Prüfung der Unterverteilung im Lager", "Wiederkehrende Prüfung der Unterverteilung in Halle 2.", "scheduled", now.AddHours(-2)),
            Request(Guid.NewGuid(), "Störung an der Hallenbeleuchtung", "Die Beleuchtung am Warenausgang schaltet unregelmäßig ab.", "verified", now.AddHours(-4)),
            Request(Guid.NewGuid(), "Wartung am Schaltschrank", "Klemmen und Schutzleiter nach Wartungsplan geprüft.", "completed", now.AddDays(-2)));
        await db.SaveChangesAsync();
        db.Appointments.Add(new(fixture.TenantA, Guid.NewGuid(), scheduled, technician.Id, startsAt, startsAt.AddHours(1)));
        await db.SaveChangesAsync();

        ServiceRequest Request(Guid id, string title, string description, string status, DateTimeOffset createdAt) => new()
        {
            TenantId = fixture.TenantA, Id = id, Title = title, Description = description,
            ContactEmail = DemoCustomerEmail, ContactName = "Mara Vogt", CustomerKey = customerKey,
            ServiceCategory = "inspection", TechnicianId = status == "verified" ? null : technician.Id,
            State = status, CreatedAt = createdAt,
        };
    }

    private static async Task CreateCommercialIdentities(Lab fixture, IServiceProvider services, string password, string mfa)
    {
        foreach (var (email, role, name) in new[]
        {
            (DemoPlatformEmail, "platform", "Plattformverwaltung"),
            (DemoAdminEmail, "admin", "Lena Hartmann"),
            (DemoCustomerEmail, "customer", "Mara Vogt"),
            (DemoTechEmail, "technician", "Jakob Stein")
        })
        {
            var workforce = role is "admin" or "technician";
            await fixture.OperateNativeAccount(services, new
            {
                action = "provision", email, role, password, name,
                tenant = workforce ? "lab" : null, totpSecretHex = role is "admin" or "platform" ? mfa : null
            });
        }
    }
}
