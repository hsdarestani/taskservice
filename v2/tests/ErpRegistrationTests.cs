using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using TaskService.Database;
using Xunit;

namespace TaskService.Tests;

public sealed partial class PlatformTests
{
    private const string ManagementApi = "/api/management/v1/companies";
    private const string ErpApi = "/api/erp/v1";
    private const string ErpIssuer = "https://erp-fixture.example.invalid";

    [Fact]
    public async Task ErpManagementRegistrationAndTokensEnforceCompanyAndKeyBoundaries()
    {
        var (settings, managementToken) = ErpFixture();
        settings["Erp:Management:Credentials:other:Scope"] = "other-scope";
        var otherSecret = RandomNumberGenerator.GetBytes(32);
        settings["Erp:Management:Credentials:other:SecretSha256"] = Encode(SHA256.HashData(otherSecret));
        await using var host = lab.IsolatedHost().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings)));
        var clientOptions = new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") };
        using var machine = host.CreateClient(clientOptions);
        using var otherMachine = host.CreateClient(clientOptions);
        using var erp = host.CreateClient(clientOptions);
        using var platform = host.CreateClient(clientOptions);
        using var guest = host.CreateClient(clientOptions);
        machine.DefaultRequestHeaders.Authorization = new("Bearer", managementToken);
        otherMachine.DefaultRequestHeaders.Authorization = new("Bearer", "other." + Encode(otherSecret));
        platform.DefaultRequestHeaders.Add("X-Test-Subject", "platform-admin");
        platform.DefaultRequestHeaders.Add("X-Test-Mfa", "1");
        Assert.Equal(HttpStatusCode.Unauthorized, (await platform.GetAsync(ManagementApi)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await machine.GetAsync("/api/v1/platform/overview")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync("/api/v1/platform/erp/companies")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await platform.PostAsJsonAsync("/api/v1/platform/erp/companies/" + Guid.NewGuid() + "/state",
            new { active = true, revision = 1, reason = "Missing CSRF" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await machine.GetAsync(ErpApi + "/tenants")).StatusCode);

        var company = await CreateErpFixtureCompany(machine, "erp-test-company");
        var other = await CreateErpFixtureCompany(otherMachine, "erp-test-company");
        Assert.NotEqual(company, other);
        var companyPath = ManagementApi + "/" + company;
        Assert.Equal(HttpStatusCode.NotFound, (await otherMachine.GetAsync(companyPath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherMachine.PostAsJsonAsync(companyPath + "/state",
            new { active = true, revision = 1, reason = "Wrong management scope" })).StatusCode);
        var list = await ReadErpJson(await machine.GetAsync(ManagementApi), HttpStatusCode.OK);
        Assert.Equal(company, Assert.Single(list.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await machine.PostAsJsonAsync(companyPath + "/enrollments",
            new { installationReference = "installer", replaceKey = false })).StatusCode);
        var statePath = companyPath + "/state";
        Assert.Equal(HttpStatusCode.OK, (await SetErpFixtureState(machine, statePath, true, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await SetErpFixtureState(machine, statePath, false, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SetErpFixtureState(otherMachine, ManagementApi + "/" + other + "/state", true, 1)).StatusCode);

        var firstCode = await Enrollment(machine, companyPath, "installer");
        var installation = firstCode.GetProperty("installationId").GetGuid();
        var unsafeCode = firstCode.GetProperty("code").GetString()!;
        var installationPath = companyPath + "/installations/" + installation;
        Assert.Equal(HttpStatusCode.NoContent, (await machine.PostAsync(installationPath + "/revoke-code", null)).StatusCode);
        using var privateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Equal(HttpStatusCode.Unauthorized, (await erp.PostAsJsonAsync(ErpApi + "/register",
            Registration(company, "installer", unsafeCode, privateKey))).StatusCode);
        var expiredCode = (await Enrollment(machine, companyPath, "installer")).GetProperty("code").GetString()!;
        await using var fixture = lab.OpenFixtureDatabase();
        await fixture.Set<ErpInstallationCredential>().Where(key => key.InstallationId == installation)
            .ExecuteUpdateAsync(set => set.SetProperty(key => key.CodeExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await erp.PostAsJsonAsync(ErpApi + "/register",
            Registration(company, "installer", expiredCode, privateKey))).StatusCode);
        var supersededCode = (await Enrollment(machine, companyPath, "installer")).GetProperty("code").GetString()!;
        var code = (await Enrollment(machine, companyPath, "installer")).GetProperty("code").GetString()!;
        Assert.Equal(HttpStatusCode.Unauthorized, (await erp.PostAsJsonAsync(ErpApi + "/register",
            Registration(company, "installer", supersededCode, privateKey))).StatusCode);
        await Enrollment(otherMachine, ManagementApi + "/" + other, "installer");
        Assert.Equal(HttpStatusCode.Unauthorized, (await erp.PostAsJsonAsync(ErpApi + "/register",
            Registration(other, "installer", code, privateKey))).StatusCode);
        using var wrongCurve = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await erp.PostAsJsonAsync(ErpApi + "/register",
            Registration(company, "installer", code, wrongCurve))).StatusCode);
        var payload = Registration(company, "installer", code, privateKey);
        var attempts = await Task.WhenAll(erp.PostAsJsonAsync(ErpApi + "/register", payload), erp.PostAsJsonAsync(ErpApi + "/register", payload));
        Assert.Single(attempts, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(attempts, response => response.StatusCode == HttpStatusCode.Unauthorized);
        Assert.Equal(installation, (await ReadErpJson(attempts.Single(r => r.IsSuccessStatusCode), HttpStatusCode.OK))
            .GetProperty("installationId").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await machine.PostAsJsonAsync(companyPath + "/enrollments",
            new { installationReference = "installer", replaceKey = false })).StatusCode);

        using var nextKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var invalid in new[] { SignedProof(installation, nextKey), SignedProof(installation, privateKey, now - 61),
                     SignedProof(installation, privateKey, now + 31), SignedProof(installation, privateKey, issuer: "https://other.invalid") })
            Assert.Equal(HttpStatusCode.Unauthorized, (await erp.PostAsJsonAsync(ErpApi + "/token", invalid)).StatusCode);
        var proof = SignedProof(installation, privateKey);
        var proofs = await Task.WhenAll(erp.PostAsJsonAsync(ErpApi + "/token", proof), erp.PostAsJsonAsync(ErpApi + "/token", proof));
        Assert.Single(proofs, response => response.StatusCode == HttpStatusCode.Unauthorized);
        var token = await ReadErpJson(Assert.Single(proofs, response => response.IsSuccessStatusCode), HttpStatusCode.OK);
        Assert.Equal(300, token.GetProperty("expiresIn").GetInt32());
        Assert.Equal(ErpAuthentication.AccessScopes, token.GetProperty("scope").GetString());
        erp.DefaultRequestHeaders.Authorization = new("Bearer", token.GetProperty("accessToken").GetString());
        using var bearer = host.CreateClient(clientOptions);
        Assert.Equal(HttpStatusCode.Unauthorized, (await erp.GetAsync(ManagementApi)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await erp.GetAsync("/api/v1/platform/overview")).StatusCode);
        var signingKey = new SymmetricSecurityKey(WebEncoders.Base64UrlDecode(settings["Erp:AccessTokenKey"]!));
        var expires = DateTime.UtcNow.AddMinutes(5);
        foreach (var rejected in new (string Issuer, string Audience, DateTime Expires, string Scope, HttpStatusCode Status)[] {
            ("https://wrong.invalid", ErpIssuer + ErpApi, expires, "tenants:manage", HttpStatusCode.Unauthorized),
            (ErpIssuer, "https://wrong.invalid", expires, "tenants:manage", HttpStatusCode.Unauthorized),
            (ErpIssuer, ErpIssuer + ErpApi, DateTime.UtcNow.AddSeconds(-1), "tenants:manage", HttpStatusCode.Unauthorized),
            (ErpIssuer, ErpIssuer + ErpApi, expires, "tenants:unrelated", HttpStatusCode.Forbidden) })
        {
            bearer.DefaultRequestHeaders.Authorization = new("Bearer", new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = rejected.Issuer, Audience = rejected.Audience, Expires = rejected.Expires,
                IssuedAt = DateTime.UtcNow.AddMinutes(-1), NotBefore = DateTime.UtcNow.AddMinutes(-1),
                TokenType = "taskservice-erp-at+jwt", SigningCredentials = new(signingKey, SecurityAlgorithms.HmacSha256),
                Claims = new Dictionary<string, object> { ["sub"] = installation, ["company_id"] = company,
                    ["key_version"] = 1, ["company_revision"] = 2, ["scope"] = rejected.Scope }
            }));
            Assert.Equal(rejected.Status, (await bearer.GetAsync(ErpApi + "/tenants")).StatusCode);
        }

        var tenant = new { externalReference = "001", slug = "erp-register-fixture", name = "ERP Provisioning Fixture", accent = "#123456" };
        var provisions = await Task.WhenAll(erp.PostAsJsonAsync(ErpApi + "/tenants", tenant), erp.PostAsJsonAsync(ErpApi + "/tenants", tenant));
        var tenantId = (await ReadErpJson(Assert.Single(provisions, r => r.StatusCode == HttpStatusCode.Created), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        Assert.Equal(tenantId, (await ReadErpJson(Assert.Single(provisions, r => r.StatusCode == HttpStatusCode.OK), HttpStatusCode.OK))
            .GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await erp.PostAsJsonAsync(ErpApi + "/tenants",
            new { externalReference = "002", slug = "other", tenant.name, tenant.accent })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await erp.GetAsync(ErpApi + "/tenants/" + lab.TenantB)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await erp.PatchAsJsonAsync(ErpApi + "/tenants/" + lab.TenantB,
            new { tenant.name, tenant.accent, revision = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await erp.PatchAsJsonAsync(ErpApi + "/tenants/" + tenantId,
            new { name = "Updated ERP Portal", tenant.accent, revision = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await erp.PatchAsJsonAsync(ErpApi + "/tenants/" + tenantId,
            new { tenant.name, tenant.accent, revision = 1 })).StatusCode);
        var siblingEnrollment = await Enrollment(machine, companyPath, "sibling-installer");
        var sibling = siblingEnrollment.GetProperty("installationId").GetGuid();
        using var siblingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Equal(HttpStatusCode.OK, (await bearer.PostAsJsonAsync(ErpApi + "/register",
            Registration(company, "sibling-installer", siblingEnrollment.GetProperty("code").GetString()!, siblingKey))).StatusCode);
        var siblingToken = await ReadErpJson(await bearer.PostAsJsonAsync(ErpApi + "/token", SignedProof(sibling, siblingKey)), HttpStatusCode.OK);
        bearer.DefaultRequestHeaders.Authorization = new("Bearer", siblingToken.GetProperty("accessToken").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await bearer.GetAsync(ErpApi + "/tenants/" + tenantId)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await bearer.PostAsJsonAsync(ErpApi + "/tenants", new
            { tenant.externalReference, slug = "erp-register-sibling", tenant.name, tenant.accent })).StatusCode);
        var stored = await fixture.Tenants.SingleAsync(t => t.Id == tenantId);
        Assert.Equal((company, Editions.Erp), (stored.CompanyId, stored.Company.Edition));
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(Lab.TenantUrl(tenant.slug))).StatusCode);
        using var standaloneAdmin = lab.Client("admin-a", mfa: true);
        Assert.Equal(HttpStatusCode.OK, (await standaloneAdmin.GetAsync(lab.Base() + "/dispatch?date=2030-03-31")).StatusCode);
        await using var runtime = new NpgsqlConnection(lab.Runtime);
        await runtime.OpenAsync();
        var blocked = await Assert.ThrowsAsync<PostgresException>(() => Lab.Read<long>(runtime, "SELECT count(*) FROM ts.erp_installation_credentials"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, blocked.SqlState);

        Assert.Equal(HttpStatusCode.OK, (await SetErpFixtureState(machine, statePath, false, 2)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await erp.GetAsync(ErpApi + "/tenants")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await erp.PostAsJsonAsync(ErpApi + "/token", SignedProof(installation, privateKey))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(Lab.TenantUrl(tenant.slug))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SetErpFixtureState(machine, statePath, true, 3)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await erp.GetAsync(ErpApi + "/tenants")).StatusCode);
        var currentToken = await ReadErpJson(await erp.PostAsJsonAsync(ErpApi + "/token", SignedProof(installation, privateKey)), HttpStatusCode.OK);
        erp.DefaultRequestHeaders.Authorization = new("Bearer", currentToken.GetProperty("accessToken").GetString());
        var rotation = (await Enrollment(machine, companyPath, "installer", replaceKey: true)).GetProperty("code").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await erp.GetAsync(ErpApi + "/tenants")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await erp.PostAsJsonAsync(ErpApi + "/register", Registration(company, "installer", rotation, privateKey))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await erp.PostAsJsonAsync(ErpApi + "/register", Registration(company, "installer", rotation, nextKey))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await erp.GetAsync(ErpApi + "/tenants")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await erp.PostAsJsonAsync(ErpApi + "/token", SignedProof(installation, privateKey))).StatusCode);
        var nextToken = await ReadErpJson(await erp.PostAsJsonAsync(ErpApi + "/token", SignedProof(installation, nextKey)), HttpStatusCode.OK);
        erp.DefaultRequestHeaders.Authorization = new("Bearer", nextToken.GetProperty("accessToken").GetString());
        Assert.Equal(HttpStatusCode.OK, (await erp.GetAsync(ErpApi + "/tenants/" + tenantId)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await machine.PostAsync(installationPath + "/revoke", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await erp.GetAsync(ErpApi + "/tenants")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await erp.PostAsJsonAsync(ErpApi + "/token", SignedProof(installation, nextKey))).StatusCode);
        var audit = await ReadErpJson(await platform.GetAsync("/api/v1/platform/audit"), HttpStatusCode.OK);
        var actions = audit.GetProperty("items").EnumerateArray()
            .Where(item => item.GetProperty("companyId").ValueKind == JsonValueKind.String && item.GetProperty("companyId").GetGuid() == company)
            .Select(item => item.GetProperty("action").GetString()).ToArray();
        Assert.Contains("erp.code.regenerate", actions);
        Assert.Contains("erp.company.suspend", actions);
        Assert.Contains("erp.installation.revoke", actions);
    }

    [Fact]
    public async Task ErpProofRateLimitRemainsActive()
    {
        var (settings, _) = ErpFixture();
        await using var host = lab.IsolatedHost().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings)));
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var badProof = SignedProof(Guid.Empty, key);
        for (var attempt = 0; attempt < 60; attempt++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(ErpApi + "/token", badProof)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync(ErpApi + "/token", badProof)).StatusCode);
    }

    [Fact]
    public async Task ErpConnectorAndAdministrationBrowser()
    {
        if (Environment.GetEnvironmentVariable("TASKSERVICE_ERP_BROWSER") is not { } browser) return;
        var (settings, managementToken) = ErpFixture();
        await lab.RunBrowser(browser, invoice: false, appSettings: settings, browserInputs: new()
        {
            ["TASKSERVICE_ERP_ISSUER"] = ErpIssuer, ["TASKSERVICE_ERP_MANAGEMENT_TOKEN"] = managementToken
        }, exposeTestCertificate: true);
    }

    private static (Dictionary<string, string?> Settings, string ManagementToken) ErpFixture()
    {
        var secret = RandomNumberGenerator.GetBytes(32);
        return (new()
        {
            ["Erp:Enabled"] = "true", ["Erp:Issuer"] = ErpIssuer,
            ["Erp:AccessTokenKey"] = Encode(RandomNumberGenerator.GetBytes(32)),
            ["Erp:Management:Credentials:fixture:Scope"] = "fixture-" + Guid.NewGuid().ToString("N"),
            ["Erp:Management:Credentials:fixture:SecretSha256"] = Encode(SHA256.HashData(secret))
        }, "fixture." + Encode(secret));
    }

    private static async Task<Guid> CreateErpFixtureCompany(HttpClient client, string externalReference) =>
        (await ReadErpJson(await client.PostAsJsonAsync(ManagementApi, new { externalReference }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private static Task<HttpResponseMessage> SetErpFixtureState(HttpClient client, string path, bool active, int revision) =>
        client.PostAsJsonAsync(path, new { active, revision, reason = "Synthetic lifecycle check" });

    private static async Task<JsonElement> Enrollment(HttpClient client, string companyPath, string installationReference, bool replaceKey = false) =>
        await ReadErpJson(await client.PostAsJsonAsync(companyPath + "/enrollments", new { installationReference, replaceKey }), HttpStatusCode.OK);

    private static async Task<JsonElement> ReadErpJson(HttpResponseMessage response, HttpStatusCode status)
    {
        using (response)
        {
            Assert.Equal(status, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
    }

    private static object Registration(Guid companyId, string installationReference, string code, ECDsa key) =>
        new { companyId, installationReference, code, publicKey = Encode(key.ExportSubjectPublicKeyInfo()) };

    private static object SignedProof(Guid installationId, ECDsa key, long? proofTime = null, string issuer = ErpIssuer)
    {
        var timestamp = proofTime ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var nonce = Encode(RandomNumberGenerator.GetBytes(32));
        var text = string.Create(CultureInfo.InvariantCulture, $"taskservice-erp-proof-v1\n{issuer}/api/erp/v1/token\n{installationId:D}\n{timestamp}\n{nonce}");
        var signature = Encode(key.SignData(Encoding.UTF8.GetBytes(text), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        return new { installationId, timestamp, nonce, signature };
    }

    private static string Encode(byte[] data) => WebEncoders.Base64UrlEncode(data);
}
