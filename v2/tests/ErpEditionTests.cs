using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskService.Database;
using Xunit;

namespace TaskService.Tests;

public sealed partial class PlatformTests
{
    private const string EditionPlatform = "/api/v1/platform/companies";
    private const string FixtureIssuer = "https://identity.example.invalid";

    [Fact]
    public async Task ErpEditionUpgradePreservesStandaloneAndRefusesLossyRollback()
    {
        const string previous = "20261209003000_PlatformEnrollment";
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TASKSERVICE_TEST_ADMIN_DB"));
        await using var admin = new NpgsqlConnection(connection.ConnectionString);
        await admin.OpenAsync();
        var database = "ts_edition_upgrade_" + Guid.NewGuid().ToString("N");
        await Lab.Execute(admin, $"CREATE DATABASE {database}");
        try
        {
            connection.Database = database;
            await using var db = new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(connection.ConnectionString).Options);
            await db.Database.MigrateAsync(previous);
            var id = Guid.NewGuid();
            var member = Guid.NewGuid();
            var request = Guid.NewGuid();
            var subject = Actor.SubjectKey(FixtureIssuer, "legacy-member");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO ts.tenants (id,slug,name,accent,active,lifecycle)
                    VALUES ({id},'legacy-edition','Legacy company','#123456',false,'suspended');
                INSERT INTO ts.members (tenant_id,id,subject_key,name,role,active)
                    VALUES ({id},{member},{subject},'Legacy member','admin',true);
                INSERT INTO ts.requests (tenant_id,id,title,description,contact_email,customer_key,state,revision,created_at)
                    VALUES ({id},{request},'Legacy request','Fixture','fixture@example.invalid',{subject},'verified',3,now());
                """);
            await db.Database.MigrateAsync();

            var tenant = await db.Tenants.AsNoTracking().SingleAsync();
            Assert.Equal((id, id, "legacy-edition", "suspended", "#123456", "custom", Editions.Standalone),
                (tenant.Id, tenant.CompanyId, tenant.Slug, tenant.Lifecycle, tenant.Accent, tenant.PlanCode, tenant.Company.Edition));
            Assert.Empty(await db.ActiveTenants.ToListAsync());
            Assert.Equal(subject, (await db.Members.FindAsync(id, member))!.SubjectKey);
            Assert.Equal(subject, (await db.Requests.FindAsync(id, request))!.CustomerKey);
            await db.Database.MigrateAsync(previous);
            await db.Database.MigrateAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE ts.companies SET edition='erp' WHERE id={id}");
            var refused = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync(previous));
            Assert.Contains("Preserve company and ERP data", refused.MessageText);
            Assert.Equal(Editions.Erp, await db.Set<Company>().Select(company => company.Edition).SingleAsync());
        }
        finally
        {
            await Lab.Execute(admin, $"DROP DATABASE {database} WITH (FORCE)");
        }
    }

    [Fact]
    public async Task ErpEditionConfigurationScopesMappingsAndDeniesOperationalApis()
    {
        using var platform = lab.Client("platform-admin", mfa: true);
        using var admin = lab.Client("admin-a", mfa: true);
        using var guest = lab.Client();
        using var technician = lab.Client("edition-tech");

        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(lab.Base() + "/dispatch?date=2030-03-31")).StatusCode);
        await CreatePortal(platform, "erp-lab", "ERP Fixture");
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync(EditionPlatform + "/erp-lab/edition")).StatusCode);
        var configureKey = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.OK, (await SetEdition(platform, "erp-lab", 1, 1, reference: "fixture-installation",
            tenantReference: "001", key: configureKey)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SetEdition(platform, "erp-lab", 1, 1, reference: "fixture-installation",
            tenantReference: "001", key: configureKey)).StatusCode);
        await CreatePortal(platform, "erp-branch", "ERP Second Portal", "erp-lab");
        Assert.Equal(HttpStatusCode.Conflict,
            (await SetEdition(platform, "erp-branch", 1, 2, reference: "fixture-installation", tenantReference: "001")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await SetEdition(platform, "erp-branch", 1, 2, reference: "fixture-installation", tenantReference: "002")).StatusCode);

        await using var fixture = lab.OpenFixtureDatabase();
        var erp = await fixture.Tenants.SingleAsync(x => x.Slug == "erp-lab");
        var sibling = await fixture.Tenants.SingleAsync(x => x.Slug == "erp-branch");
        Assert.Equal(erp.CompanyId, sibling.CompanyId);
        Assert.NotEqual(erp.Id, sibling.Id);
        Assert.Single(await fixture.Set<ErpInstallation>().Where(x => x.CompanyId == erp.CompanyId).ToListAsync());
        Assert.Equal(2, await fixture.Set<ErpTenantLink>().CountAsync(x => x.CompanyId == erp.CompanyId));

        fixture.Members.Add(new(erp.Id, Guid.NewGuid(), Actor.SubjectKey(FixtureIssuer, "admin-a"), "Fixture administrator", "admin", true));
        await fixture.SaveChangesAsync();
        var tech = await lab.AddTechnician("edition-tech", erp.Id);
        var request = await lab.Insert("triage", technician: tech, tenant: erp.Id);
        var url = Lab.TenantUrl("erp-lab");
        var detail = Lab.RequestUrl(request, "erp-lab");
        var config = await admin.GetFromJsonAsync<JsonElement>(url + "/edition");
        Assert.Equal(Editions.Erp, config.GetProperty("edition").GetString());
        Assert.Equal("001", config.GetProperty("mapping").GetProperty("tenantReference").GetString());
        Assert.False(config.GetProperty("features").EnumerateArray().Single(x =>
            x.GetProperty("key").GetString() == ElectricalFeatures.Dispatch).GetProperty("enabled").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync(url + "/edition")).StatusCode);
        foreach (var endpoint in new[] { url + "/dispatch?date=2030-03-31", url + "/technicians", detail + "/report", detail + "/invoices",
                     detail + "/inspection", detail + "/inspection-publication", detail + "/work-photos" })
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(endpoint)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await technician.GetAsync(detail)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(admin, detail + "/commands",
            new { action = "assign", technicianId = tech }, revision: 1)).StatusCode);
        // Give this anonymous intake its own limiter store while keeping the production policy active.
        await using var intakeHost = lab.IsolatedHost();
        using var intake = intakeHost.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        Assert.Equal(HttpStatusCode.Created, (await lab.Post(intake, url + "/requests", new
            { title = "ERP customer request", description = "Synthetic intake", email = "fixture@example.invalid" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(url + "/requests?view=staff")).StatusCode);

        Assert.Equal(HttpStatusCode.PreconditionFailed,
            (await SetEdition(platform, "erp-lab", 2, 2, active: false)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SetEdition(platform, "erp-lab", 2, 3, active: false)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(Lab.TenantUrl("erp-branch"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(platform, EditionPlatform + "/erp-branch/commands",
            new { action = "suspend", reason = "Synthetic tenant suspension" }, revision: 2)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SetEdition(platform, "erp-lab", 3, 4)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(Lab.TenantUrl("erp-branch"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(url)).StatusCode);

        if (Environment.GetEnvironmentVariable("TASKSERVICE_EDITION_BROWSER") is { } browser)
            await lab.RunBrowser(browser, invoice: false);
    }

    [Fact]
    public async Task ErpCustomerGrantsOnlyAuthorizeCurrentCompanyAndExplicitTenantScope()
    {
        using var platform = lab.Client("platform-admin", mfa: true);
        await CreatePortal(platform, "grant-one", "Grant Fixture One");
        await CreatePortal(platform, "grant-other", "Grant Other Company");
        Assert.Equal(HttpStatusCode.OK, (await SetEdition(platform, "grant-one", 1, 1, reference: "one", tenantReference: "001")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SetEdition(platform, "grant-other", 1, 1, reference: "one", tenantReference: "001")).StatusCode);
        await CreatePortal(platform, "grant-two", "Grant Fixture Two", "grant-one");
        Assert.Equal(HttpStatusCode.OK, (await SetEdition(platform, "grant-two", 1, 2, reference: "one", tenantReference: "002")).StatusCode);

        await using var db = lab.OpenFixtureDatabase();
        var first = await db.Tenants.SingleAsync(x => x.Slug == "grant-one");
        var second = await db.Tenants.SingleAsync(x => x.Slug == "grant-two");
        var other = await db.Tenants.SingleAsync(x => x.Slug == "grant-other");
        var customer = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var customerKey = Actor.SubjectKey(FixtureIssuer, "fixture-customer");
        foreach (var tenant in new[] { first, second, other })
        {
            // The import fixture deliberately uses the same identifiers in all three tenant scopes.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO ts.erp_customers (tenant_id,id,external_number,name)
                    VALUES ({tenant.Id},{customer},'00042','Fixture customer');
                INSERT INTO ts.erp_contacts (tenant_id,customer_id,id,external_id,name,email)
                    VALUES ({tenant.Id},{customer},{contact},'contact-1','Fixture contact','contact@example.invalid');
                INSERT INTO ts.erp_customer_grants (company_id,tenant_id,customer_id,subject_key,contact_id)
                    VALUES ({tenant.CompanyId},{tenant.Id},{customer},{customerKey},{contact});
                """);
        }
        var wrongCompany = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ts.erp_customer_grants (company_id,tenant_id,customer_id,subject_key)
                VALUES ({other.CompanyId},{first.Id},{customer},{new string('a',64)});
            """));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, wrongCompany.SqlState);
        var duplicate = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ts.erp_customers (tenant_id,id,external_number,name)
                VALUES ({first.Id},{Guid.NewGuid()},'00042','Duplicate');
            """));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicate.SqlState);
        var duplicateContact = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ts.erp_contacts (tenant_id,customer_id,id,external_id,name)
                VALUES ({first.Id},{customer},{Guid.NewGuid()},'contact-1','Duplicate');
            """));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicateContact.SqlState);

        var principal = CustomerPrincipal("fixture-customer");
        await using var runtime = new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(lab.Runtime).Options);
        var ct = CancellationToken.None;
        Assert.Empty(await runtime.Set<ErpCustomerGrant>().ToListAsync());
        Assert.Empty(await runtime.Set<ErpInstallation>().ToListAsync());
        await using (await runtime.ForTenant(first.Id, ct))
        {
            Assert.True(await ErpCustomerAccess.IsGranted(runtime, first, first.CompanyId, customer, principal, ct));
            Assert.False(await ErpCustomerAccess.IsGranted(runtime, second, first.CompanyId, customer, principal, ct));
            Assert.False(await ErpCustomerAccess.IsGranted(runtime, first, first.CompanyId, customer, CustomerPrincipal("same-email"), ct));
            Assert.Single(await runtime.Set<ErpCustomer>().ToListAsync());
        }
        await using (await runtime.ForTenant(second.Id, ct))
        {
            Assert.True(await ErpCustomerAccess.IsGranted(runtime, second, first.CompanyId, customer, principal, ct));
            Assert.False(await ErpCustomerAccess.IsGranted(runtime, other, first.CompanyId, customer, principal, ct));
        }
        await using (await runtime.ForTenant(other.Id, ct))
            Assert.False(await ErpCustomerAccess.IsGranted(runtime, other, first.CompanyId, customer, principal, ct));

        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE ts.erp_customer_grants SET revoked_at=now() WHERE tenant_id={first.Id}");
        await using (await runtime.ForTenant(first.Id, ct))
            Assert.False(await ErpCustomerAccess.IsGranted(runtime, first, first.CompanyId, customer, principal, ct));

        await using var operatorDb = new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(lab.PlatformConnection).Options);
        var platformDenied = await Assert.ThrowsAsync<PostgresException>(() => operatorDb.Set<ErpContact>().CountAsync());
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, platformDenied.SqlState);
    }

    private async Task CreatePortal(HttpClient platform, string slug, string name, string? parentSlug = null) =>
        Assert.Equal(HttpStatusCode.Created, (await lab.Post(platform, EditionPlatform,
            new { slug, name, accent = "#1768aa", parentSlug }, revision: 0)).StatusCode);

    private Task<HttpResponseMessage> SetEdition(HttpClient platform, string slug, int tenantRevision, int companyRevision,
        bool active = true, string? reference = null, string? tenantReference = null, string? key = null) =>
        lab.Post(platform, EditionPlatform + "/" + slug + "/commands", new
        {
            action = "edition",
            edition = new { edition = Editions.Erp, active, companyRevision, installationReference = reference, tenantReference }
        }, key: key, revision: tenantRevision);

    private static ClaimsPrincipal CustomerPrincipal(string subject) => new(new ClaimsIdentity(
        [new("sub", subject), new("ts:issuer", FixtureIssuer), new("ts:realm", "customer"), new("email", "contact@example.invalid")], "fixture"));
}
