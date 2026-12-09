using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace TaskService.Tests;

[CollectionDefinition(nameof(NativeWorkforceInviteTests), DisableParallelization = true)]
public sealed class NativeWorkforceInviteCollection { }

[Collection(nameof(NativeWorkforceInviteTests))]
public sealed class NativeWorkforceInviteTests(Lab lab) : IClassFixture<Lab>
{
    [Fact]
    public async Task NativeAdminAndTechnicianCanEnrollFromTheirInvitations()
    {
        const string password = "Synthetic-Invited-Workforce-Only!";
        const string slug = "native-invite-test";
        const string operatorEmail = "operator@example.invalid";
        const string adminEmail = "invited-admin@example.invalid";
        const string technicianEmail = "invited-technician@example.invalid";
        var company = "/api/v1/platform/companies/" + slug;
        var team = Lab.TenantUrl(slug) + "/team";
        using var environment = new TestEnvironment(new()
        {
            ["Identity__Mode"] = "native", ["Demo__Enabled"] = "true", ["Identity__DemoPasswordOnly"] = "true",
            ["Mail__DeliveryMode"] = null
        });
        await using var host = lab.IsolatedHost().WithWebHostBuilder(web => web.ConfigureServices(services =>
            services.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = IdentitySessions.Selector)));
        using var owner = Client();
        using var admin = Client();
        using var technician = Client();
        var secret = RandomNumberGenerator.GetBytes(20);
        await lab.OperateNativeAccount(host.Services, new
        {
            action = "provision", role = "platform", email = operatorEmail, password,
            totpSecretHex = Convert.ToHexString(secret)
        });
        await SignIn(owner, operatorEmail, secret, Slot());
        Assert.Equal(HttpStatusCode.Created, (await lab.Post(owner, "/api/v1/platform/companies",
            new { slug, name = "Einladungstest", accent = "#1064e8" }, revision: 0)).StatusCode);
        var invitation = await lab.Post(owner, company + "/setup", new { name = "Verwaltung", email = adminEmail });
        await Enroll(admin, invitation, adminEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/v1/platform/overview")).StatusCode);
        var staff = await lab.Post(admin, team + "/invitations",
            new { name = "Techniktest", email = technicianEmail, role = "technician" });
        await Enroll(technician, staff, technicianEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await technician.GetAsync(team)).StatusCode);

        var members = (await admin.GetFromJsonAsync<JsonElement>(team)).GetProperty("members").EnumerateArray();
        var member = Assert.Single(members, x => x.GetProperty("role").GetString() == "technician");
        var id = member.GetProperty("id").GetGuid();
        var revision = member.GetProperty("revision").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(admin, team + "/members/" + id + "/commands",
            new { active = false, permissions = Array.Empty<string>() }, revision: revision)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(admin, team + "/members/" + id + "/commands",
            new { active = true, permissions = Array.Empty<string>() }, revision: revision + 1)).StatusCode);
        Assert.Equal("active", (await owner.GetFromJsonAsync<JsonElement>(company + "/setup")).GetProperty("state").GetString());

        async Task Enroll(HttpClient browser, HttpResponseMessage response, string email)
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var invitationId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            var enrollment = team + "/invitations/" + invitationId + "/enrollment";
            var token = await lab.TokenFor(invitationId, host.Services);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsJsonAsync(enrollment, new { token })).StatusCode);
            var start = await lab.Post(browser, enrollment, new { token });
            Assert.Equal(HttpStatusCode.OK, start.StatusCode);
            Assert.True(start.Headers.CacheControl?.NoStore == true);
            var setup = await start.Content.ReadFromJsonAsync<JsonElement>();
            var key = setup.GetProperty("key").GetString()!;
            var bits = string.Concat(key.Select(c =>
                Convert.ToString("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(c), 2).PadLeft(5, '0')));
            var seed = Enumerable.Range(0, 20).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
            var slot = Slot();
            var confirm = new { token, challenge = setup.GetProperty("challenge").GetString(), password,
                code = NativeIdentity.CodeAt(seed, slot) };
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(browser, enrollment, confirm)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(browser, enrollment, confirm)).StatusCode);
            await SignIn(browser, email, seed, slot + 1);
        }

        async Task SignIn(HttpClient browser, string email, byte[] seed, long slot) =>
            Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(browser, "/api/v1/auth/login",
                new { email, password, workforce = true, code = NativeIdentity.CodeAt(seed, slot) })).StatusCode);

        HttpClient Client()
        {
            var browser = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
            browser.DefaultRequestHeaders.Add(IdentitySessions.ScopeHeader, IdentitySessions.WorkforceClaim);
            return browser;
        }
    }

    private static long Slot() => DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
}
