using System.Buffers.Binary;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using TaskService.Database;
using TaskService.Samples;
using Xunit;
using Xunit.Abstractions;

namespace TaskService.Tests;

public sealed partial class PlatformTests(Lab lab, ITestOutputHelper output) : IClassFixture<Lab>
{
    [Fact]
    public async Task SyntheticOperationsRetainTenantBoundariesDuringConcurrentReads()
    {
        using var environment = Lab.PreserveConnectionEnvironment();
        await using var isolated = new Lab();
        await isolated.InitializeAsync();
        await using var db = isolated.OpenFixtureDatabase();
        var own = await isolated.Insert("assigned", isolated.TechA);
        var foreign = await isolated.Insert("verified", tenant: isolated.TenantB);
        var created = DateTimeOffset.UtcNow;
        db.Requests.AddRange(new[] { isolated.TenantA, isolated.TenantB }.SelectMany(tenant =>
            Enumerable.Range(1, 512).Select(index => new ServiceRequest
            {
                TenantId = tenant, Id = Guid.NewGuid(), Title = $"Synthetic switchboard {index}",
                Description = "Operational read-load fixture", ContactEmail = "load@example.invalid",
                Priority = "urgent", State = "verified", CreatedAt = created.AddMinutes(-index)
            })));
        await db.SaveChangesAsync();

        using var company = isolated.Client("admin-a", mfa: true);
        using var technician = isolated.Client("tech-a");
        using var customer = isolated.Client("customer-a", customerRealm: true);
        const int sessions = 18;
        const int cycles = 4;
        const int chatConnections = 8;
        var room = isolated.Base() + "/rooms/internal?requestId=" + own;
        using var initial = await isolated.Post(company, room, new { body = "Synthetic load baseline" });
        Assert.Equal(HttpStatusCode.Created, initial.StatusCode);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var hubs = Enumerable.Range(0, chatConnections).Select(_ => isolated.ChatConnection("tech-a")).ToArray();
        var streams = new List<IAsyncEnumerator<long>>();
        var timings = new System.Collections.Concurrent.ConcurrentBag<double>();
        var elapsed = new Stopwatch();
        try
        {
            await Task.WhenAll(hubs.Select(hub => hub.StartAsync(deadline.Token)));
            streams.AddRange(hubs.Select(hub => hub.StreamAsync<long>("Watch", "lab", "internal", own, 0L, deadline.Token)
                .GetAsyncEnumerator(deadline.Token)));
            Assert.All(await Task.WhenAll(streams.Select(stream => stream.MoveNextAsync().AsTask())), value => Assert.True(value));
            var baseline = Assert.Single(streams.Select(stream => stream.Current).Distinct());
            var notifications = Task.WhenAll(streams.Select(stream => stream.MoveNextAsync().AsTask()));
            elapsed.Start();
            var reads = Parallel.ForEachAsync(Enumerable.Range(0, sessions), new ParallelOptions
            {
                MaxDegreeOfParallelism = sessions, CancellationToken = deadline.Token
            }, ReadAsRole);
            using var next = await isolated.Post(company, room, new { body = "Synthetic load broadcast" });
            Assert.Equal(HttpStatusCode.Created, next.StatusCode);
            await reads;
            elapsed.Stop();
            Assert.All(await notifications, value => Assert.True(value));
            Assert.True(Assert.Single(streams.Select(stream => stream.Current).Distinct()) > baseline);
        }
        finally
        {
            await deadline.CancelAsync();
            foreach (var stream in streams) await stream.DisposeAsync();
            foreach (var hub in hubs) await hub.DisposeAsync();
        }
        Assert.Equal(sessions * cycles, timings.Count);
        var ordered = timings.Order().ToArray();
        var p95 = ordered[(int)Math.Ceiling(ordered.Length * 0.95) - 1];
        output.WriteLine($"Synthetic read load: {ordered.Length} role cycles, {sessions} concurrent sessions, " +
            $"{chatConnections} active chat streams, 1024 seeded requests. " +
            $"Elapsed {elapsed.Elapsed.TotalSeconds:F2}s; median {ordered[ordered.Length / 2]:F1}ms; p95 {p95:F1}ms.");

        async ValueTask ReadAsRole(int index, CancellationToken ct)
        {
            for (var cycle = 0; cycle < cycles; cycle++)
            {
                var started = Stopwatch.GetTimestamp();
                switch (index % 3)
                {
                    case 0:
                        var queue = await company.GetFromJsonAsync<JsonElement>(isolated.Base() + "/requests?view=staff&queue=priority&q=switchboard", ct);
                        Assert.Equal(50, queue.GetProperty("items").GetArrayLength());
                        Assert.True(queue.GetProperty("nextCursor").TryGetGuid(out _));
                        break;
                    case 1:
                        var jobs = await technician.GetFromJsonAsync<JsonElement>(isolated.Base() + "/requests?view=staff", ct);
                        Assert.Contains(jobs.GetProperty("items").EnumerateArray(), job => job.GetProperty("id").GetGuid() == own);
                        Assert.DoesNotContain(jobs.GetProperty("items").EnumerateArray(), job => job.GetProperty("id").GetGuid() == foreign);
                        break;
                    default:
                        using (var accessible = await customer.GetAsync(isolated.Request(own), ct))
                            Assert.Equal(HttpStatusCode.OK, accessible.StatusCode);
                        using (var denied = await customer.GetAsync(isolated.Request(foreign), ct))
                            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
                        break;
                }
                timings.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }
    }

    [Fact]
    public async Task SyntheticOperationsKeepConcurrentPrioritizationIdempotentAndScoped()
    {
        using var environment = Lab.PreserveConnectionEnvironment();
        await using var isolated = new Lab();
        await isolated.InitializeAsync();
        const int sessions = 8;
        var requests = new Guid[sessions];
        for (var index = 0; index < requests.Length; index++)
            requests[index] = await isolated.Insert("assigned", isolated.TechA);
        var foreign = await isolated.Insert("verified", tenant: isolated.TenantB);
        var timings = new System.Collections.Concurrent.ConcurrentBag<double>();
        var elapsed = Stopwatch.StartNew();
        var priority = new { action = "set_priority", priority = "urgent" };

        await Parallel.ForEachAsync(requests, new ParallelOptions { MaxDegreeOfParallelism = sessions }, async (request, _) =>
        {
            using var company = isolated.Client("admin-a", mfa: true);
            using var session = await company.GetAsync("/api/v1/session");
            session.EnsureSuccessStatusCode();
            var commands = isolated.Request(request) + "/commands";
            var key = Guid.NewGuid().ToString();
            await Task.WhenAll(Submit(company, commands, key, HttpStatusCode.OK), Submit(company, commands, key, HttpStatusCode.OK));
            await Submit(company, commands, Guid.NewGuid().ToString(), HttpStatusCode.PreconditionFailed);
            await Submit(company, isolated.Request(foreign) + "/commands", Guid.NewGuid().ToString(), HttpStatusCode.NotFound);
        });
        elapsed.Stop();

        await using var db = isolated.OpenFixtureDatabase();
        var revised = await db.Requests.Where(row => row.TenantId == isolated.TenantA && requests.Contains(row.Id))
            .ToArrayAsync();
        Assert.Equal(sessions, revised.Length);
        Assert.All(revised, row => { Assert.Equal("urgent", row.Priority); Assert.Equal(2, row.Revision); });
        Assert.Equal(1, (await db.Requests.FindAsync(isolated.TenantB, foreign))!.Revision);
        var audited = await db.Audit.Where(row => row.TenantId == isolated.TenantA &&
            requests.Contains(row.ObjectId) && row.Action == "request.priority.urgent")
            .Select(row => row.ObjectId).ToArrayAsync();
        Assert.Equal(requests.Order(), audited.Order());

        var ordered = timings.Order().ToArray();
        Assert.Equal(4 * sessions, ordered.Length);
        output.WriteLine($"Synthetic write load: {ordered.Length} commands from {sessions} concurrent sessions, " +
            $"{elapsed.Elapsed.TotalSeconds:F2}s elapsed, p95 {ordered[(int)Math.Ceiling(ordered.Length * .95) - 1]:F1}ms.");

        async Task Submit(HttpClient company, string endpoint, string key, HttpStatusCode expected)
        {
            var started = Stopwatch.GetTimestamp();
            using var response = await isolated.Post(company, endpoint, priority, key, revision: 1);
            Assert.Equal(expected, response.StatusCode);
            timings.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    [Fact]
    public void WorkerMetricsRecordFirstAttemptDelayAndOnlyOperationalTags()
    {
        using var services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        using var listener = new MeterListener();
        var delays = new List<double>();
        var outcomes = new List<string>();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Meter.Name == ReleaseGate.MeterName && instrument.Name.StartsWith("taskservice.worker.", StringComparison.Ordinal))
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((_, value, tags, _) =>
        {
            Assert.Equal(new[] { new KeyValuePair<string, object?>("queue", "invoice_scan") }, tags.ToArray());
            delays.Add(value);
        });
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            Assert.Equal(1, value);
            Assert.Equal(new[] { "queue", "outcome" }, tags.ToArray().Select(tag => tag.Key));
            Assert.Equal("invoice_scan", tags[0].Value);
            outcomes.Add(Assert.IsType<string>(tags[1].Value));
        });
        listener.Start();
        var metrics = new WorkerJobMetrics(services.GetRequiredService<IMeterFactory>());
        var due = DateTimeOffset.UtcNow;
        var job = new Outbox(Guid.NewGuid(), Guid.NewGuid(), "invoice_scan", "fixture bytes omitted", due) { Attempts = 1 };
        metrics.Record(job, due, due.AddSeconds(3));
        metrics.Record(job with { Attempts = 2, CompletedAt = due.AddSeconds(8) }, due, due.AddSeconds(7), quarantined: true);
        metrics.Record(job with { Attempts = 2, DeadAt = due.AddSeconds(8) }, due, due.AddSeconds(7));
        metrics.Record(job with { Attempts = 2, CompletedAt = due.AddSeconds(8) }, due, due.AddSeconds(7));
        Assert.Equal(new[] { 3d }, delays);
        Assert.Equal(new[] { "retry", "quarantined", "dead_letter", "completed" }, outcomes);
    }

    [Fact]
    public async Task DatabaseIsolationFailsClosedAndRolesCannotOverrideTenant()
    {
        await using var db = new NpgsqlConnection(lab.Runtime);
        await db.OpenAsync();
        Assert.Equal(0L, await Lab.Read<long>(db, "select count(*) from ts.requests"));
        await using (var tx = await db.BeginTransactionAsync())
        {
            await Lab.Scope(db, lab.TenantA);
            Assert.Equal(0L, await Lab.Read<long>(db, $"select count(*) from ts.requests where tenant_id='{lab.TenantB}'"));
            Assert.True(await Lab.Read<long>(db, "select count(*) from ts.requests") > 0);
            var ex = await Assert.ThrowsAsync<PostgresException>(() => Lab.Execute(db, $"""
                INSERT INTO ts.requests (tenant_id,id,title,description,contact_email,state,revision,created_at)
                VALUES ('{lab.TenantB}',gen_random_uuid(),'cross','test','qa@example.invalid','received',1,now())
                """));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
            await tx.RollbackAsync();
        }
        Assert.Equal(0L, await Lab.Read<long>(db, "select count(*) from ts.requests"));
        Assert.False(await Lab.Read<bool>(db, "select rolbypassrls or rolsuper from pg_roles where rolname=current_user"));
    }

    [Fact]
    public async Task RejectsOtherCompanyOtherCustomerAndUnassignedTechnician()
    {
        using var customer = lab.Client("customer-a");
        using var wrongCustomer = lab.Client("nobody");
        using var technician = lab.Client("tech-a");
        using var admin = lab.Client("admin-a", mfa: true);
        using var plainAdmin = lab.Client("admin-a");
        Assert.Equal(HttpStatusCode.OK, (await customer.GetAsync(lab.Request(lab.FixtureA))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await customer.GetAsync(lab.Base() + "/requests?cursor=" + Guid.Empty)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await wrongCustomer.GetAsync(lab.Request(lab.FixtureA))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await technician.GetAsync(lab.Request(lab.FixtureA))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(lab.Request(lab.FixtureB, "other"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await plainAdmin.GetAsync(lab.Base() + "/technicians")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(lab.Base() + "/technicians")).StatusCode);
    }

    [Fact]
    public async Task WorkEvidenceRequiresAssignmentAndStaysPrivateAfterScanning()
    {
        using var technician = lab.Client("tech-a");
        using var otherTech = lab.Client("tech-chat");
        using var company = lab.Client("admin-a", mfa: true);
        using var customer = lab.Client("customer-a");
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+lpb8AAAAASUVORK5CYII=");
        var input = new NewRequestPhoto("image/png", png);
        var requestId = await lab.Insert("in_progress", lab.TechA);
        var path = lab.Base() + "/requests/" + requestId;
        var upload = path + "/work-photos";
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(company, upload, input)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(customer, upload, input)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(otherTech, upload, input)).StatusCode);
        var early = await lab.Insert("assigned", lab.TechA);
        Assert.Equal(HttpStatusCode.Conflict,
            (await lab.Post(technician, lab.Base() + "/requests/" + early + "/work-photos", input)).StatusCode);

        var key = Guid.NewGuid().ToString();
        var issued = await lab.Post(technician, upload, input, key);
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
        var photo = (await issued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(await issued.Content.ReadAsStringAsync(),
            await (await lab.Post(technician, upload, input, key)).Content.ReadAsStringAsync());
        var download = path + "/photos/" + photo;
        Assert.Equal(HttpStatusCode.NotFound, (await technician.GetAsync(download)).StatusCode);
        for (var attempt = 0; attempt < 20 && (await technician.GetAsync(download)).StatusCode == HttpStatusCode.NotFound; attempt++)
            await lab.ProcessPhoto(Lab.LocalClamAv() ?? new FixtureInvoiceScanner(clean: true));
        Assert.Equal(png, await technician.GetByteArrayAsync(download));
        Assert.Equal(png, await company.GetByteArrayAsync(download));
        Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync(download)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherTech.GetAsync(download)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync(upload)).StatusCode);
        Assert.Empty((await company.GetFromJsonAsync<JsonElement>(path)).GetProperty("photos").EnumerateArray());
        Assert.Single((await company.GetFromJsonAsync<JsonElement>(upload)).GetProperty("items").EnumerateArray());

        // A runtime connection without the explicit per-request context only sees intake evidence.
        await using var db = new NpgsqlConnection(lab.Runtime);
        await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync();
        await Lab.Scope(db, lab.TenantA);
        Assert.Equal(0L, await Lab.Read<long>(db, $"select count(*) from ts.request_photos where id='{photo}'"));
        Assert.Equal(0L, await Lab.Read<long>(db, $"select count(*) from ts.request_photo_files where id='{photo}'"));
    }

    [Fact]
    public async Task GuestClaimBindsOnlyOneRequestToAuthenticatedSubject()
    {
        using var guest = lab.Client();
        using var customer = lab.Client("claimant");
        using var wrongCustomer = lab.Client("customer-a");
        var submitted = await lab.Submit(guest, "Arbeitsauftrag");
        Assert.Equal(HttpStatusCode.Created, submitted.StatusCode);
        var id = (await submitted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var token = await lab.TokenFor(id);
        var missing = await lab.Post(customer, lab.Request(id) + "/claim", new { token = new string('0', 64) });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await lab.Post(customer, lab.Request(id) + "/claim", new { token })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await lab.Post(wrongCustomer, lab.Request(id) + "/claim", new { token })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await customer.GetAsync(lab.Request(id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await wrongCustomer.GetAsync(lab.Request(id))).StatusCode);
    }

    [Fact]
    public async Task RequestPhotosAreTransactionalQuarantinedAndPrivateAfterScan()
    {
        await using var guestHost = lab.IsolatedHost();
        using var guest = guestHost.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        using var owner = guestHost.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        owner.DefaultRequestHeaders.Add("X-Test-Subject", "photo-owner");
        using var stranger = lab.Client("photo-stranger");
        using var admin = lab.Client("admin-a", mfa: true);
        var original = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+lpb8AAAAASUVORK5CYII=");
        var form = new NewRequest("Anlage prüfen", "Synthetisches Anliegen mit einem Foto.", "qa@example.invalid",
            "inspection", "Test Kunde", "+49 1234567", [new("image/png", original)]);
        var endpoint = lab.Base() + "/requests";
        var bad = await lab.Post(guest, endpoint, form with { Photos = [new("image/webp", original)] });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);

        var key = Guid.NewGuid().ToString();
        var first = await lab.Post(guest, endpoint, form, key);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var replay = await lab.Post(guest, endpoint, form, key);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await replay.Content.ReadAsStringAsync());
        var id = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var path = lab.Request(id);
        var details = await admin.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("inspection", details.GetProperty("serviceCategory").GetString());
        Assert.Equal("Test Kunde", details.GetProperty("contactName").GetString());
        var file = Assert.Single(details.GetProperty("photos").EnumerateArray());
        var download = path + "/photos/" + file.GetProperty("id").GetGuid();
        Assert.Equal("pending", file.GetProperty("scanStatus").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(download)).StatusCode);

        var token = await lab.TokenFor(id, guestHost.Services);
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(owner, path + "/claim", new { token })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(download)).StatusCode);

        await using var runtime = new NpgsqlConnection(lab.Runtime);
        await runtime.OpenAsync();
        await using (var tx = await runtime.BeginTransactionAsync())
        {
            await Lab.Scope(runtime, lab.TenantA);
            Assert.Equal(0L, await Lab.Read<long>(runtime, "select count(*) from ts.request_photo_files"));
        }
        Assert.True(await lab.ProcessPhoto(Lab.LocalClamAv() ?? new FixtureInvoiceScanner(clean: true)));
        var fetched = await owner.GetAsync(download);
        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
        Assert.Equal(original, await fetched.Content.ReadAsByteArrayAsync());
        Assert.True(fetched.Headers.CacheControl?.NoStore);
        Assert.Contains("attachment", fetched.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(download)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(lab.Request(id, "other") +
            "/photos/" + file.GetProperty("id").GetGuid())).StatusCode);

        if (Environment.GetEnvironmentVariable("TASKSERVICE_GUEST_BROWSER") is { Length: > 0 } browserScript)
            await lab.RunBrowser(browserScript, invoice: false);
    }

    [Fact]
    public async Task GuestPostIsIdempotentAndRequiresOriginAndToken()
    {
        using var guest = lab.Client();
        var key = Guid.NewGuid().ToString();
        var first = await lab.Submit(guest, "Idempotenztest", key);
        var replay = await lab.Submit(guest, "Idempotenztest", key);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await replay.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Submit(guest, "Geänderter Inhalt", key)).StatusCode);
        var uncheckedSend = await guest.PostAsJsonAsync(lab.Base() + "/requests",
            new { title = "Ungültig", description = "Ohne Token", email = "qa@example.invalid" });
        Assert.Equal(HttpStatusCode.Forbidden, uncheckedSend.StatusCode);
    }

    [Fact]
    public async Task InvitedEmployeeBindsVerifiedAddressAndCanOnlyReceiveRoleScopedPermissions()
    {
        await using var host = lab.IsolatedHost();
        HttpClient Local(string subject, string? email = null, bool verified = false, bool mfa = false)
        {
            var client = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
            client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
            if (email is not null)
                client.DefaultRequestHeaders.Add("X-Test-Email", email);
            if (verified)
                client.DefaultRequestHeaders.Add("X-Test-Email-Verified", "1");
            if (mfa)
                client.DefaultRequestHeaders.Add("X-Test-Mfa", "1");
            return client;
        }

        using var admin = Local("admin-a", mfa: true);
        using var unauthorised = Local("tech-a", mfa: true);
        using var invited = Local("invited-technician", "invited@example.invalid", verified: true);
        using var unverified = Local("unverified", "invited@example.invalid");
        using var wrong = Local("wrong-person", "another@example.invalid", verified: true);
        var root = lab.Base() + "/team";
        var draft = new { name = "Prüfpersonal", email = "invited@example.invalid", role = "technician" };
        Assert.Equal(HttpStatusCode.Forbidden, (await unauthorised.GetAsync(root)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(unauthorised, root + "/invitations", draft)).StatusCode);
        var key = Guid.NewGuid().ToString();
        var issued = await lab.Post(admin, root + "/invitations", draft, key);
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
        Assert.Equal(await issued.Content.ReadAsStringAsync(),
            await (await lab.Post(admin, root + "/invitations", draft, key)).Content.ReadAsStringAsync());
        var id = (await issued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var token = await lab.TokenFor(id, host.Services);
        var acceptance = root + "/invitations/" + id + "/accept";
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(unverified, acceptance, new { token })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(wrong, acceptance, new { token })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(invited, acceptance, new { token })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(invited, acceptance, new { token })).StatusCode);
        var directory = await admin.GetFromJsonAsync<JsonElement>(root);
        var member = directory.GetProperty("members").EnumerateArray().Single(m => m.GetProperty("name").GetString() == draft.name);
        var memberId = member.GetProperty("id").GetGuid();
        var commands = root + "/members/" + memberId + "/commands";
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(admin, commands,
            new { active = true, permissions = new[] { "invoice.approve" } }, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(admin, commands,
            new { active = true, permissions = new[] { "invoice.upload" } }, revision: 1)).StatusCode);
        var item = await lab.Insert("assigned", memberId);
        Assert.Equal(HttpStatusCode.OK, (await invited.GetAsync(lab.Request(item))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await lab.Upload(invited, lab.Request(item) + "/invoices",
            """<Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"></Invoice>"""u8.ToArray())).StatusCode);
        Assert.True(await lab.ProcessInvoice(Lab.LocalClamAv() ?? new FixtureInvoiceScanner(clean: true)));
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await lab.Post(admin, commands,
            new { active = false, permissions = Array.Empty<string>() }, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(admin, commands,
            new { active = false, permissions = Array.Empty<string>() }, revision: 2)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await invited.GetAsync(lab.Request(item))).StatusCode);
    }

    [Fact]
    public async Task PlatformIssuesOnlyTheFirstAdministratorInviteAndCannotReadInvitationRecords()
    {
        await using var host = lab.IsolatedHost();
        using var platform = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        platform.DefaultRequestHeaders.Add("X-Test-Subject", "platform-admin");
        platform.DefaultRequestHeaders.Add("X-Test-Mfa", "1");
        using var worker = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        worker.DefaultRequestHeaders.Add("X-Test-Subject", "company-initial-admin");
        worker.DefaultRequestHeaders.Add("X-Test-Email", "initial@example.invalid");
        worker.DefaultRequestHeaders.Add("X-Test-Email-Verified", "1");
        const string slug = "bootstrap-check";
        var setup = "/api/v1/platform/companies/" + slug + "/setup";
        Assert.Equal(HttpStatusCode.Created, (await lab.Post(platform, "/api/v1/platform/companies",
            new { slug, name = "Prüfunternehmen", accent = "#1064e8" }, revision: 0)).StatusCode);
        var status = await platform.GetFromJsonAsync<JsonElement>(setup);
        Assert.Equal("missing", status.GetProperty("state").GetString());
        var form = new { name = "Erstadmin Test", email = "initial@example.invalid" };
        var issued = await lab.Post(platform, setup, form);
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(platform, setup, form)).StatusCode);
        Assert.Equal("pending", (await platform.GetFromJsonAsync<JsonElement>(setup)).GetProperty("state").GetString());
        var id = (await issued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var token = await lab.TokenFor(id, host.Services);
        var accept = Lab.TenantUrl(slug) + "/team/invitations/" + id + "/accept";
        Assert.Equal(id, (await platform.GetFromJsonAsync<JsonElement>(setup)).GetProperty("pendingId").GetGuid());
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(worker, accept, new { token })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(worker, setup + "/" + id + "/revoke", new { })).StatusCode);
        var revoke = setup + "/" + id + "/revoke";
        Assert.Equal(HttpStatusCode.Forbidden, (await platform.PostAsJsonAsync(revoke, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(platform, "/api/v1/platform/companies/other/setup/" +
            id + "/revoke", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(platform, revoke, new { })).StatusCode);
        Assert.Equal("missing", (await platform.GetFromJsonAsync<JsonElement>(setup)).GetProperty("state").GetString());
        var tenant = await lab.TenantId(slug);
        Assert.True(await lab.OutboxCompleted(tenant, id));
        worker.DefaultRequestHeaders.Add("X-Test-Mfa", "1");
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(worker, accept, new { token })).StatusCode);

        var replacement = await lab.Post(platform, setup, form);
        Assert.Equal(HttpStatusCode.Created, replacement.StatusCode);
        var next = (await replacement.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.NotEqual(id, next);
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(platform, revoke, new { })).StatusCode);
        Assert.Equal(next, (await platform.GetFromJsonAsync<JsonElement>(setup)).GetProperty("pendingId").GetGuid());
        var nextToken = await lab.TokenFor(next, host.Services);
        var nextAccept = Lab.TenantUrl(slug) + "/team/invitations/" + next + "/accept";
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(worker, nextAccept, new { token = nextToken })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(platform, setup + "/" + next + "/revoke", new { })).StatusCode);
        var audit = (await platform.GetFromJsonAsync<JsonElement>("/api/v1/platform/audit")).GetProperty("items").EnumerateArray();
        Assert.Single(audit, row => row.GetProperty("slug").GetString() == slug && row.GetProperty("action").GetString() == "initial_admin_revoked");
        Assert.Equal("active", (await platform.GetFromJsonAsync<JsonElement>(setup)).GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(platform, setup, form)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await worker.GetAsync(Lab.TenantUrl(slug) + "/team")).StatusCode);
        await using var platformDb = new NpgsqlConnection(lab.PlatformConnection);
        await platformDb.OpenAsync();
        var denied = await Assert.ThrowsAsync<PostgresException>(() => Lab.Read<long>(platformDb, "select count(*) from ts.member_invites"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
    }

    [Fact]
    public async Task OidcPkceUsesSeparateCustomerAndWorkforceCookiesAndLogout()
    {
        const string issuer = "https://identity.example.invalid";
        const string clientId = "taskservice-test-client";
        using var provider = new FakeOidcProvider(issuer, clientId);
        using var environment = new TestEnvironment(new()
        {
            ["Identity__Authority"] = issuer, ["Identity__ClientId"] = clientId,
            ["Identity__ClientSecret"] = "fixture-only", ["Identity__PrivilegedAcr"] = "verified-mfa",
            ["Identity__PrivilegedAmr"] = "mfa"
        });
        await using var host = lab.IsolatedHost().WithWebHostBuilder(web =>
        {
            web.ConfigureServices(services =>
            {
                services.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = IdentitySessions.Selector);
                foreach (var scheme in new[] { OpenIdConnectDefaults.AuthenticationScheme, IdentitySessions.WorkforceOidc })
                    services.PostConfigure<OpenIdConnectOptions>(scheme, options =>
                    {
                        options.Backchannel = new HttpClient(provider, disposeHandler: false);
                        var metadata = new OpenIdConnectConfiguration
                        {
                            Issuer = issuer, AuthorizationEndpoint = issuer + "/authorize", TokenEndpoint = issuer + "/token"
                        };
                        metadata.SigningKeys.Add(provider.Key);
                        options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
                    });
            });
        });
        using var browser = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

        async Task Login(string subject, string target, bool workforce)
        {
            provider.Subject = subject;
            var query = "/api/v1/login?returnTo=" + Uri.EscapeDataString(target) + (workforce ? "&mode=workforce" : "");
            var entry = await browser.GetAsync(query);
            Assert.Equal(HttpStatusCode.Redirect, entry.StatusCode);
            Assert.Equal(issuer + "/authorize", entry.Headers.Location!.GetLeftPart(UriPartial.Path));
            var redirect = QueryHelpers.ParseQuery(entry.Headers.Location.Query);
            Assert.Equal("code", redirect["response_type"].ToString());
            Assert.Equal("S256", redirect["code_challenge_method"].ToString());
            Assert.Equal(workforce ? "verified-mfa" : "", redirect.GetValueOrDefault("acr_values").ToString());
            provider.Challenge = redirect["code_challenge"].ToString();
            provider.Nonce = redirect["nonce"].ToString();
            var callback = new Uri(redirect["redirect_uri"].ToString()).AbsolutePath;
            Assert.Equal(workforce ? "/signin-oidc-workforce" : "/signin-oidc", callback);
            var returned = await browser.PostAsync(callback, new FormUrlEncodedContent(new Dictionary<string, string>
                { ["code"] = "synthetic-signed-identity", ["state"] = redirect["state"].ToString() }));
            Assert.Equal(HttpStatusCode.Redirect, returned.StatusCode);
            Assert.Equal(target, returned.Headers.Location?.OriginalString);
            var cookie = workforce ? "__Host-taskservice-workforce=" : "__Host-taskservice=";
            Assert.Contains(returned.Headers.GetValues("Set-Cookie"), header => header.StartsWith(cookie, StringComparison.Ordinal)
                && header.Contains("secure", StringComparison.OrdinalIgnoreCase) && header.Contains("httponly", StringComparison.OrdinalIgnoreCase));
        }

        await Login("admin-a", "/unternehmen/lab/betrieb", workforce: true);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(lab.Base() + "/team?session=workforce")).StatusCode);
        provider.AddMfa = true;
        await Login("admin-a", "/unternehmen/lab/betrieb", workforce: true);
        Assert.False((await browser.GetFromJsonAsync<JsonElement>("/api/v1/session")).GetProperty("signedIn").GetBoolean());
        Assert.True((await browser.GetFromJsonAsync<JsonElement>("/api/v1/session?session=workforce")).GetProperty("signedIn").GetBoolean());
        using var team = await browser.GetAsync(lab.Base() + "/team?session=workforce");
        Assert.Equal(HttpStatusCode.OK, team.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(lab.Base() + "/team")).StatusCode);

        await Login("customer-a", "/unternehmen/lab/konto", workforce: false);
        Assert.True((await browser.GetFromJsonAsync<JsonElement>("/api/v1/session")).GetProperty("signedIn").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(lab.Request(lab.FixtureA))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(lab.Base() + "/team")).StatusCode);

        var staffSession = await browser.GetFromJsonAsync<JsonElement>("/api/v1/session?session=workforce");
        using var logout = new HttpRequestMessage(HttpMethod.Post, "/api/v1/logout");
        logout.Headers.Add("Origin", "https://localhost");
        logout.Headers.Add(IdentitySessions.ScopeHeader, "workforce");
        logout.Headers.Add("X-CSRF-Token", staffSession.GetProperty("csrfToken").GetString());
        Assert.True((await browser.SendAsync(logout)).IsSuccessStatusCode);
        Assert.False((await browser.GetFromJsonAsync<JsonElement>("/api/v1/session?session=workforce")).GetProperty("signedIn").GetBoolean());
        Assert.True((await browser.GetFromJsonAsync<JsonElement>("/api/v1/session")).GetProperty("signedIn").GetBoolean());
    }

    [Fact]
    public async Task CompanyLogoPublicationRequiresAssuranceAndServesOnlyCurrentTenantBrand()
    {
        const string image = "iVBORw0KGgoAAAANSUhEUgAAAAMAAAADCAYAAABWKLW/AAAAFUlEQVR4nGMUCZj9nwEKmBiQAAoHAEfNAgSbCjArAAAAAElFTkSuQmCC";
        const string upload = "/api/v1/platform/companies/lab/logo";
        await using var host = lab.IsolatedHost().WithWebHostBuilder(web => web.ConfigureServices(services =>
            services.AddSingleton<InvoiceScanner>(new FixtureInvoiceScanner(clean: true))));
        using var platform = Client("platform-admin", true);
        using var company = Client("admin-a", true);
        using var insufficient = Client("platform-admin", false);
        using var guest = Client();
        var body = new { action = "publish", content = image };
        var features = await platform.GetFromJsonAsync<JsonElement>("/api/v1/platform/companies/lab/features");
        var revision = features.GetProperty("revision").GetInt32();
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(company, upload, body, revision: revision)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(insufficient, upload, body, revision: revision)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await lab.Post(platform, upload, new { action = "publish", content = "invalid" }, revision: revision)).StatusCode);

        var key = Guid.NewGuid().ToString();
        var result = await lab.Post(platform, upload, body, key, revision);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        var version = (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("logoVersion").GetInt32();
        Assert.Equal(revision + 1, version);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(platform, upload, body, key, revision)).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await lab.Post(platform, upload, body, revision: revision)).StatusCode);
        var logo = lab.Base() + "/brand/logo/" + version;
        var publicAsset = await guest.GetAsync(logo);
        Assert.Equal(HttpStatusCode.OK, publicAsset.StatusCode);
        Assert.Equal("image/png", publicAsset.Content.Headers.ContentType?.MediaType);
        Assert.True(publicAsset.Headers.CacheControl?.NoStore);
        Assert.Equal(Convert.FromBase64String(image), await publicAsset.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(Lab.TenantUrl("other") + "/brand/logo/" + version)).StatusCode);
        Assert.Equal(version, (await guest.GetFromJsonAsync<JsonElement>(lab.Base())).GetProperty("logoVersion").GetInt32());

        var replaced = await lab.Post(platform, upload, body, revision: version);
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(logo)).StatusCode);
        var latest = lab.Base() + "/brand/logo/" + (version + 1);
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(latest)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(platform, upload, new { action = "remove" }, revision: version + 1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(latest)).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await guest.GetFromJsonAsync<JsonElement>(lab.Base())).GetProperty("logoVersion").ValueKind);
        return;

        HttpClient Client(string? subject = null, bool mfa = false)
        {
            var client = host.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
            if (subject is not null) client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
            if (mfa) client.DefaultRequestHeaders.Add("X-Test-Mfa", "1");
            return client;
        }
    }

    [Fact]
    public async Task CompanyWorkQueuesPreserveTenantAndWorkforceScope()
    {
        using var company = lab.Client("admin-a", mfa: true);
        using var technician = lab.Client("tech-a");
        using var customer = lab.Client("customer-a", customerRealm: true);
        var triage = await lab.Insert("verified");
        var dispatch = await lab.Insert("assigned", lab.TechA);
        var completed = await lab.Insert("completed", lab.TechA);
        var foreign = await lab.Insert("assigned", tenant: lab.TenantB);
        var url = lab.Base() + "/requests?view=staff&queue=";
        var needsReview = await Read("triage");
        Assert.Contains(triage, needsReview);
        Assert.DoesNotContain(dispatch, needsReview);
        var needsDispatch = await Read("dispatch");
        Assert.Contains(dispatch, needsDispatch);
        Assert.DoesNotContain(triage, needsDispatch);
        Assert.DoesNotContain(completed, needsDispatch);
        Assert.DoesNotContain(foreign, needsDispatch);
        Assert.Equal(HttpStatusCode.Forbidden, (await technician.GetAsync(url + "dispatch")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(url + "triage")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await company.GetAsync(url + "completed")).StatusCode);
        var request = lab.Base() + "/requests/" + dispatch;
        var body = new { action = "set_priority", priority = "urgent" };
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(technician, request + "/commands", body, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(company, request + "/commands",
            new { action = "set_priority", priority = "other" }, revision: 1)).StatusCode);
        var key = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(company, request + "/commands", body, key, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(company, request + "/commands", body, key, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await lab.Post(company, request + "/commands", body, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(company, lab.Base() + "/requests/" + completed + "/commands",
            body, revision: 1)).StatusCode);
        Assert.Contains(dispatch, await Read("priority&priority=urgent"));
        Assert.DoesNotContain(triage, await Read("priority"));
        Assert.DoesNotContain(foreign, await Read("priority"));
        Assert.Equal(HttpStatusCode.Forbidden, (await technician.GetAsync(url + "priority")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(lab.Base() + "/requests?view=mine&priority=urgent")).StatusCode);
        Assert.Equal("urgent", (await company.GetFromJsonAsync<JsonElement>(request)).GetProperty("priority").GetString());
        var assignedView = await technician.GetFromJsonAsync<JsonElement>(request);
        Assert.Equal(JsonValueKind.Null, assignedView.GetProperty("priority").ValueKind);
        Assert.False(assignedView.GetProperty("canChangePriority").GetBoolean());
        Assert.Empty(assignedView.GetProperty("history").EnumerateArray());

        async Task<Guid[]> Read(string queue) =>
            (await company.GetFromJsonAsync<JsonElement>(url + queue + "&q=Testvorgang"))
                .GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToArray();
    }

    [Fact]
    public async Task NativeDemoProtectsOwnershipSessionsAndPrivilegedTotp()
    {
        const string password = "TaskService-Test-Only-28!";
        const string email = "demo-owner@example.invalid";
        const string platformEmail = "demo-platform@taskservice-demo.invalid";
        var secret = RandomNumberGenerator.GetBytes(20);
        using var environment = new TestEnvironment(new()
        {
            ["Identity__Mode"] = "native", ["Demo__Enabled"] = "true", ["Identity__DemoPasswordOnly"] = "true",
            ["Mail__DeliveryMode"] = "disabled"
        });
        await using var host = lab.IsolatedHost().WithWebHostBuilder(web => web.ConfigureServices(services =>
            services.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = IdentitySessions.Selector)));
        using var browser = Client();
        using var stranger = Client();
        using var staff = Client();
        staff.DefaultRequestHeaders.Add(IdentitySessions.ScopeHeader, IdentitySessions.WorkforceClaim);
        await lab.OperateNativeAccount(host.Services, new
        {
            action = "provision", email = platformEmail, password, role = "platform",
            totpSecretHex = Convert.ToHexString(secret)
        });

        var loginRoute = await browser.GetAsync("/api/v1/login?returnTo=%2Funternehmen%2Flab%2Fkonto");
        Assert.Equal(HttpStatusCode.Redirect, loginRoute.StatusCode);
        Assert.StartsWith("/anmelden?", loginRoute.Headers.Location!.OriginalString);
        var recovery = await browser.GetFromJsonAsync<JsonElement>("/api/v1/auth/recovery");
        Assert.Equal("Diese Funktion ist in der Demoversion noch nicht verfügbar.", recovery.GetProperty("message").GetString());

        Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsJsonAsync("/api/v1/auth/register",
            new { email, password })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(browser, "/api/v1/auth/register",
            new { email, password, workforce = true, role = "platform_admin" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await lab.Post(staff, "/api/v1/auth/login",
            new { email, password, workforce = true })).StatusCode);
        var sessionResponse = await lab.Post(browser, "/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.NoContent, sessionResponse.StatusCode);
        var cookie = sessionResponse.Headers.GetValues("Set-Cookie").Single(x => x.StartsWith("__Host-taskservice="));
        Assert.Contains("expires=", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Submit(browser, "Falsche Adresse")).StatusCode);

        var created = await lab.Post(browser, lab.Base() + "/requests",
            new { title = "Synthetische Demo-Anfrage", description = "Fiktionale Daten für den Test", email });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(lab.Request(id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(lab.Request(id, "other"))).StatusCode);

        var second = new { email = "demo-stranger@example.invalid", password };
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(stranger, "/api/v1/auth/register", second)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(stranger, "/api/v1/auth/login", second)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(lab.Request(id))).StatusCode);
        Assert.Equal(1L, await lab.DemoHeldMail(lab.TenantA));

        Assert.Equal(HttpStatusCode.Unauthorized, (await lab.Post(staff, "/api/v1/auth/login",
            new { email = platformEmail, password, workforce = true })).StatusCode);
        var code = NativeIdentity.CodeAt(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        var privileged = new { email = platformEmail, password, workforce = true, code };
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(staff, "/api/v1/auth/login", privileged)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync("/api/v1/platform/overview")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await lab.Post(staff, "/api/v1/auth/login", privileged)).StatusCode);

        using var replay = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false, HandleCookies = false });
        replay.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", cookie.Split(';')[0]);
        Assert.Equal(HttpStatusCode.OK, (await replay.GetAsync(lab.Request(id))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(browser, "/api/v1/logout", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await replay.GetAsync(lab.Request(id))).StatusCode);
        await lab.OperateNativeAccount(host.Services, new
        {
            action = "recover", email = platformEmail, password = "TaskService-Recovery-Test-29!"
        });
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync("/api/v1/platform/overview")).StatusCode);
        return;

        HttpClient Client() => host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
    }

    [Fact]
    public async Task PlatformBootstrapRequiresEnrollmentAndFreshTotpBeforePrivilegedLogin()
    {
        const string email = "owner-bootstrap@example.invalid";
        const string password = "Synthetic-Setup-Password-Only-2026!";
        const string permanent = "Synthetic-Permanent-Password-Only!";
        const string setup = "/api/v1/auth/platform-setup";
        const string login = "/api/v1/auth/login";
        using var environment = new TestEnvironment(new()
        {
            ["Identity__Mode"] = "native", ["Demo__Enabled"] = "true", ["Identity__DemoPasswordOnly"] = "true",
            ["Mail__DeliveryMode"] = "disabled"
        });
        await using var host = lab.IsolatedHost().WithWebHostBuilder(web => web.ConfigureServices(services =>
            services.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = IdentitySessions.Selector)));
        using var browser = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        browser.DefaultRequestHeaders.Add(IdentitySessions.ScopeHeader, IdentitySessions.WorkforceClaim);

        var command = new { action = "bootstrap-platform", email, password };
        await lab.OperateNativeAccount(host.Services, command);
        await Assert.ThrowsAsync<InvalidOperationException>(() => lab.OperateNativeAccount(host.Services,
            new { action = "bootstrap-platform", email = "other-platform@example.invalid", password }));
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsJsonAsync(setup, new { email, password })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await lab.Post(browser, login,
            new { email, password, workforce = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await lab.Post(browser, login, new { email, password })).StatusCode);

        var begin = await lab.Post(browser, setup, new { email, password });
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
        Assert.True(begin.Headers.CacheControl?.NoStore == true);
        Assert.False(begin.Headers.Contains("Set-Cookie"));
        var key = (await begin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("key").GetString()!;
        Assert.Matches("^[A-Z2-7]{32}$", key);
        var bits = string.Concat(key.Select(c =>
            Convert.ToString("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(c), 2).PadLeft(5, '0')));
        var secret = Enumerable.Range(0, 20).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
        var slot = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
        var confirmation = await lab.Post(browser, setup, new { email, password,
            newPassword = permanent, code = NativeIdentity.CodeAt(secret, slot) });
        Assert.Equal(HttpStatusCode.NoContent, confirmation.StatusCode);
        Assert.False(confirmation.Headers.Contains("Set-Cookie"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await lab.Post(browser, setup, new { email, password })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync("/api/v1/platform/overview")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await lab.Post(browser, login,
            new { email, password = permanent, workforce = true, code = NativeIdentity.CodeAt(secret, slot) })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(browser, login,
            new { email, password = permanent, workforce = true, code = NativeIdentity.CodeAt(secret, slot + 1) })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/platform/overview")).StatusCode);

        await using var runtime = new NpgsqlConnection(lab.Runtime);
        await runtime.OpenAsync();
        await using var rearm = new NpgsqlCommand("""
            UPDATE ts.native_accounts SET setup_password_hash = 'invalid', setup_expires_at = now()
            WHERE platform_admin
            """, runtime);
        var denied = await Assert.ThrowsAsync<PostgresException>(() => rearm.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
    }

    [Fact]
    public async Task NativePushIsBoundToCurrentTenantAndSessionAndRetriesEncryptedDelivery()
    {
        const string password = "TaskService-Synthetic-Only-32!";
        const string email = "push-qa@example.invalid";
        const string endpoint = "https://push.example.invalid/subscriptions/synthetic-a";
        const string checkUrl = "/api/v1/push/session";
        using var vapid = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var browserKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        static string PublicKey(ECDiffieHellman pair)
        {
            var key = pair.ExportParameters(false).Q;
            return WebEncoders.Base64UrlEncode([4, ..key.X!, ..key.Y!]);
        }
        using var environment = new TestEnvironment(new()
        {
            ["Identity__Mode"] = "native", ["Demo__Enabled"] = "false", ["Mail__DeliveryMode"] = "disabled",
            ["Push__Enabled"] = "true", ["Push__Subject"] = "mailto:push@example.invalid",
            ["Push__PublicKey"] = PublicKey(vapid), ["Push__PrivateKey"] = WebEncoders.Base64UrlEncode(vapid.ExportParameters(true).D!),
            ["Push__AllowedEndpoints__0"] = "https://push.example.invalid/subscriptions/"
        });
        await using var host = lab.IsolatedHost().WithWebHostBuilder(web => web.ConfigureServices(services =>
            services.PostConfigure<AuthenticationOptions>(options => options.DefaultAuthenticateScheme = IdentitySessions.Selector)));
        using var owner = Client();
        using var stranger = Client();
        using var technician = await Staff("push-technician", "technician");
        using var reviewer = await Staff("push-reviewer", "dispatcher");
        using var publisher = await Staff("push-publisher", "dispatcher");
        var auth = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(16));
        var device = new PushRegistration(endpoint, PublicKey(browserKey), auth);
        var subscription = lab.Base() + "/push/subscription";

        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync(checkUrl)).StatusCode);
        var cookie = await Register(owner, email);
        await Register(stranger, "push-stranger@example.invalid");
        var created = await lab.Post(owner, lab.Base() + "/requests", new { title = "Synthetic push request", description = "Synthetic report", email });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var requestId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await lab.PreparePushReport(requestId);
        Assert.True((await owner.GetFromJsonAsync<JsonElement>(subscription)).GetProperty("available").GetBoolean());
        Assert.False((await stranger.GetFromJsonAsync<JsonElement>(subscription)).GetProperty("available").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync(subscription, device)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(owner, Lab.TenantUrl("other") + "/push/subscription", device)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await lab.Post(owner, subscription, device with { Endpoint = "https://push.example.invalid/unapproved" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(owner, subscription, device)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await lab.Post(stranger, lab.Base() + "/requests", new
        {
            title = "Synthetic unrelated request", description = "Synthetic verification", email = "push-stranger@example.invalid"
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(stranger, subscription, device)).StatusCode);

        var protection = host.Services.GetRequiredService<IDataProtectionProvider>();
        var (proof, receipt) = await lab.PushProof(protection, endpoint);
        Assert.Equal(HttpStatusCode.OK, (await Verify(owner, receipt)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Verify(stranger, receipt)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(owner, subscription, device)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Verify(owner, receipt)).StatusCode);

        var report = lab.Request(requestId) + "/report/commands";
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(technician, report, new
        {
            action = "submit", activities = new[] { new { description = "Synthetic work", minutes = 15 } },
            result = "Synthetic result"
        }, revision: 0)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(reviewer, report, new { action = "approve", version = 1 }, revision: 1)).StatusCode);
        Assert.True(await lab.ProcessReport());
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(publisher, report, new { action = "publish", version = 1 }, revision: 2)).StatusCode);

        var handler = new MockPushProvider(endpoint);
        var transport = new PushTransport(handler, host.Services.GetRequiredService<IConfiguration>());
        await using var worker = lab.PushWorkerServices();
        var delivery = new PushWorker(worker.GetRequiredService<IServiceScopeFactory>(), protection, transport, NullLogger<PushWorker>.Instance);
        await delivery.Dispatch(CancellationToken.None);
        Assert.Equal(1, handler.Attempts);
        Assert.True(await lab.PushState(proof.Tenant, "attempts=1 AND completed_at IS NULL AND dead_at IS NULL AND available_at > now() + interval '100 sec'"));
        await delivery.Dispatch(CancellationToken.None);
        Assert.Equal(1, handler.Attempts);
        await lab.RetryPush(proof.Tenant);
        await delivery.Dispatch(CancellationToken.None);
        Assert.Equal(2, handler.Attempts);
        Assert.True(await lab.PushState(proof.Tenant, "attempts=2 AND completed_at IS NOT NULL AND dead_at IS NULL"));

        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(owner, subscription + "/remove", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Verify(owner, receipt)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(owner, subscription, device)).StatusCode);
        var (_, latestReceipt) = await lab.PushProof(protection, endpoint);
        using var replay = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = false });
        replay.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", cookie);
        Assert.Equal(HttpStatusCode.OK, (await Verify(replay, latestReceipt)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(owner, "/api/v1/logout", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Verify(replay, latestReceipt)).StatusCode);
        return;

        HttpClient Client() => host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        async Task<HttpClient> Staff(string name, string role)
        {
            var address = name + "@example.invalid";
            var secret = role == "technician" ? null : RandomNumberGenerator.GetBytes(20);
            await lab.OperateNativeAccount(host.Services, new
            {
                action = "provision", email = address, password, role, tenant = "lab", name,
                totpSecretHex = secret is null ? null : Convert.ToHexString(secret)
            });
            var client = Client();
            client.DefaultRequestHeaders.Add(IdentitySessions.ScopeHeader, IdentitySessions.WorkforceClaim);
            var code = secret is null ? null : NativeIdentity.CodeAt(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
            Assert.Equal(HttpStatusCode.NoContent,
                (await lab.Post(client, "/api/v1/auth/login", new { email = address, password, workforce = true, code })).StatusCode);
            return client;
        }
        async Task<string> Register(HttpClient client, string address)
        {
            var credentials = new { email = address, password };
            Assert.Equal(HttpStatusCode.NoContent, (await lab.Post(client, "/api/v1/auth/register", credentials)).StatusCode);
            var login = await lab.Post(client, "/api/v1/auth/login", credentials);
            Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
            return login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-taskservice=")).Split(';')[0];
        }
        static async Task<HttpResponseMessage> Verify(HttpClient client, string value)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, checkUrl);
            request.Headers.Add("X-TaskService-Push", value);
            return await client.SendAsync(request);
        }
    }

    [Fact]
    public void PushProviderResponsesHaveBoundedRetrySemantics()
    {
        Assert.Equal(PushOutcome.Expired, PushTransport.Classify(HttpStatusCode.Gone, null).Outcome);
        Assert.Equal(PushOutcome.Expired, PushTransport.Classify(HttpStatusCode.NotFound, null).Outcome);
        Assert.Equal(PushOutcome.Permanent, PushTransport.Classify(HttpStatusCode.Unauthorized, null).Outcome);
        Assert.Equal(PushOutcome.Permanent, PushTransport.Classify(HttpStatusCode.Redirect, null).Outcome);
        Assert.Equal(PushOutcome.Retry, PushTransport.Classify(HttpStatusCode.RequestTimeout, null).Outcome);
        Assert.Equal(PushOutcome.Retry, PushTransport.Classify(HttpStatusCode.ServiceUnavailable, null).Outcome);
    }

    [Fact]
    public async Task SignedIntegrationInboxVerifiesRawBytesRotationTenantAndRevision()
    {
        var connection = Guid.NewGuid();
        var legacyConnection = Guid.NewGuid();
        var invalidScope = Guid.NewGuid();
        var firstKey = RandomNumberGenerator.GetBytes(32);
        var rotatedKey = RandomNumberGenerator.GetBytes(32);
        var prefix = $"Integration:Connections:{connection:D}:";
        var connectionSettings = new Dictionary<string, string?>
        {
            ["Demo:Enabled"] = "false",
            [prefix + "Enabled"] = "true", [prefix + "TenantSlug"] = "lab",
            [prefix + "AllowRequestMapping"] = "true",
            [prefix + "Keys:primary"] = "whsec_" + Convert.ToBase64String(firstKey),
            [prefix + "Keys:rotating"] = "whsec_" + Convert.ToBase64String(rotatedKey),
            [prefix + "AllowedEventTypes:0"] = "fixture.status.changed",
            [$"Integration:Connections:{legacyConnection:D}:Enabled"] = "true",
            [$"Integration:Connections:{legacyConnection:D}:TenantSlug"] = "lab",
            [$"Integration:Connections:{legacyConnection:D}:Keys:primary"] = "whsec_" + Convert.ToBase64String(firstKey),
            [$"Integration:Connections:{invalidScope:D}:Enabled"] = "true",
            [$"Integration:Connections:{invalidScope:D}:TenantSlug"] = "lab",
            [$"Integration:Connections:{invalidScope:D}:Keys:primary"] = "whsec_" + Convert.ToBase64String(firstKey),
            [$"Integration:Connections:{invalidScope:D}:AllowedEventTypes"] = "fixture.status.changed"
        };
        await using var host = lab.IsolatedHost().WithWebHostBuilder(web => web.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(connectionSettings)));
        using var machine = host.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        using var staff = lab.Client("admin-a", mfa: true);
        using var customer = lab.Client("customer-a");
        var resourceId = Guid.NewGuid();
        var id = Guid.NewGuid();
        var timestamp = DateTimeOffset.UtcNow;
        byte[] Body(Guid eventId, int revision, string tenant = "lab", string type = "fixture.status.changed", Guid? external = null) => JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = eventId, type, schemaVersion = 1, occurredAt = timestamp,
            tenant, resourceId = external ?? resourceId, revision, data = new { deliberatelyPrivate = "synthetic payload" }
        });
        async Task<HttpResponseMessage> Send(Guid eventId, byte[] body, byte[] signingKey, long seconds, Guid? target = null)
        {
            var signed = System.Text.Encoding.ASCII.GetBytes($"{eventId:D}.{seconds}.").Concat(body).ToArray();
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/inbound/{target ?? connection:D}");
            request.Headers.Add("webhook-id", eventId.ToString("D"));
            request.Headers.Add("webhook-timestamp", seconds.ToString());
            request.Headers.Add("webhook-signature", "v1," + Convert.ToBase64String(HMACSHA256.HashData(signingKey, signed)));
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return await machine.SendAsync(request);
        }

        var seconds = timestamp.ToUnixTimeSeconds();
        var raw = Body(id, 2);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(id, raw, RandomNumberGenerator.GetBytes(32), seconds)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(id, raw, firstKey, seconds - 360)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Send(id, Body(id, 2, "other"), firstKey, seconds)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(id, Body(id, 2, type: "fixture.status.changed.extra"), firstKey, seconds)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(id, Body(id, 2, type: "Fixture.status.changed"), rotatedKey, seconds)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(id, raw, firstKey, seconds, invalidScope)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await Send(id, Body(id, 2, type: "legacy.event"), firstKey, seconds, legacyConnection)).StatusCode);
        using var sample = InboundEventRequest.Create(connection, raw, "whsec_" + Convert.ToBase64String(firstKey), timestamp);
        var acknowledged = await machine.SendAsync(sample);
        Assert.Equal(HttpStatusCode.Accepted, acknowledged.StatusCode);
        Assert.Equal(new ExternalEventReceipt(id, "received"), await acknowledged.Content.ReadFromJsonAsync<ExternalEventReceipt>());
        using var retry = InboundEventRequest.Create(connection, raw, "whsec_" + Convert.ToBase64String(rotatedKey), timestamp);
        var duplicate = await machine.SendAsync(retry);
        Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
        Assert.Equal(new ExternalEventReceipt(id, "duplicate"), await duplicate.Content.ReadFromJsonAsync<ExternalEventReceipt>());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(id, Body(id, 3), firstKey, seconds)).StatusCode);
        var oldId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Conflict, (await Send(oldId, Body(oldId, 1), rotatedKey, seconds)).StatusCode);
        var newerId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Accepted, (await Send(newerId, Body(newerId, 3), rotatedKey, seconds)).StatusCode);

        using var mappedAdmin = host.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        mappedAdmin.DefaultRequestHeaders.Add("X-Test-Subject", "admin-a");
        mappedAdmin.DefaultRequestHeaders.Add("X-Test-Mfa", "1");
        var connectionList = lab.Base() + "/integrations/connections";
        Assert.Equal(HttpStatusCode.Forbidden, (await machine.GetAsync(connectionList)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await mappedAdmin.GetAsync(Lab.TenantUrl("other") + "/integrations/connections")).StatusCode);
        var availableConnections = await mappedAdmin.GetFromJsonAsync<IntegrationConnectionSummary[]>(connectionList);
        Assert.Equal(connection, Assert.Single(availableConnections!.Where(row => row.MappingEnabled)).Id);
        Assert.DoesNotContain("whsec_", await mappedAdmin.GetStringAsync(connectionList));
        var mappings = lab.Base() + $"/integrations/connections/{connection:D}/mappings";
        var command = mappings + $"/{resourceId:D}/commands";
        Assert.Equal(HttpStatusCode.Forbidden, (await machine.GetAsync(mappings)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await mappedAdmin.GetAsync(Lab.TenantUrl("other") + $"/integrations/connections/{connection:D}/mappings")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(mappedAdmin, command, new IntegrationMappingCommand("bind", lab.FixtureB), revision: 0)).StatusCode);
        var bindingKey = Guid.NewGuid().ToString("D");
        for (var attempt = 0; attempt < 2; attempt++)
            Assert.Equal(HttpStatusCode.Created, (await lab.Post(mappedAdmin, command, new IntegrationMappingCommand("bind", lab.FixtureA), bindingKey, 0)).StatusCode);
        var page = await mappedAdmin.GetFromJsonAsync<IntegrationMappingPage>(mappings);
        Assert.True(page!.Enabled);
        var mapping = Assert.Single(page.Items);
        Assert.Equal(lab.FixtureA, mapping.RequestId);
        Assert.Equal(newerId, mapping.LatestReceipt!.EventId);
        Assert.Equal(3, mapping.LatestReceipt.Revision);
        Assert.DoesNotContain("deliberatelyPrivate", await mappedAdmin.GetStringAsync(mappings));
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(mappedAdmin, mappings + $"/{Guid.NewGuid():D}/commands",
            new IntegrationMappingCommand("bind", lab.FixtureA), revision: 0)).StatusCode);
        var legacyMapping = lab.Base() + $"/integrations/connections/{legacyConnection:D}/mappings";
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(mappedAdmin, legacyMapping + $"/{resourceId:D}/commands",
            new IntegrationMappingCommand("bind", lab.FixtureA), revision: 0)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(mappedAdmin, command, new IntegrationMappingCommand("retire", null), revision: 1)).StatusCode);
        Assert.False(Assert.Single((await mappedAdmin.GetFromJsonAsync<IntegrationMappingPage>(mappings))!.Items).Active);
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(mappedAdmin, command, new IntegrationMappingCommand("bind", lab.FixtureA), revision: 2)).StatusCode);
        await using (var fixture = lab.OpenFixtureDatabase())
        {
            Assert.Equal(2, await fixture.Audit.CountAsync(entry => entry.TenantId == lab.TenantA && entry.ObjectId == resourceId &&
                (entry.Action == "integration.mapping.bind" || entry.Action == "integration.mapping.retire")));
            Assert.Equal("verified", (await fixture.Requests.FindAsync(lab.TenantA, lab.FixtureA))!.State);
        }

        var inbox = lab.Base() + "/integrations/inbox";
        var response = await staff.GetAsync(inbox);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("deliberatelyPrivate", await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(inbox)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync(Lab.TenantUrl("other") + "/integrations/inbox")).StatusCode);
        using var owner = lab.Client("platform-admin", mfa: true);
        var companyPath = "/api/v1/platform/companies/lab";
        var revision = (await owner.GetFromJsonAsync<JsonElement>(companyPath + "/features")).GetProperty("revision").GetInt32();
        Task<HttpResponseMessage> Toggle(string state, int rev) => lab.Post(owner, companyPath + "/commands",
            new { action = "feature", feature = new { key = ElectricalFeatures.IntegrationInbox, state } }, revision: rev);
        Assert.Equal(HttpStatusCode.OK, (await Toggle("disabled", revision)).StatusCode);
        try
        {
            var blocked = Guid.NewGuid();
            Assert.Equal(HttpStatusCode.NotFound, (await Send(blocked, Body(blocked, 4), firstKey, seconds)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await Send(id, raw, firstKey, seconds)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await staff.GetAsync(inbox)).StatusCode);
        }
        finally { Assert.Equal(HttpStatusCode.OK, (await Toggle("default", revision + 1)).StatusCode); }
        await using var db = new NpgsqlConnection(lab.Runtime);
        await db.OpenAsync();
        Assert.Equal(0L, await Lab.Read<long>(db, "select count(*) from ts.integration_inbox"));
        await using var transaction = await db.BeginTransactionAsync();
        await Lab.Scope(db, lab.TenantA);
        Assert.Equal(2L, await Lab.Read<long>(db, $"select count(*) from ts.integration_inbox where connection_id='{connection}'"));
        await transaction.RollbackAsync();
        if (Environment.GetEnvironmentVariable("TASKSERVICE_INTEGRATION_BROWSER") is { Length: > 0 } browserScript)
        {
            var browserRequest = Guid.NewGuid();
            await using var fixture = lab.OpenFixtureDatabase();
            fixture.Requests.Add(new ServiceRequest
            {
                TenantId = lab.TenantA, Id = browserRequest, State = "verified", CreatedAt = DateTimeOffset.UtcNow,
                Title = "Synthetic integration mapping acceptance", Description = "Disposable browser fixture",
                ContactEmail = "mapping@example.invalid"
            });
            await fixture.SaveChangesAsync();
            var browserResource = Guid.NewGuid();
            var browserEvent = Guid.NewGuid();
            Assert.Equal(HttpStatusCode.Accepted,
                (await Send(browserEvent, Body(browserEvent, 4, external: browserResource), rotatedKey, seconds)).StatusCode);
            await lab.RunBrowser(browserScript, invoice: false, appSettings: connectionSettings, browserInputs: new()
            {
                ["TASKSERVICE_MAPPING_CONNECTION"] = connection.ToString("D"),
                ["TASKSERVICE_MAPPING_EXTERNAL"] = browserResource.ToString("D"),
                ["TASKSERVICE_MAPPING_REQUEST"] = browserRequest.ToString("D")
            });
        }
    }

    [Fact]
    public async Task ForwardedHeadersAffectHttpsAndClientAddressOnlyThroughConfiguredProxy()
    {
        var empty = new ConfigurationBuilder().Build();
        Assert.Null(ProxyTrust.Options(empty));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Operations:TrustedProxies:0"] = "192.0.2.10" }).Build();
        var middleware = new ForwardedHeadersMiddleware(_ => Task.CompletedTask, NullLoggerFactory.Instance,
            Options.Create(ProxyTrust.Options(config)!));

        async Task<DefaultHttpContext> Check(string origin)
        {
            var request = new DefaultHttpContext();
            request.Connection.RemoteIpAddress = IPAddress.Parse(origin);
            request.Request.Scheme = "http";
            request.Request.Headers["X-Forwarded-For"] = "192.0.2.123";
            request.Request.Headers["X-Forwarded-Proto"] = "https";
            request.Request.Headers["X-Forwarded-Host"] = "noncanonical.example.invalid";
            request.Request.Host = HostString.FromUriComponent("taskservice.example.invalid");
            await middleware.Invoke(request);
            return request;
        }

        var untrusted = await Check("192.0.2.11");
        Assert.Equal("http", untrusted.Request.Scheme);
        Assert.Equal(IPAddress.Parse("192.0.2.11"), untrusted.Connection.RemoteIpAddress);
        var trusted = await Check("192.0.2.10");
        Assert.Equal("https", trusted.Request.Scheme);
        Assert.Equal(IPAddress.Parse("192.0.2.123"), trusted.Connection.RemoteIpAddress);
        Assert.Equal("taskservice.example.invalid", trusted.Request.Host.Host);
    }

    [Fact]
    public async Task SimultaneousBookingsAreRejectedAndWorkRequiresReportBeforeCompletion()
    {
        using var admin = lab.Client("admin-a", mfa: true);
        using var tech = lab.Client("tech-a");
        using var secondDispatcher = lab.Client("admin-a", mfa: true);
        var first = await lab.Insert("assigned", lab.TechA);
        var second = await lab.Insert("assigned", lab.TechA);
        var start = DateTimeOffset.UtcNow.AddDays(1);
        var body = new { action = "schedule", startsAt = start, endsAt = start.AddHours(1) };
        var result = await Task.WhenAll(
            lab.Post(admin, lab.Request(first) + "/commands", body, revision: 1),
            lab.Post(secondDispatcher, lab.Request(second) + "/commands", body, revision: 1));
        Assert.Single(result, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(result, r => r.StatusCode == HttpStatusCode.Conflict);
        var winner = result[0].IsSuccessStatusCode ? first : second;
        var stale = await lab.Post(admin, lab.Request(winner) + "/commands", new { action = "complete" }, revision: 1);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(tech, lab.Request(winner) + "/commands",
            new { action = "arrival", arrivalStatus = "departed" }, revision: 2)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(tech, lab.Request(winner) + "/commands",
            new { action = "start" }, revision: 3)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(admin, lab.Request(winner) + "/commands",
            new { action = "complete" }, revision: 4)).StatusCode);
    }

    [Fact]
    public async Task OnlyAssignedCustomerCanConfirmCurrentWindowAndReschedulingClearsConfirmation()
    {
        using var staff = lab.Client("admin-a", mfa: true);
        using var customer = lab.Client("customer-a");
        using var otherCustomer = lab.Client("customer-b");
        using var technician = lab.Client("tech-a");
        var id = await lab.Insert("assigned", lab.TechA);
        var request = lab.Request(id);
        var commands = request + "/commands";
        var start = DateTimeOffset.UtcNow.AddDays(8);
        var slot = new { action = "schedule", startsAt = start, endsAt = start.AddHours(2), note = "Bitte Zugang freihalten." };
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(staff, commands, slot, revision: 1)).StatusCode);

        var ownerView = await customer.GetFromJsonAsync<JsonElement>(request);
        Assert.Contains("confirm_appointment", ownerView.GetProperty("actions").EnumerateArray().Select(x => x.GetString()));
        var confirmation = new { action = "confirm_appointment" };
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(otherCustomer, commands, confirmation, revision: 2)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(technician, commands, confirmation, revision: 2)).StatusCode);
        var confirmationKey = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(customer, commands, confirmation, confirmationKey, revision: 2)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(customer, commands, confirmation, confirmationKey, revision: 2)).StatusCode);
        var confirmed = (await customer.GetFromJsonAsync<JsonElement>(request)).GetProperty("appointment");
        Assert.Equal("Europe/Berlin", confirmed.GetProperty("timeZone").GetString());
        Assert.Equal(JsonValueKind.String, confirmed.GetProperty("customerConfirmedAt").ValueKind);
        Assert.Equal("Bitte Zugang freihalten.", confirmed.GetProperty("customerNote").GetString());

        var changed = new { action = "schedule", startsAt = start.AddDays(1), endsAt = start.AddDays(1).AddHours(2) };
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(staff, commands, changed, revision: 3)).StatusCode);
        var fresh = (await customer.GetFromJsonAsync<JsonElement>(request)).GetProperty("appointment");
        Assert.Equal(JsonValueKind.Null, fresh.GetProperty("customerConfirmedAt").ValueKind);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await lab.Post(customer, commands, confirmation, revision: 3)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(customer, commands, confirmation, revision: 4)).StatusCode);
    }

    [Fact]
    public async Task ReopeningRecordsAReasonOnlyCompanyStaffCanRead()
    {
        using var staff = lab.Client("admin-a", mfa: true);
        using var customer = lab.Client("customer-a");
        var id = await lab.Insert("completed", lab.TechA);
        var request = lab.Request(id);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(staff, request + "/commands",
            new { action = "reopen" }, revision: 1)).StatusCode);
        const string reason = "Interner Prüfbedarf";
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(staff, request + "/commands",
            new { action = "reopen", note = reason }, revision: 1)).StatusCode);
        Assert.Contains(reason, await (await staff.GetAsync(request)).Content.ReadAsStringAsync());
        Assert.DoesNotContain(reason, await (await customer.GetAsync(request)).Content.ReadAsStringAsync());
    }

    [Fact]
    public void BerlinTimesRejectSkippedHoursAndRequireAChoiceForAmbiguousHours()
    {
        Assert.Null(Workflow.ResolveBerlinSlot("2027-03-28T02:30", null));
        Assert.Null(Workflow.ResolveBerlinSlot("2027-10-31T02:30", null));
        var first = Workflow.ResolveBerlinSlot("2027-10-31T02:30", "earlier");
        var second = Workflow.ResolveBerlinSlot("2027-10-31T02:30", "later");
        Assert.Equal(TimeSpan.FromHours(2), first!.Value.Offset);
        Assert.Equal(TimeSpan.FromHours(1), second!.Value.Offset);
        Assert.Equal(TimeSpan.FromHours(1), second - first);
    }

    [Fact]
    public async Task ReportReviewRequiresSeparatePermissionsAndDownloadsRespectRecipientVersionAndRevocation()
    {
        using var technician = lab.Client("tech-a");
        using var guest = lab.Client();
        using var unassigned = lab.Client("tech-chat");
        using var approver = lab.Client("report-reviewer", mfa: true);
        using var publisher = lab.Client("report-publisher", mfa: true);
        using var administrator = lab.Client("admin-a", mfa: true);
        using var owner = lab.Client("customer-a");
        using var otherCustomer = lab.Client("customer-b");
        var ticket = await lab.Insert("in_progress", lab.TechA);
        var url = lab.Request(ticket) + "/report";
        var firstPdf = url + "/versions/1/pdf";
        var secondPdf = url + "/versions/2/pdf";
        var form = new { action = "submit", activities = new[] { new { description = "Gerät geprüft", minutes = 45 } },
            result = "Funktion wiederhergestellt.Überprüfung abgeschlossen.", materials = "Dichtung" };

        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await unassigned.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherCustomer.GetAsync(url)).StatusCode);
        var empty = await technician.GetAsync(url);
        Assert.Equal("\"r0\"", empty.Headers.ETag?.Tag);
        Assert.Contains("submit", await empty.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(owner, url + "/commands", form, revision: 0)).StatusCode);
        var key = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(technician, url + "/commands", form, key, revision: 0)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(technician, url + "/commands", form, key, revision: 0)).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await lab.Post(technician, url + "/commands", form, revision: 0)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(publisher, url + "/commands",
            new { action = "approve", version = 1 }, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(approver, url + "/commands",
            new { action = "reject", version = 1, reason = "Dauer überprüfen." }, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(technician, url + "/commands", form, revision: 2)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(secondPdf)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(approver, url + "/commands",
            new { action = "approve", version = 2 }, revision: 3)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(approver, url + "/commands",
            new { action = "publish", version = 2 }, revision: 4)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(publisher, url + "/commands",
            new { action = "publish", version = 2 }, revision: 4)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(secondPdf)).StatusCode);
        var reportQueue = lab.Base() + "/requests?view=staff&queue=report-publication";
        Assert.Equal(HttpStatusCode.NotFound, (await approver.GetAsync(reportQueue)).StatusCode);
        Assert.False(await IsQueued(publisher, reportQueue, ticket));
        Assert.True(await lab.ProcessReport());
        Assert.True(await IsQueued(publisher, reportQueue, ticket));
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(publisher, url + "/commands",
            new { action = "publish", version = 2 }, revision: 4)).StatusCode);

        Assert.False(await IsQueued(publisher, reportQueue, ticket));
        var download = await owner.GetAsync(secondPdf);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/pdf", download.Content.Headers.ContentType?.MediaType);
        Assert.True(download.Headers.CacheControl?.NoStore);
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString((await download.Content.ReadAsByteArrayAsync())[..5]));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(firstPdf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherCustomer.GetAsync(secondPdf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(lab.Request(ticket, "other") + "/report/versions/2/pdf")).StatusCode);
        Assert.DoesNotContain("Dauer überprüfen.", await (await owner.GetAsync(url)).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(administrator, lab.Request(ticket) + "/commands",
            new { action = "complete" }, revision: 1)).StatusCode);

        using var platformOwner = lab.Client("platform-admin", mfa: true);
        const string companyPath = "/api/v1/platform/companies/lab";
        var revision = (await platformOwner.GetFromJsonAsync<JsonElement>(companyPath + "/features")).GetProperty("revision").GetInt32();
        Task<HttpResponseMessage> SetProcessing(string state, int rev) => lab.Post(platformOwner, companyPath + "/commands",
            new { action = "feature", feature = new { key = ElectricalFeatures.ReportProcessing, state } }, revision: rev);
        Assert.Equal(HttpStatusCode.OK, (await SetProcessing("disabled", revision)).StatusCode);
        try
        {
            Assert.Equal(HttpStatusCode.NotFound, (await publisher.GetAsync(reportQueue)).StatusCode);
            var paused = await technician.GetFromJsonAsync<JsonElement>(url);
            Assert.False(paused.GetProperty("processingAvailable").GetBoolean());
            Assert.DoesNotContain("submit", paused.GetProperty("actions").EnumerateArray().Select(x => x.GetString()));
            Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(technician, url + "/commands", form, revision: 5)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(technician, url + "/commands", form, key, revision: 0)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync(secondPdf)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(publisher, url + "/commands",
                new { action = "revoke", version = 2 }, revision: 5)).StatusCode);
        }
        finally { Assert.Equal(HttpStatusCode.OK, (await SetProcessing("default", revision + 1)).StatusCode); }
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(secondPdf)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await approver.GetAsync(secondPdf)).StatusCode);
        await using var isolated = new NpgsqlConnection(lab.Runtime);
        await isolated.OpenAsync();
        Assert.Equal(0L, await Lab.Read<long>(isolated, "select count(*) from ts.report_files"));
        await using var tx = await isolated.BeginTransactionAsync();
        await Lab.Scope(isolated, lab.TenantB);
        Assert.Equal(0L, await Lab.Read<long>(isolated, "select count(*) from ts.report_versions"));
        await tx.RollbackAsync();
        if (Environment.GetEnvironmentVariable("TASKSERVICE_REPORT_BROWSER") is { Length: > 0 } browserScript)
            await lab.RunBrowser(browserScript, invoice: false);
    }

    [Fact]
    public async Task AStaffAuthorCannotApproveTheirOwnReportByDefault()
    {
        using var author = lab.Client("report-author", mfa: true);
        var ticket = await lab.Insert("in_progress", lab.TechA);
        var url = lab.Request(ticket) + "/report";
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(author, url + "/commands",
            new { action = "submit", activities = new[] { new { description = "Gerät geprüft", minutes = 45 } },
                result = "Funktion wiederhergestellt." }, revision: 0)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(author, url + "/commands",
            new { action = "approve", version = 1 }, revision: 1)).StatusCode);
    }

    [Fact]
    public async Task InvoiceOriginalWaitsForScanAndSeparationOfDutiesAndIsRevocable()
    {
        using var uploader = lab.Client("invoice-uploader", mfa: true);
        using var reviewer = lab.Client("report-reviewer", mfa: true);
        using var publisher = lab.Client("report-publisher", mfa: true);
        using var owner = lab.Client("customer-a");
        using var stranger = lab.Client("customer-b");
        var ticket = await lab.Insert("in_progress", lab.TechA);
        var url = lab.Request(ticket) + "/invoices";
        var original = """
            <?xml version="1.0" encoding="UTF-8"?>
            <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"><Synthetic>Prüfung</Synthetic></Invoice>
            """u8.ToArray();

        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Upload(owner, url, original)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await lab.Upload(uploader, url, "<Invoice />"u8.ToArray())).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType,
            (await lab.Upload(uploader, url, original, name: "../invoice.xml")).StatusCode);
        var key = Guid.NewGuid().ToString();
        var response = await lab.Upload(uploader, url, original, key: key);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        var id = result.GetProperty("id").GetGuid();
        var visibleBefore = await lab.VisibleInvoiceFiles(lab.TenantA);
        var item = url + "/" + id;
        var pdf = item + "/versions/1/download";
        Assert.Equal(response.Headers.Location, (await lab.Upload(uploader, url, original, key: key)).Headers.Location);
        Assert.Equal(HttpStatusCode.OK, (await uploader.GetAsync(url)).StatusCode);
        Assert.Empty((await owner.GetFromJsonAsync<JsonElement>(url)).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await reviewer.GetAsync(pdf)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(reviewer, item + "/commands",
            new { action = "approve", version = 1 }, revision: 1)).StatusCode);
        Assert.Equal(visibleBefore, await lab.VisibleInvoiceFiles(lab.TenantA));

        var invoiceQueue = lab.Base() + "/requests?view=staff&queue=invoice-publication";
        Assert.Equal(HttpStatusCode.NotFound, (await reviewer.GetAsync(invoiceQueue)).StatusCode);
        Assert.False(await IsQueued(publisher, invoiceQueue, ticket));
        var cleanScanner = Lab.LocalClamAv() ?? new FixtureInvoiceScanner(clean: true);
        Assert.True(await lab.ProcessInvoice(cleanScanner));
        Assert.Equal(visibleBefore + 1, await lab.VisibleInvoiceFiles(lab.TenantA));
        Assert.Equal(0L, await lab.VisibleInvoiceFiles(lab.TenantB));
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(uploader, item + "/commands",
            new { action = "approve", version = 1 }, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(reviewer, item + "/commands",
            new { action = "approve", version = 1 }, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(reviewer, item + "/commands",
            new { action = "publish", version = 1 }, revision: 2)).StatusCode);
        Assert.True(await IsQueued(publisher, invoiceQueue, ticket));
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(publisher, item + "/commands",
            new { action = "publish", version = 1 }, revision: 2)).StatusCode);

        Assert.False(await IsQueued(publisher, invoiceQueue, ticket));
        var data = await owner.GetFromJsonAsync<JsonElement>(url);
        Assert.Single(data.GetProperty("items").EnumerateArray());
        var download = await owner.GetAsync(pdf);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/xml", download.Content.Headers.ContentType?.MediaType);
        Assert.True(download.Headers.CacheControl?.NoStore);
        Assert.Equal(original, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(pdf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(lab.Request(ticket, "other") + $"/invoices/{id}/versions/1/download")).StatusCode);
        using var platformOwner = lab.Client("platform-admin", mfa: true);
        const string companyPath = "/api/v1/platform/companies/lab";
        var revision = (await platformOwner.GetFromJsonAsync<JsonElement>(companyPath + "/features")).GetProperty("revision").GetInt32();
        Task<HttpResponseMessage> SetProcessing(string state, int rev) => lab.Post(platformOwner, companyPath + "/commands",
            new { action = "feature", feature = new { key = ElectricalFeatures.InvoiceProcessing, state } }, revision: rev);
        Assert.Equal(HttpStatusCode.OK, (await SetProcessing("disabled", revision)).StatusCode);
        try
        {
            var paused = await uploader.GetFromJsonAsync<JsonElement>(url);
            Assert.False(paused.GetProperty("processingAvailable").GetBoolean());
            Assert.False(paused.GetProperty("canUpload").GetBoolean());
            Assert.Equal(HttpStatusCode.NotFound, (await lab.Upload(uploader, url, original)).StatusCode);
            Assert.Equal(HttpStatusCode.Created, (await lab.Upload(uploader, url, original, key: key)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync(pdf)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(reviewer, item + "/commands",
                new { action = "approve", version = 1 }, revision: 3)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(publisher, item + "/commands",
                new { action = "revoke", version = 1 }, revision: 3)).StatusCode);
        }
        finally { Assert.Equal(HttpStatusCode.OK, (await SetProcessing("default", revision + 1)).StatusCode); }
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(pdf)).StatusCode);

        var marker = """
            <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"><Synthetic>TASKSERVICE-QA-SCAN-MARKER</Synthetic></Invoice>
            """u8.ToArray();
        Assert.Equal(HttpStatusCode.Created, (await lab.Upload(uploader, url, marker, id: id, revision: 4)).StatusCode);
        Assert.True(await lab.ProcessInvoice(Lab.LocalClamAv() ?? new FixtureInvoiceScanner(clean: false)));
        Assert.Contains("quarantined", await (await uploader.GetAsync(item)).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await reviewer.GetAsync(item + "/versions/2/download")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(reviewer, item + "/commands",
            new { action = "approve", version = 2 }, revision: 5)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await lab.Upload(uploader, url, original, id: id, revision: 5)).StatusCode);
        Assert.True(await lab.ProcessInvoice(new UnavailableInvoiceScanner()));
        Assert.Contains("pending", await (await uploader.GetAsync(item)).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await reviewer.GetAsync(item + "/versions/3/download")).StatusCode);
        if (Environment.GetEnvironmentVariable("TASKSERVICE_INVOICE_BROWSER") is { Length: > 0 } browserScript)
            await lab.RunBrowser(browserScript, invoice: true);
    }

    [Fact]
    public async Task ClamAvAdapterStreamsBoundedFramesAndAcceptsOnlyRecognizedVerdicts()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var scanner = new ClamAvScanner(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ClamAv:Host"] = "127.0.0.1", ["ClamAv:Port"] = port.ToString()
        }).Build());
        var bytes = RandomNumberGenerator.GetBytes(80000);
        foreach (var (response, expected) in new[] { ("stream: OK", true), ("stream: TestMarker FOUND", false) })
        {
            var exchange = Receive(response);
            Assert.Equal(expected, await scanner.IsClean(bytes, timeout.Token));
            await exchange;
        }
        var failure = Receive("stream: internal error ERROR");
        await Assert.ThrowsAsync<IOException>(() => scanner.IsClean(bytes, timeout.Token));
        await failure;

        async Task Receive(string response)
        {
            using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
            await using var stream = connection.GetStream();
            var command = new byte[10];
            await stream.ReadExactlyAsync(command, timeout.Token);
            Assert.Equal("zINSTREAM\0"u8.ToArray(), command);
            using var received = new MemoryStream();
            var header = new byte[4];
            while (true)
            {
                await stream.ReadExactlyAsync(header, timeout.Token);
                var size = BinaryPrimitives.ReadInt32BigEndian(header);
                if (size == 0) break;
                Assert.InRange(size, 1, 64 * 1024);
                var block = new byte[size];
                await stream.ReadExactlyAsync(block, timeout.Token);
                received.Write(block);
            }
            Assert.Equal(bytes, received.ToArray());
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(response + "\0"), timeout.Token);
        }
    }

    [Fact]
    public async Task ClamAvRejectsStaleMissingOrFutureSignaturesBeforeScanning()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ClamAv:Host"] = "127.0.0.1",
            ["ClamAv:Port"] = ((IPEndPoint)listener.LocalEndpoint).Port.ToString(),
            ["ClamAv:MaxSignatureAgeHours"] = "72"
        }).Build();
        var scanner = new ClamAvScanner(config);
        var next = Receive(Version(DateTimeOffset.UtcNow.AddHours(-1)));
        await ClamAvScanner.RequireCurrentSignatures(config, timeout.Token);
        await next;

        foreach (var version in new[] { Version(DateTimeOffset.UtcNow.AddDays(-4)),
            Version(DateTimeOffset.UtcNow.AddDays(1)), "ClamAV 1.4.3", "unauthorized" })
        {
            next = Receive(version);
            await Assert.ThrowsAsync<IOException>(() => scanner.IsClean([1, 2, 3], timeout.Token));
            await next;
        }

        static string Version(DateTimeOffset date) => "ClamAV 1.4.3/31455/" +
            date.ToString("ddd MMM d HH:mm:ss yyyy", System.Globalization.CultureInfo.InvariantCulture);

        async Task Receive(string response)
        {
            using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
            await using var stream = connection.GetStream();
            var command = new byte[9];
            await stream.ReadExactlyAsync(command, timeout.Token);
            Assert.Equal("zVERSION\0"u8.ToArray(), command);
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(response + "\0"), timeout.Token);
        }
    }

    [Fact]
    public async Task ChatPersistsSeparatesInternalNotesAndRevalidatesMembership()
    {
        using var admin = lab.Client("admin-a", mfa: true);
        using var customer = lab.Client("customer-a");
        using var tech = lab.Client("tech-chat");
        var ticket = await lab.Insert("assigned", lab.TechChat);
        var internalRoom = lab.Base() + "/rooms/internal?requestId=" + ticket;
        var customerRoom = lab.Base() + "/rooms/customer?requestId=" + ticket;
        Assert.Equal(HttpStatusCode.Created,
            (await lab.Post(admin, internalRoom, new { body = "Nur intern" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync(internalRoom)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await tech.GetAsync(internalRoom)).StatusCode);
        Assert.Equal(HttpStatusCode.Created,
            (await lab.Post(customer, customerRoom, new { body = "Nachricht an den Betrieb" })).StatusCode);
        Assert.Contains("Nachricht an den Betrieb", await customer.GetStringAsync(customerRoom));
        Assert.DoesNotContain("Nur intern", await customer.GetStringAsync(customerRoom));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var hub = lab.ChatConnection("tech-chat");
        await hub.StartAsync(timeout.Token);
        await using var watch = hub.StreamAsync<long>("Watch", "lab", "internal", ticket, 0L, timeout.Token)
            .GetAsyncEnumerator(timeout.Token);
        Assert.True(await watch.MoveNextAsync());
        Assert.True(watch.Current > 0);
        await lab.Revoke(lab.TechChat);
        await Assert.ThrowsAsync<HubException>(async () => { await watch.MoveNextAsync(); });
        Assert.Equal(HttpStatusCode.NotFound, (await tech.GetAsync(internalRoom)).StatusCode);
    }

    [Fact]
    public async Task CompanyRoomAppliesFeaturePolicyToHistoryWritesAndActiveStreams()
    {
        using var owner = lab.Client("platform-admin", mfa: true);
        using var admin = lab.Client("admin-a", mfa: true);
        using var customer = lab.Client("customer-a");
        using var tech = lab.Client("tech-a");
        const string company = "/api/v1/platform/companies/lab";
        var room = lab.Base() + "/rooms/company";
        var ticket = await lab.Insert("assigned", lab.TechA);
        var internalRoom = lab.Base() + "/rooms/internal?requestId=" + ticket;
        var revision = (await owner.GetFromJsonAsync<JsonElement>(company + "/features")).GetProperty("revision").GetInt32();
        Task<HttpResponseMessage> Set(object command) => lab.Post(owner, company + "/commands", command, revision: revision++);
        object Feature(string state) => new { action = "feature", feature = new { key = ElectricalFeatures.CompanyRoom, state } };
        object Role(string state) => new { action = "scoped_feature",
            scopedFeature = new { scope = "role", role = "technician", key = ElectricalFeatures.CompanyRoom, state } };

        Assert.True((await tech.GetFromJsonAsync<JsonElement>(lab.Base())).GetProperty("companyRoomAvailable").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync(room)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await tech.GetAsync(Lab.TenantUrl("other") + "/rooms/company")).StatusCode);
        var key = Guid.NewGuid().ToString();
        var message = new { body = "Synthetische Einsatzbesprechung" };
        Assert.Equal(HttpStatusCode.Created, (await lab.Post(tech, room, message, key)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await lab.Post(tech, room, message, key)).StatusCode);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var hub = lab.ChatConnection("tech-a");
        await hub.StartAsync(timeout.Token);
        await using var watch = hub.StreamAsync<long>("Watch", "lab", "company", null, 0L, timeout.Token)
            .GetAsyncEnumerator(timeout.Token);
        Assert.True(await watch.MoveNextAsync());

        Assert.Equal(HttpStatusCode.OK, (await Set(Role("disabled"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await tech.GetAsync(room)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(tech, room, message, key)).StatusCode);
        Assert.False((await tech.GetFromJsonAsync<JsonElement>(lab.Base())).GetProperty("companyRoomAvailable").GetBoolean());
        await Assert.ThrowsAsync<HubException>(async () => { await watch.MoveNextAsync(); });
        Assert.Equal(HttpStatusCode.OK, (await tech.GetAsync(internalRoom)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(room)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await Set(Feature("disabled"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(admin, room, message)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(room)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Set(Role("default"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await tech.GetAsync(room)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Set(Feature("default"))).StatusCode);
        var history = await tech.GetFromJsonAsync<JsonElement>(room);
        Assert.Equal(message.body, Assert.Single(history.GetProperty("items").EnumerateArray()).GetProperty("body").GetString());
    }

    [Fact]
    public async Task MailWorkerRetriesWithOneMessageIdentityAndRetiresAnExpiredFinalLease()
    {
        using var environment = Lab.PreserveConnectionEnvironment();
        await using var isolated = new Lab();
        await isolated.InitializeAsync();
        var protection = new EphemeralDataProtectionProvider();
        await using var testDb = isolated.OpenFixtureDatabase();
        var transient = Guid.NewGuid();
        var permanent = Guid.NewGuid();
        var expiredFinal = Guid.NewGuid();
        var held = Guid.NewGuid();
        var activeLease = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var payload = Workflow.ProtectMail(protection, "recipient@taskservice-demo.invalid", "Synthetic mail", "Synthetic message");
        testDb.Outbox.AddRange(
            new Outbox(isolated.TenantA, transient, "mail", payload, now.AddMinutes(-3)),
            new Outbox(isolated.TenantA, permanent, "mail", payload, now.AddMinutes(-1)) { Attempts = 7 },
            new Outbox(isolated.TenantA, expiredFinal, "mail", payload, now.AddMinutes(-2))
                { Attempts = 8, LeaseId = Guid.NewGuid(), LeasedUntil = now.AddSeconds(-1) },
            new Outbox(isolated.TenantA, activeLease, "mail", payload, now.AddMinutes(-2))
                { Attempts = 8, LeaseId = Guid.NewGuid(), LeasedUntil = now.AddMinutes(2) },
            new Outbox(isolated.TenantA, held, "mail_held", payload, now.AddMinutes(-4)));
        await testDb.SaveChangesAsync();

        await using var services = isolated.CreateWorkerServices();
        var configuration = new ConfigurationBuilder().Build();
        var transport = new FixtureMailTransport(configuration, transient);
        var worker = new MailWorker(services.GetRequiredService<IServiceScopeFactory>(), protection, transport,
            configuration, NullLogger<MailWorker>.Instance);
        await worker.Dispatch(CancellationToken.None);
        Assert.Equal(transient, Assert.Single(transport.Attempts));
        var pending = await Read(transient);
        Assert.Null(pending.CompletedAt);
        Assert.Null(pending.LeaseId);
        Assert.InRange(pending.AvailableAt, now.AddSeconds(19), DateTimeOffset.UtcNow.AddSeconds(29));
        Assert.NotNull((await Read(expiredFinal)).DeadAt);
        Assert.Null((await Read(activeLease)).DeadAt);

        await testDb.Outbox.Where(x => x.TenantId == isolated.TenantA && x.Id == transient)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.AvailableAt, now.AddMinutes(-3)));
        await worker.Dispatch(CancellationToken.None);
        Assert.Equal(2, (await Read(transient)).Attempts);
        Assert.NotNull((await Read(transient)).CompletedAt);
        await worker.Dispatch(CancellationToken.None);
        await worker.Dispatch(CancellationToken.None);
        Assert.Equal(new[] { transient, transient, permanent }, transport.Attempts);
        Assert.Equal(8, (await Read(permanent)).Attempts);
        Assert.NotNull((await Read(permanent)).DeadAt);
        Assert.Equal(0, (await Read(held)).Attempts);

        Task<Outbox> Read(Guid id) => testDb.Outbox.AsNoTracking().SingleAsync(x => x.TenantId == isolated.TenantA && x.Id == id);
    }

    private sealed class FixtureMailTransport(IConfiguration configuration, Guid transient) : MailTransport(configuration)
    {
        public List<Guid> Attempts { get; } = [];

        public override Task Send(Guid eventId, MailPayload payload, CancellationToken ct)
        {
            Assert.Equal("recipient@taskservice-demo.invalid", payload.To);
            Attempts.Add(eventId);
            return eventId == transient && Attempts.Count(id => id == transient) == 2
                ? Task.CompletedTask
                : Task.FromException(new System.Net.Mail.SmtpException("Synthetic transport failure"));
        }
    }

    [Fact]
    public async Task MailRecoveryScopesFailureMetadataAndKeepsDemoReplayHeld()
    {
        using var environment = Lab.PreserveConnectionEnvironment();
        await using var isolated = new Lab();
        await isolated.InitializeAsync();
        using var admin = isolated.Client("admin-a", mfa: true);
        using var dispatcher = isolated.Client("report-reviewer", mfa: true);
        using var customer = isolated.Client("customer-a");
        await using var testDb = isolated.OpenFixtureDatabase();
        var failed = DateTimeOffset.UtcNow.AddMinutes(-10);
        var first = Guid.NewGuid();
        var other = Guid.NewGuid();
        testDb.Outbox.AddRange(new Outbox(isolated.TenantA, first, "mail_document", "private_payload", failed) { Attempts = 8, DeadAt = failed },
            new Outbox(isolated.TenantB, other, "mail_document", "other_private_payload", failed) { Attempts = 8, DeadAt = failed },
            new Outbox(isolated.TenantA, Guid.NewGuid(), "mail_held", "held_private_payload", failed) { DeadAt = failed });
        await testDb.SaveChangesAsync();
        var path = isolated.Base() + "/mail-recovery";
        var response = await admin.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var json = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("private_payload", json);
        var list = JsonSerializer.Deserialize<JsonElement>(json);
        Assert.False(list.GetProperty("replayEnabled").GetBoolean());
        var entry = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal(first, entry.GetProperty("id").GetGuid());
        Assert.False(entry.GetProperty("mayRetry").GetBoolean());
        var deadAt = entry.GetProperty("deadAt").GetDateTimeOffset();
        Assert.Equal(HttpStatusCode.Forbidden, (await dispatcher.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(Lab.TenantUrl("other") + "/mail-recovery")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await isolated.Post(admin, $"{path}/{first}/commands", new { action = "retry", deadAt })).StatusCode);
        var command = new { action = "acknowledge", deadAt };
        Assert.Equal(HttpStatusCode.NotFound, (await isolated.Post(admin, $"{path}/{other}/commands", command)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await isolated.Post(admin, $"{path}/{first}/commands",
            new { action = "acknowledge", deadAt = deadAt.AddMinutes(-1) })).StatusCode);
        var key = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.OK, (await isolated.Post(admin, $"{path}/{first}/commands", command, key)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await isolated.Post(admin, $"{path}/{first}/commands", command, key)).StatusCode);
        var reviewed = await admin.GetFromJsonAsync<JsonElement>(path);
        Assert.Empty(reviewed.GetProperty("items").EnumerateArray());
        Assert.Single(await testDb.Audit.Where(a => a.TenantId == isolated.TenantA && a.ObjectId == first &&
            a.Action == "mail.recovery.acknowledge").ToListAsync());
        Assert.Null((await testDb.Outbox.AsNoTracking().SingleAsync(j => j.TenantId == isolated.TenantB && j.Id == other)).CompletedAt);

        var replay = Guid.NewGuid();
        testDb.Outbox.Add(new(isolated.TenantA, replay, "mail_document", "synthetic_replay", failed) { Attempts = 8, DeadAt = failed });
        await testDb.SaveChangesAsync();
        using var settings = new TestEnvironment(new()
        {
            ["Demo__Enabled"] = "false", ["Mail__DeliveryMode"] = "enabled",
            ["Mail__Host"] = "localhost", ["Mail__AllowManualReplay"] = "true"
        });
        await using var permittedHost = isolated.IsolatedHost();
        using var permitted = permittedHost.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        permitted.DefaultRequestHeaders.Add("X-Test-Subject", "admin-a");
        permitted.DefaultRequestHeaders.Add("X-Test-Mfa", "1");
        list = await permitted.GetFromJsonAsync<JsonElement>(path);
        entry = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.True(entry.GetProperty("mayRetry").GetBoolean());
        var replayCommand = new { action = "retry", deadAt = entry.GetProperty("deadAt").GetDateTimeOffset() };
        Assert.Equal(HttpStatusCode.OK, (await isolated.Post(permitted, $"{path}/{replay}/commands", replayCommand)).StatusCode);
        var queued = await testDb.Outbox.AsNoTracking().SingleAsync(x => x.TenantId == isolated.TenantA && x.Id == replay);
        Assert.Equal(0, queued.Attempts);
        Assert.Null(queued.DeadAt);
        await testDb.Database.ExecuteSqlInterpolatedAsync($"UPDATE ts.outbox SET dead_at={replayCommand.deadAt}, attempts=8 WHERE tenant_id={isolated.TenantA} AND id={replay}");
        entry = Assert.Single((await permitted.GetFromJsonAsync<JsonElement>(path)).GetProperty("items").EnumerateArray());
        Assert.False(entry.GetProperty("mayRetry").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await isolated.Post(permitted, $"{path}/{replay}/commands", replayCommand)).StatusCode);
    }

    [Fact]
    public async Task ChatHistorySupportsStableOlderPagesAndForwardCatchUp()
    {
        var id = await lab.Insert("assigned", lab.TechA);
        await lab.SeedChatHistory(id);
        using var customer = lab.Client("customer-a");
        using var unrelated = lab.Client("customer-b");
        var url = lab.Base() + "/rooms/customer?requestId=" + id;
        var recent = await customer.GetFromJsonAsync<JsonElement>(url + "&recent=true");
        var items = recent.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(100, items.Length);
        Assert.Equal("Synthetic chat history 6", items[0].GetProperty("body").GetString());
        Assert.Equal("Synthetic chat history 105", items[^1].GetProperty("body").GetString());
        var before = recent.GetProperty("next").GetInt64();
        Assert.Equal(items[0].GetProperty("sequence").GetInt64(), before);
        var previous = await customer.GetFromJsonAsync<JsonElement>(url + "&before=" + before);
        Assert.Equal(JsonValueKind.Null, previous.GetProperty("next").ValueKind);
        Assert.Equal(5, previous.GetProperty("items").GetArrayLength());

        var key = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.Created, (await lab.Post(customer, url, new { body = "Catch-up message" }, key)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await lab.Post(customer, url, new { body = "Catch-up message" }, key)).StatusCode);
        var after = items[^1].GetProperty("sequence").GetInt64();
        var missed = await customer.GetFromJsonAsync<JsonElement>(url + "&after=" + after);
        Assert.Equal("Catch-up message", Assert.Single(missed.GetProperty("items").EnumerateArray()).GetProperty("body").GetString());
        var legacy = await customer.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal("Synthetic chat history 1", legacy.GetProperty("items")[0].GetProperty("body").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await unrelated.GetAsync(url + "&before=" + before)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await customer.GetAsync(url + "&recent=true&after=0")).StatusCode);
    }

    [Fact]
    public Task ServiceFormPolicyPersistsValidatedHistoricalAnswers() => ServiceFormChecks.Verify(lab);

    [Fact]
    public async Task ElectricalCatalogChangesAreOwnerOnlyTenantScopedAndPreserveRequests()
    {
        using var owner = lab.Client("platform-admin", mfa: true);
        using var staff = lab.Client("admin-a", mfa: true);
        using var weak = lab.Client("platform-admin");
        await using var intakeHost = lab.IsolatedHost();
        using var guest = intakeHost.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        const string slug = "elektro-qa";
        const string companies = "/api/v1/platform/companies";
        var path = companies + "/" + slug;
        var tenant = Lab.TenantUrl(slug);
        Assert.Equal(HttpStatusCode.Created, (await lab.Post(owner, companies,
            new { slug, name = "Elektrotechnik QA", accent = "#123456" }, revision: 0)).StatusCode);
        var enable = new { action = "feature", feature = new { key = "service.wallbox", state = "enabled" } };
        foreach (var unauthorized in new[] { staff, weak, guest })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await unauthorized.GetAsync(path + "/features")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(unauthorized, path + "/commands", enable, revision: 1)).StatusCode);
        }
        var features = await owner.GetFromJsonAsync<JsonElement>(path + "/features");
        Assert.Equal(ElectricalFeatures.Registry.Select(feature => feature.Key).Order(StringComparer.Ordinal),
            features.GetProperty("items").EnumerateArray().Select(feature => feature.GetProperty("key").GetString()).Order(StringComparer.Ordinal));
        var form = new NewRequest("Wallbox installieren", "Angebot für die Montage einer Wallbox.", "qa@example.invalid",
            "wallbox", "Test Kunde", "+49 1234567", null);
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(guest, tenant + "/requests", form)).StatusCode);
        var key = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(owner, path + "/commands", enable, key, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(owner, path + "/commands", enable, key, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await lab.Post(owner, path + "/commands", enable, revision: 1)).StatusCode);
        Assert.Contains("wallbox", await guest.GetStringAsync(tenant + "/catalog"));
        Assert.DoesNotContain("wallbox", await guest.GetStringAsync(lab.Base() + "/catalog"));
        var submissionKey = Guid.NewGuid().ToString();
        var created = await lab.Post(guest, tenant + "/requests", form, submissionKey);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var pause = new { action = "feature", feature = new { key = ElectricalFeatures.Intake, state = "disabled" } };
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(owner, path + "/commands", pause, revision: 2)).StatusCode);
        Assert.Empty((await guest.GetFromJsonAsync<JsonElement>(tenant + "/catalog")).EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(guest, tenant + "/requests", form)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(guest, tenant + "/requests",
            new { title = "Altclient", description = "Älteres Formular", email = "qa@example.invalid" })).StatusCode);
        Assert.Equal(await created.Content.ReadAsStringAsync(),
            await (await lab.Post(guest, tenant + "/requests", form, submissionKey)).Content.ReadAsStringAsync());
        var audit = (await owner.GetFromJsonAsync<JsonElement>("/api/v1/platform/audit")).GetProperty("items");
        Assert.Equal(2, audit.EnumerateArray().Count(row => row.GetProperty("slug").GetString() == slug &&
            row.GetProperty("action").GetString() == "feature"));
    }

    [Fact]
    public async Task BulkCompanyFeaturesAreAtomicOwnerOnlyAndReplaySafe()
    {
        using var owner = lab.Client("platform-admin", mfa: true);
        using var staff = lab.Client("admin-a", mfa: true);
        const string slug = "bulk-elektro-qa";
        const string companies = "/api/v1/platform/companies";
        var path = companies + "/" + slug;
        Assert.Equal(HttpStatusCode.Created, (await lab.Post(owner, companies,
            new { slug, name = "Bulk QA", accent = "#123456" }, revision: 0)).StatusCode);
        var changes = new[] { new { key = "service.wallbox", state = "enabled" },
            new { key = ElectricalFeatures.Register, state = "enabled" } };
        var bulk = new { action = "features", features = changes };
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(staff, path + "/commands", bulk, revision: 1)).StatusCode);
        var invalid = new { action = "features", features = new[] {
            changes[0], new { key = "unknown.feature", state = "enabled" } } };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(owner, path + "/commands", invalid, revision: 1)).StatusCode);
        var duplicate = new { action = "features", features = new[] { changes[0], changes[0] } };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(owner, path + "/commands", duplicate, revision: 1)).StatusCode);
        var snapshot = await owner.GetFromJsonAsync<JsonElement>(path + "/features");
        Assert.Equal(1, snapshot.GetProperty("revision").GetInt32());
        Assert.Equal("default", snapshot.GetProperty("items").EnumerateArray()
            .Single(x => x.GetProperty("key").GetString() == "service.wallbox").GetProperty("state").GetString());
        var key = Guid.NewGuid().ToString();
        var first = await lab.Post(owner, path + "/commands", bulk, key, revision: 1);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var replay = await lab.Post(owner, path + "/commands", bulk, key, revision: 1);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await replay.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await lab.Post(owner, path + "/commands", bulk, revision: 1)).StatusCode);
        snapshot = await owner.GetFromJsonAsync<JsonElement>(path + "/features");
        Assert.Equal(2, snapshot.GetProperty("revision").GetInt32());
        foreach (var change in changes)
            Assert.Equal("enabled", snapshot.GetProperty("items").EnumerateArray()
                .Single(x => x.GetProperty("key").GetString() == change.key).GetProperty("state").GetString());
        var audit = (await owner.GetFromJsonAsync<JsonElement>("/api/v1/platform/audit")).GetProperty("items");
        Assert.Equal(2, audit.EnumerateArray().Count(row => row.GetProperty("slug").GetString() == slug &&
            row.GetProperty("action").GetString() == "feature"));
        Assert.Single(audit.EnumerateArray().Where(row => row.GetProperty("slug").GetString() == slug &&
            row.GetProperty("action").GetString() == "features"));
    }

    [Fact]
    public Task ElectricalUpgradePreservesHistoricalCategoriesAndRefusesLossyRollback() => MigrationChecks.ElectricalUpgradeAndRollback();

    [Fact]
    public async Task AssetRegisterProtectsHierarchyScopeRevisionsAndRetainedRecords()
    {
        using var owner = lab.Client("platform-admin", mfa: true);
        using var admin = lab.Client("admin-a", mfa: true);
        using var staff = lab.Client("report-reviewer", mfa: true);
        using var customer = lab.Client("customer-a");
        var path = lab.Base() + "/register";
        const string company = "/api/v1/platform/companies/lab";
        var revision = (await owner.GetFromJsonAsync<JsonElement>(company + "/features")).GetProperty("revision").GetInt32();
        Task<HttpResponseMessage> Set(string state, int rev) => lab.Post(owner, company + "/commands",
            new { action = "feature", feature = new { key = ElectricalFeatures.Register, state } }, revision: rev);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Set("enabled", revision)).StatusCode);
        try
        {
            Task<HttpResponseMessage> Create(string kind, Guid? parentId, string label, string? key = null) =>
                lab.Post(admin, path, new { kind, parentId, label, reference = "Q-19", details = "Test" }, key, revision: 0);
            var key = Guid.NewGuid().ToString();
            var first = await Create("customer", null, "QA Nord", key);
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
            var root = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            Assert.Equal(await first.Content.ReadAsStringAsync(), await (await Create("customer", null, "QA Nord", key)).Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.Conflict, (await Create("customer", null, "Changed", key)).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Create("asset", root, "Ineligible")).StatusCode);
            var structure = await Create("building", root, "Haus A");
            var site = (await structure.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            var asset = await Create("asset", site, "Anlage Q19");
            var id = (await asset.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            var update = new { id, kind = "asset", parentId = site, label = "Anlage Q20", reference = "Q-20", details = "Test" };
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(admin, path, update, revision: 1)).StatusCode);
            Assert.Equal(HttpStatusCode.PreconditionFailed, (await lab.Post(admin, path, update, revision: 1)).StatusCode);
            Assert.Contains(id.ToString(), await admin.GetStringAsync(lab.Base() + "/search?q=q-20"));
            Assert.Contains("Anlage Q20", await staff.GetStringAsync(path + "?parent=" + site));
            Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(staff, path, update, revision: 2)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(path + "?parent=" + id)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(Lab.TenantUrl("other") + "/register?parent=" + id)).StatusCode);
            var passport = await staff.GetFromJsonAsync<JsonElement>(path + "/assets/" + id + "/passport");
            Assert.Equal(id, passport.GetProperty("id").GetGuid());
            Assert.Equal("Anlage Q20", passport.GetProperty("label").GetString());
            Assert.False(passport.TryGetProperty("parentId", out _));
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(path + "/assets/" + site + "/passport")).StatusCode);
        }
        finally { Assert.Equal(HttpStatusCode.OK, (await Set("default",revision + 1)).StatusCode); }
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(path)).StatusCode);
        Assert.DoesNotContain("Anlage Q20", await admin.GetStringAsync(lab.Base() + "/search?q=q-20"));
    }

    private static async Task<bool> IsQueued(HttpClient client, string path, Guid request) =>
        (await client.GetFromJsonAsync<JsonElement>(path)).GetProperty("items").EnumerateArray()
            .Any(item => item.GetProperty("id").GetGuid() == request);

    [Fact]
    public async Task InspectionRecordsRequireScopeEvidenceAndIndependentReview()
    {
        using var owner = lab.Client("platform-admin", mfa: true);
        using var admin = lab.Client("admin-a", mfa: true);
        using var tech = lab.Client("tech-a");
        using var otherTech = lab.Client("tech-chat");
        using var reviewer = lab.Client("report-reviewer", mfa: true);
        using var publisher = lab.Client("report-publisher", mfa: true);
        using var unrelatedCustomer = lab.Client("customer-b");
        using var customer = lab.Client("customer-a");
        const string company = "/api/v1/platform/companies/lab";
        var featureRevision = (await owner.GetFromJsonAsync<JsonElement>(company + "/features")).GetProperty("revision").GetInt32();
        Task<HttpResponseMessage> Set(string state, int rev) => lab.Post(owner, company + "/commands",
            new { action = "features", features = new[] {
                new { key = ElectricalFeatures.Register, state }, new { key = ElectricalFeatures.Inspections, state } } }, revision: rev);
        var request = await lab.Insert("in_progress", lab.TechA);
        var path = lab.Base() + "/requests/" + request + "/inspection";
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Set("enabled", featureRevision)).StatusCode);
        var reviewQueue = lab.Base() + "/requests?view=staff&queue=inspection-review";
        var publicationQueue = lab.Base() + "/requests?view=staff&queue=inspection-publication";
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(reviewQueue)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync(publicationQueue)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await publisher.GetAsync(Lab.TenantUrl("other") +
            "/requests?view=staff&queue=inspection-publication")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reviewer.GetAsync(publicationQueue)).StatusCode);
        try
        {
            async Task<Guid> CreateAsset(string kind, Guid? parent)
            {
                var response = await lab.Post(admin, lab.Base() + "/register",
                    new { kind, parentId = parent, label = "Inspection QA " + kind, reference = "TEST-015", details = "Synthetic" }, revision: 0);
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            }
            var instruments = lab.Base() + "/inspection-instruments";
            var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
            object Instrument(Guid? id, string name, string serial, DateOnly until, bool active = true) => new
            {
                id, name, serial, certificateReference = "CAL-QA-001",
                calibratedOn = day.AddDays(-30), validUntil = until, active
            };
            Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(instruments)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(tech, instruments, Instrument(null, "QA", "QA-REG-001", day.AddDays(30)), revision: 0)).StatusCode);
            var createdTool = await lab.Post(admin, instruments, Instrument(null, "Registered QA meter", "QA-REG-001", day.AddDays(-1)), revision: 0);
            Assert.Equal(HttpStatusCode.Created, createdTool.StatusCode);
            var toolId = (await createdTool.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(admin, instruments, Instrument(null, "Duplicate", "qa-reg-001", day.AddDays(30)), revision: 0)).StatusCode);
            Assert.Contains(toolId.ToString(), await tech.GetStringAsync(instruments + "?q=QA-REG-001"));
            Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync(instruments + "/" + toolId + "/history")).StatusCode);
            var root = await CreateAsset("customer", null);
            var building = await CreateAsset("building", root);
            var asset = await CreateAsset("asset", building);
            var passport = lab.Base() + "/register/assets/" + asset + "/passport";
            Assert.Equal(HttpStatusCode.NotFound, (await tech.GetAsync(passport)).StatusCode);
            Assert.Contains(asset.ToString(), await admin.GetStringAsync(path + "/assets?q=TEST-015"));
            Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync(path + "/assets")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await otherTech.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(Lab.TenantUrl("other") + "/requests/" + request + "/inspection")).StatusCode);
            object Create(Guid target) => new { action = "create", assetId = target, template = "periodic" };
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(admin, path + "/commands", Create(building), revision: 0)).StatusCode);
            var key = Guid.NewGuid().ToString();
            var first = await lab.Post(admin, path + "/commands", Create(asset), key, revision: 0);
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
            Assert.Equal(asset, (await tech.GetFromJsonAsync<JsonElement>(passport)).GetProperty("id").GetGuid());
            Assert.Equal(HttpStatusCode.NotFound, (await otherTech.GetAsync(passport)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync(passport)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await tech.GetAsync(Lab.TenantUrl("other") +
                "/register/assets/" + asset + "/passport")).StatusCode);
            Assert.Equal(await first.Content.ReadAsStringAsync(), await (await lab.Post(admin, path + "/commands", Create(asset), key, revision: 0)).Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.PreconditionFailed, (await lab.Post(admin, path + "/commands", Create(asset), revision: 0)).StatusCode);
            object Evidence(string action, string? assessment, string defects, object? registeredInstrument = null) => new { action, registeredInstrument, evidence = new {
                basis = "Synthetic test plan", instrument = "QA instrument", instrumentId = "QA-001",
                notes = "Synthetic observation", assessment, defects,
                measurements = new[] { new { label = "Test quantity", value = 1.25m, unit = "V", note = "Synthetic" } }
            }};
            var qualifications = lab.Base() + "/inspection-qualifications";
            Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync(qualifications)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await reviewer.GetAsync(qualifications)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(qualifications)).StatusCode);
            var directory = await admin.GetFromJsonAsync<JsonElement>(qualifications);
            var reviewerId = directory.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("name").GetString() == "report-reviewer").GetProperty("id").GetGuid();
            object Qualification(Guid memberId, string scope, bool mayInspect, bool mayReview, DateOnly until) => new
            {
                memberId, title = "Synthetic qualification", evidenceReference = "QUAL-QA-018",
                validFrom = day.AddDays(-30), validUntil = until, scopes = new[] { scope }, mayInspect, mayReview, active = true
            };
            Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(tech, path + "/commands", Evidence("submit", "fail", "Synthetic defect"), revision: 1)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(tech, qualifications,
                Qualification(lab.TechA, "periodic", true, false, day.AddDays(60)), revision: 0)).StatusCode);
            Assert.Equal(HttpStatusCode.Created, (await lab.Post(admin, qualifications,
                Qualification(lab.TechA, "initial", true, false, day.AddDays(60)), revision: 0)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(tech, path + "/commands", Evidence("submit", "fail", "Synthetic defect"), revision: 1)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(admin, qualifications,
                Qualification(lab.TechA, "periodic", true, false, day.AddDays(60)), revision: 1)).StatusCode);
            Assert.Equal(HttpStatusCode.PreconditionFailed, (await lab.Post(admin, qualifications,
                Qualification(lab.TechA, "periodic", true, false, day.AddDays(60)), revision: 1)).StatusCode);
            Assert.Equal(HttpStatusCode.Created, (await lab.Post(admin, qualifications,
                Qualification(reviewerId, "periodic", false, true, day), revision: 0)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await reviewer.GetAsync(reviewQueue)).StatusCode);
            var qHistory = await admin.GetFromJsonAsync<JsonElement>(qualifications + "/" + lab.TechA + "/history");
            Assert.Equal(2, qHistory.GetProperty("items").GetArrayLength());
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(tech, path + "/commands", Evidence("submit", null, ""), revision: 1)).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(tech, path + "/commands", Evidence("submit", "fail", ""), revision: 1)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(tech, path + "/commands", Evidence("save", null, ""), revision: 1)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(tech, path + "/commands", Evidence("submit", "fail", "Synthetic defect"), revision: 2)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(tech, path + "/commands", new { action = "approve", reason = "QA" }, revision: 3)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(reviewer, path + "/commands", new { action = "return", reason = "Clarify test" }, revision: 3)).StatusCode);
            object Link(int revision, DateOnly measuredOn) => new { id = toolId, revision, measuredOn };
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(tech, path + "/commands",
                Evidence("submit", "fail", "Synthetic defect clarified", Link(1, day)), revision: 4)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(admin, instruments,
                Instrument(toolId, "Registered QA meter", "QA-REG-001", day.AddDays(30)), revision: 1)).StatusCode);
            Assert.Equal(HttpStatusCode.PreconditionFailed, (await lab.Post(admin, instruments,
                Instrument(toolId, "Stale", "QA-REG-001", day.AddDays(30)), revision: 1)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(tech, path + "/commands",
                Evidence("submit", "fail", "Synthetic defect clarified", Link(1, day)), revision: 4)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(tech, path + "/commands",
                Evidence("submit", "fail", "Synthetic defect clarified", Link(2, day)), revision: 4)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(admin, instruments,
                Instrument(toolId, "Renamed QA meter", "QA-REG-001", day.AddDays(30), false), revision: 2)).StatusCode);
            Assert.DoesNotContain(toolId.ToString(), await tech.GetStringAsync(instruments + "?q=QA-REG-001"));
            var instrumentHistory = await admin.GetFromJsonAsync<JsonElement>(instruments + "/" + toolId + "/history");
            Assert.Equal(3, instrumentHistory.GetProperty("items").GetArrayLength());
            Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(reviewer, path + "/commands", new { action = "approve", reason = "Documentation reviewed", attested = true }, revision: 5)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(admin, qualifications,
                Qualification(reviewerId, "periodic", false, true, day.AddDays(60)), revision: 1)).StatusCode);
            var available = (await reviewer.GetFromJsonAsync<JsonElement>(lab.Base())).GetProperty("documentQueues");
            Assert.Contains("inspection-review", available.EnumerateArray().Select(x => x.GetString()));
            Assert.True(await IsQueued(reviewer, reviewQueue + "&q=Testvorgang", request));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(reviewer, path + "/commands", new { action = "approve", reason = "Documentation reviewed" }, revision: 5)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(reviewer, path + "/commands", new { action = "approve", reason = "Documentation reviewed", attested = true }, revision: 5)).StatusCode);
            Assert.False(await IsQueued(reviewer, reviewQueue, request));
            Assert.True(await IsQueued(publisher, publicationQueue, request));
            var result = await tech.GetFromJsonAsync<JsonElement>(path);
            Assert.Equal("approved", result.GetProperty("status").GetString());
            var originalPdfPath = path + "/protocols/6/pdf";
            Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync(originalPdfPath)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await otherTech.GetAsync(originalPdfPath)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(path + "/protocols/5/pdf")).StatusCode);
            var originalPdf = await tech.GetByteArrayAsync(originalPdfPath);
            Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(originalPdf[..5]));
            Assert.Equal(Convert.ToHexString(SHA256.HashData(originalPdf)).ToLowerInvariant(), result.GetProperty("protocols")[0].GetProperty("sha256").GetString());
            var publication = lab.Base() + "/requests/" + request + "/inspection-publication";
            string CustomerPdf(int revision) => publication + "/versions/" + revision + "/pdf";
            object Publish(string action, int revision, bool attested = true) => new { action, revision, reason = "Synthetic publication", attested };
            Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync(CustomerPdf(6))).StatusCode);
            var customerView = await customer.GetFromJsonAsync<JsonElement>(publication);
            Assert.Equal(JsonValueKind.Null, customerView.GetProperty("published").ValueKind);
            Assert.False(customerView.TryGetProperty("versions", out _));
            Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(reviewer, publication + "/commands", Publish("publish", 6), revision: 0)).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(publisher, publication + "/commands", Publish("publish", 6, false), revision: 0)).StatusCode);
            var preview = await publisher.GetByteArrayAsync(CustomerPdf(6));
            Assert.NotEqual(Convert.ToHexString(SHA256.HashData(originalPdf)), Convert.ToHexString(SHA256.HashData(preview)));
            Assert.Empty(await lab.InspectionPublicationMail(request));
            var publishKey = Guid.NewGuid().ToString();
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(publisher, publication + "/commands", Publish("publish", 6), key: publishKey, revision: 0)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(publisher, publication + "/commands", Publish("publish", 6), key: publishKey, revision: 0)).StatusCode);
            var firstNotice = Assert.Single(await lab.InspectionPublicationMail(request));
            Assert.False(await IsQueued(publisher, publicationQueue, request));
            Assert.Equal("qa@example.invalid", firstNotice.To);
            Assert.Equal("Melden Sie sich an, um Ihre Dokumente einzusehen: https://localhost/unternehmen/lab/konto", firstNotice.Content);
            Assert.True(await lab.CanDeliverDocumentMail(firstNotice));
            Assert.Equal(preview, await customer.GetByteArrayAsync(CustomerPdf(6)));
            Assert.Equal(HttpStatusCode.NotFound, (await unrelatedCustomer.GetAsync(CustomerPdf(6))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync(originalPdfPath)).StatusCode);

            Assert.Equal("fail", result.GetProperty("evidence").GetProperty("assessment").GetString());
            Assert.Equal("Registered QA meter", result.GetProperty("instrument").GetProperty("name").GetString());
            Assert.Equal(2, result.GetProperty("instrument").GetProperty("revision").GetInt32());
            Assert.Equal("QA-REG-001", result.GetProperty("evidence").GetProperty("instrumentId").GetString());
            Assert.Equal(6, result.GetProperty("history").GetArrayLength());
            Assert.Equal("QUAL-QA-018", result.GetProperty("history")[0].GetProperty("snapshot").GetProperty("qualification").GetProperty("evidenceReference").GetString());
            Assert.Contains("record_correction", result.GetProperty("actions").EnumerateArray().Select(x => x.GetString()));
            Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(tech, path + "/commands", Evidence("save", "pass", ""), revision: 6)).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(tech, path + "/commands",
                new { action = "record_correction", correction = "" }, revision: 6)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(tech, path + "/commands",
                new { action = "record_correction", correction = "Synthetic corrective action" }, revision: 6)).StatusCode);
            Assert.True(await IsQueued(reviewer, reviewQueue, request));
            Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(tech, path + "/commands",
                new { action = "review_correction", reason = "Self review" }, revision: 7)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(reviewer, path + "/commands",
                new { action = "return_correction", reason = "More evidence required" }, revision: 7)).StatusCode);
            Assert.False(await IsQueued(reviewer, reviewQueue, request));
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(tech, path + "/commands",
                new { action = "record_correction", correction = "Synthetic additional evidence" }, revision: 8)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(reviewer, path + "/commands",
                new { action = "review_correction", reason = "Documentation reviewed", attested = true }, revision: 9)).StatusCode);
            Assert.True(await IsQueued(publisher, publicationQueue, request));
            var corrected = await tech.GetFromJsonAsync<JsonElement>(path);
            Assert.Equal("reviewed", corrected.GetProperty("followUp").GetProperty("status").GetString());
            Assert.Equal(2, corrected.GetProperty("protocols").GetArrayLength());
            Assert.Equal(originalPdf, await tech.GetByteArrayAsync(originalPdfPath));
            var correctionPdf = await reviewer.GetByteArrayAsync(path + "/protocols/10/pdf");
            Assert.NotEqual(Convert.ToHexString(SHA256.HashData(originalPdf)), Convert.ToHexString(SHA256.HashData(correctionPdf)));
            Assert.Equal(Convert.ToHexString(SHA256.HashData(correctionPdf)).ToLowerInvariant(), corrected.GetProperty("protocols")[0].GetProperty("sha256").GetString());
            Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync(CustomerPdf(10))).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(publisher, publication + "/commands", Publish("publish", 6), revision: 1)).StatusCode);
            var preference = lab.Base() + "/notification-preferences";
            using var guest = lab.Client();
            using var preferenceCustomer = lab.Client("customer-a", customerRealm: true);
            using var otherPreferenceCustomer = lab.Client("customer-b", customerRealm: true);
            Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync(preference)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(preference)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await preferenceCustomer.PostAsJsonAsync(preference, new { documentEmail = false })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(preferenceCustomer, preference, new { documentEmail = false })).StatusCode);
            try
            {
                Assert.False((await preferenceCustomer.GetFromJsonAsync<JsonElement>(preference)).GetProperty("documentEmail").GetBoolean());
                Assert.True((await otherPreferenceCustomer.GetFromJsonAsync<JsonElement>(preference)).GetProperty("documentEmail").GetBoolean());
                Assert.True((await preferenceCustomer.GetFromJsonAsync<JsonElement>(Lab.TenantUrl("other") + "/notification-preferences"))
                    .GetProperty("documentEmail").GetBoolean());
                Assert.False(await lab.CanDeliverDocumentMail(firstNotice));
                Assert.Equal(HttpStatusCode.OK, (await lab.Post(publisher, publication + "/commands", Publish("publish", 10), revision: 1)).StatusCode);
                Assert.Single(await lab.InspectionPublicationMail(request));
            }
            finally
            {
                Assert.Equal(HttpStatusCode.OK, (await lab.Post(preferenceCustomer, preference, new { documentEmail = true })).StatusCode);
            }
            Assert.False(await lab.CanDeliverDocumentMail(firstNotice));
            Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync(CustomerPdf(6))).StatusCode);
            Assert.Equal(await publisher.GetByteArrayAsync(CustomerPdf(10)), await customer.GetByteArrayAsync(CustomerPdf(10)));
            Assert.Equal(HttpStatusCode.PreconditionFailed, (await lab.Post(publisher, publication + "/commands", Publish("revoke", 10), revision: 1)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(publisher, publication + "/commands", Publish("revoke", 10), revision: 2)).StatusCode);
            Assert.False(await IsQueued(publisher, publicationQueue, request));
            Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync(CustomerPdf(10))).StatusCode);
            Assert.Equal(JsonValueKind.Null, (await customer.GetFromJsonAsync<JsonElement>(publication)).GetProperty("published").ValueKind);
            Assert.Single(await lab.InspectionPublicationMail(request));

            Assert.Equal("approved", corrected.GetProperty("status").GetString());
            Assert.Equal("fail", corrected.GetProperty("evidence").GetProperty("assessment").GetString());
            Assert.Equal(10, corrected.GetProperty("history").GetArrayLength());
            Assert.Empty(corrected.GetProperty("actions").EnumerateArray());
            var schedules = lab.Base() + "/inspection-schedules";
            var deadline = day.AddDays(-3);
            object Plan(string action, Guid? id = null, Guid? sourceRequestId = null, string? kind = null,
                DateOnly? dueOn = null, int intervalMonths = 0, Guid? completedRequestId = null) =>
                new { action, id, sourceRequestId, kind, dueOn, intervalMonths, completedRequestId, note = "Synthetic deadline reasoning" };
            Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync(schedules)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(schedules)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(reviewer, schedules + "/commands",
                Plan("create", sourceRequestId: request, kind: "reinspection", dueOn: deadline), revision: 0)).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(admin, schedules + "/commands",
                Plan("create", sourceRequestId: request, kind: "periodic", dueOn: deadline, intervalMonths: 12), revision: 0)).StatusCode);
            var retest = await lab.Post(admin, schedules + "/commands",
                Plan("create", sourceRequestId: request, kind: "reinspection", dueOn: deadline), revision: 0);
            Assert.Equal(HttpStatusCode.Created, retest.StatusCode);
            var retestId = (await retest.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            Assert.Contains(retestId.ToString(), await reviewer.GetStringAsync(schedules + "?status=overdue"));
            Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(admin, schedules + "/commands",
                Plan("create", sourceRequestId: request, kind: "reinspection", dueOn: deadline), revision: 0)).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(admin, schedules + "/commands",
                Plan("complete", id: retestId, completedRequestId: request), revision: 1)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(admin, schedules + "/commands",
                Plan("reschedule", id: retestId, dueOn: day.AddDays(7)), revision: 1)).StatusCode);
            Assert.Equal(HttpStatusCode.PreconditionFailed, (await lab.Post(admin, schedules + "/commands",
                Plan("cancel", id: retestId), revision: 1)).StatusCode);
            object ExtendedQualification(Guid memberId, bool mayInspect, bool mayReview) => new
            {
                memberId, title = "Synthetic expanded qualification", evidenceReference = "QUAL-QA-019",
                validFrom = day.AddDays(-30), validUntil = day.AddDays(60),
                scopes = new[] { "periodic", "repair" }, mayInspect, mayReview, active = true
            };
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(admin, qualifications, ExtendedQualification(lab.TechA, true, false), revision: 2)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(admin, qualifications, ExtendedQualification(reviewerId, false, true), revision: 2)).StatusCode);
            async Task<Guid> CleanResult(string template)
            {
                var inspectionRequest = await lab.Insert("in_progress", lab.TechA);
                var commandPath = lab.Base() + "/requests/" + inspectionRequest + "/inspection/commands";
                Assert.Equal(HttpStatusCode.Created, (await lab.Post(admin, commandPath, new { action = "create", assetId = asset, template }, revision: 0)).StatusCode);
                Assert.Equal(HttpStatusCode.OK, (await lab.Post(tech, commandPath, Evidence("submit", "pass", ""), revision: 1)).StatusCode);
                Assert.Equal(HttpStatusCode.OK, (await lab.Post(reviewer, commandPath, new { action = "approve", reason = "Synthetic review", attested = true }, revision: 2)).StatusCode);
                return inspectionRequest;
            }
            var repair = await CleanResult("repair");
            var close = await lab.Post(admin, schedules + "/commands", Plan("complete", id: retestId, completedRequestId: repair), revision: 2);
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);
            Assert.Equal("closed", (await close.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
            var recurring = await lab.Post(admin, schedules + "/commands", Plan("create", sourceRequestId: repair, kind: "periodic",
                dueOn: day.AddDays(15), intervalMonths: 12), revision: 0);
            Assert.Equal(HttpStatusCode.Created, recurring.StatusCode);
            var recurringId = (await recurring.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            var periodic = await CleanResult("periodic");
            var next = await lab.Post(admin, schedules + "/commands", Plan("complete", id: recurringId, completedRequestId: periodic), revision: 1);
            Assert.Equal(HttpStatusCode.OK, next.StatusCode);
            var nextPlan = await next.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("open", nextPlan.GetProperty("status").GetString());
            Assert.Equal(periodic, nextPlan.GetProperty("completedRequestId").GetGuid());
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(admin, schedules + "/commands",
                Plan("complete", id: recurringId, completedRequestId: periodic), revision: 2)).StatusCode);
            var planHistory = await admin.GetFromJsonAsync<JsonElement>(schedules + "/" + recurringId + "/history");
            Assert.Equal(2, planHistory.GetProperty("items").GetArrayLength());
            if (Environment.GetEnvironmentVariable("TASKSERVICE_INSPECTION_BROWSER") is { Length: > 0 } browserScript)
            {
                var heldBeforeBrowser = await lab.DemoHeldMail(lab.TenantA);
                await using var db = lab.OpenFixtureDatabase();
                var deadWebhook = new Outbox(lab.TenantA, Guid.NewGuid(), OutboundIntegrations.Kind, "synthetic-held-fixture", DateTimeOffset.UtcNow)
                    { DeadAt = DateTimeOffset.UtcNow, Attempts = 6 };
                db.Outbox.Add(deadWebhook);
                await db.SaveChangesAsync();
                await lab.RunBrowser(browserScript, invoice: false, nativeInspection: true);
                Assert.Equal(heldBeforeBrowser + 9, await lab.DemoHeldMail(lab.TenantA));
                Assert.True(await db.Audit.AnyAsync(entry => entry.TenantId == lab.TenantA && entry.ObjectId == deadWebhook.Id &&
                    entry.Action == "integration.outbound.acknowledge"));
            }
        }
        finally
        {
            var currentRevision = (await owner.GetFromJsonAsync<JsonElement>(company + "/features"))
                .GetProperty("revision").GetInt32();
            Assert.Equal(HttpStatusCode.OK, (await Set("default", currentRevision)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await tech.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task WorkspaceSearchEnforcesRoleAndCompanyPolicy()
    {
        var id = await lab.Insert("assigned", lab.TechA);
        var other = await lab.Insert("assigned", lab.TechChat);
        await using var db = new NpgsqlConnection(lab.Runtime);
        await db.OpenAsync();
        await using (var tx = await db.BeginTransactionAsync())
        {
            await Lab.Scope(db, lab.TenantA);
            await Lab.Execute(db, $"UPDATE ts.requests SET title='Prüfung Straße' WHERE id IN ('{id}','{other}')");
            await Lab.Execute(db, $"UPDATE ts.requests SET description='Spezialmessung',contact_name='KontaktprivatQA',contact_phone='555010987' WHERE id='{id}'");
            await tx.CommitAsync();
        }
        using var admin = lab.Client("admin-a", mfa: true);
        using var tech = lab.Client("tech-a");
        using var customer = lab.Client("customer-a");
        var path = lab.Base() + "/search?q=";
        var own = await tech.GetStringAsync(path + "pruefung");
        Assert.Contains(id.ToString(), own);
        Assert.DoesNotContain(other.ToString(), own);
        Assert.Contains(other.ToString(), await admin.GetStringAsync(path + "strasse"));
        Assert.Contains(id.ToString(), await tech.GetStringAsync(path + "spezialmessung"));
        Assert.Contains(id.ToString(), await tech.GetStringAsync(path + id));
        Assert.DoesNotContain(other.ToString(), await tech.GetStringAsync(path + other));
        Assert.Contains(id.ToString(), await admin.GetStringAsync(path + "kontaktprivatqa"));
        Assert.Contains(id.ToString(), await admin.GetStringAsync(path + "555010987"));
        Assert.DoesNotContain(id.ToString(), await tech.GetStringAsync(path + "kontaktprivatqa"));
        Assert.DoesNotContain(id.ToString(), await tech.GetStringAsync(path + "555010987"));
        Assert.Contains(lab.TechA.ToString(), await admin.GetStringAsync(path + "tech-"));
        Assert.DoesNotContain(lab.TechA.ToString(), await tech.GetStringAsync(path + "tech-"));
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(path + "test")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(Lab.TenantUrl("other") + "/search?q=test")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await tech.GetAsync(path + "x")).StatusCode);
        using var owner = lab.Client("platform-admin", mfa: true);
        const string company = "/api/v1/platform/companies/lab";
        var revision = (await owner.GetFromJsonAsync<JsonElement>(company + "/features")).GetProperty("revision").GetInt32();
        Task<HttpResponseMessage> Set(string state, int rev) => lab.Post(owner, company + "/commands",
            new { action = "feature", feature = new { key = ElectricalFeatures.Search, state } }, revision: rev);
        Assert.Equal(HttpStatusCode.OK, (await Set("disabled", revision)).StatusCode);
        try { Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(path + "tech")).StatusCode); }
        finally { Assert.Equal(HttpStatusCode.OK, (await Set("default", revision + 1)).StatusCode); }
    }

    [Fact]
    public async Task BranchAssignmentsApplyRestrictionsAndProtectTenantBoundaries()
    {
        using var owner = lab.Client("platform-admin", mfa: true);
        using var admin = lab.Client("admin-a", mfa: true);
        using var tech = lab.Client("tech-a");
        const string company = "/api/v1/platform/companies/lab";
        const string otherCompany = "/api/v1/platform/companies/other";
        var endpoint = company + "/branches";
        var search = lab.Base() + "/search?q=qa";
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(endpoint)).StatusCode);
        var snapshot = await owner.GetFromJsonAsync<JsonElement>(endpoint);
        var revision = snapshot.GetProperty("revision").GetInt32();
        object Branch(string operation, Guid? id = null, string? name = null) => new { action = "branch", branch = new { operation, id, name } };
        object Assignment(Guid? id) => new { action = "branch_assignment", branchAssignment = new { member = lab.TechA, branch = id } };
        object Denial(Guid id, string state) => new { action = "scoped_feature",
            scopedFeature = new { scope = "branch", branch = id, key = ElectricalFeatures.Search, state } };
        Task<HttpResponseMessage> Set(object body, int rev) => lab.Post(owner, company + "/commands", body, revision: rev);
        Assert.Equal(HttpStatusCode.OK, (await Set(Branch("create", name: "QA Nord"), revision)).StatusCode);
        revision++;
        snapshot = await owner.GetFromJsonAsync<JsonElement>(endpoint);
        var id = snapshot.GetProperty("branches").EnumerateArray().Single(x => x.GetProperty("name").GetString() == "QA Nord").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Conflict, (await Set(Branch("create", name: "qa nord"), revision)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Set(Assignment(Guid.NewGuid()), revision)).StatusCode);
        var other = await owner.GetFromJsonAsync<JsonElement>(otherCompany + "/branches");
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(owner, otherCompany + "/commands", Branch("archive", id),
            revision: other.GetProperty("revision").GetInt32())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Set(Assignment(id), revision)).StatusCode);
        revision++;
        try
        {
            Assert.Equal(HttpStatusCode.Conflict, (await Set(Branch("archive", id), revision)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await Set(Denial(id, "disabled"), revision)).StatusCode);
            revision++;
            Assert.Equal(HttpStatusCode.NotFound, (await tech.GetAsync(search)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(search)).StatusCode);
            Assert.False((await tech.GetFromJsonAsync<JsonElement>(lab.Base())).GetProperty("searchAvailable").GetBoolean());
            Assert.Equal(HttpStatusCode.OK, (await Set(Branch("rename", id, "QA Nord Neu"), revision)).StatusCode);
            revision++;
        }
        finally
        {
            Assert.Equal(HttpStatusCode.OK, (await Set(Assignment(null), revision)).StatusCode);
            revision++;
            Assert.Equal(HttpStatusCode.OK, (await Set(Denial(id, "default"), revision)).StatusCode);
            revision++;
            Assert.Equal(HttpStatusCode.OK, (await Set(Branch("archive", id), revision)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await tech.GetAsync(search)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Set(Assignment(id), revision + 1)).StatusCode);
    }

    [Fact]
    public async Task ScopedFeaturesRestrictRolesAndMembersWithoutGrantingAccess()
    {
        using var owner = lab.Client("platform-admin", mfa: true);
        using var weak = lab.Client("platform-admin");
        using var admin = lab.Client("admin-a", mfa: true);
        using var tech = lab.Client("tech-a");
        using var customer = lab.Client("customer-a");
        const string company = "/api/v1/platform/companies/lab";
        var path = lab.Base() + "/search?q=qa";
        var endpoint = company + "/scoped-features";
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(endpoint)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await weak.GetAsync(endpoint)).StatusCode);
        var snapshot = await owner.GetFromJsonAsync<JsonElement>(endpoint + "?member=" + lab.TechA);
        Assert.Single(snapshot.GetProperty("staff").EnumerateArray());
        Assert.Equal(lab.TechA, snapshot.GetProperty("staff")[0].GetProperty("id").GetGuid());
        var rev = snapshot.GetProperty("revision").GetInt32();
        object Role(string state) => new { action = "scoped_feature",
            scopedFeature = new { scope = "role", role = "technician", key = ElectricalFeatures.Search, state } };
        object Member(Guid id, string state) => new { action = "scoped_feature",
            scopedFeature = new { scope = "member", member = id, key = ElectricalFeatures.Search, state } };
        Task<HttpResponseMessage> Set(object body, int revision, string? key = null) =>
            lab.Post(owner, company + "/commands", body, key, revision);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Set(Role("enabled"), rev)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Set(Member(Guid.NewGuid(), "disabled"), rev)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(admin, company + "/commands", Role("disabled"), revision: rev)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await tech.GetAsync(path)).StatusCode);
        try
        {
            var key = Guid.NewGuid().ToString();
            Assert.Equal(HttpStatusCode.OK, (await Set(Member(lab.TechA, "disabled"), rev, key)).StatusCode);
            rev++;
            Assert.Equal(HttpStatusCode.OK, (await Set(Member(lab.TechA, "disabled"), rev - 1, key)).StatusCode);
            Assert.Equal(HttpStatusCode.PreconditionFailed, (await Set(Role("disabled"), rev - 1)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await tech.GetAsync(path)).StatusCode);
            Assert.False((await tech.GetFromJsonAsync<JsonElement>(lab.Base())).GetProperty("searchAvailable").GetBoolean());
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await Set(Role("disabled"), rev)).StatusCode);
            rev++;
            Assert.Equal(HttpStatusCode.OK, (await Set(Member(lab.TechA, "default"), rev)).StatusCode);
            rev++;
            Assert.Equal(HttpStatusCode.NotFound, (await tech.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync(Lab.TenantUrl("other") + "/search?q=qa")).StatusCode);
        }
        finally
        {
            Assert.Equal(HttpStatusCode.OK, (await Set(Member(lab.TechA, "default"), rev)).StatusCode);
            rev++;
            Assert.Equal(HttpStatusCode.OK, (await Set(Role("default"), rev)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await tech.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task DispatchUsesBerlinBoundariesAndOnlyReturnsAuthorizedAssignments()
    {
        using var company = lab.Client("admin-a", mfa: true);
        using var tech = lab.Client("tech-a");
        using var otherTech = lab.Client("tech-chat");
        using var customer = lab.Client("customer-a");
        var id = await lab.Insert("assigned", lab.TechA);
        await using var conn = new NpgsqlConnection(lab.Runtime);
        await conn.OpenAsync();
        await using (var tx = await conn.BeginTransactionAsync())
        {
            await Lab.Scope(conn, lab.TenantA);
            await Lab.Execute(conn, $"""
                INSERT INTO ts.appointments (tenant_id,id,request_id,technician_id,starts_at,ends_at,cancelled,arrival_status)
                VALUES ('{lab.TenantA}',gen_random_uuid(),'{id}','{lab.TechA}','2030-03-30T22:55:00Z','2030-03-30T23:15:00Z',false,'planned')
                """);
            await tx.CommitAsync();
        }
        var path = lab.Base() + "/dispatch?date=2030-03-31";
        foreach (var role in new[] { company, tech })
        foreach (var view in new[] { "day", "week", "month" })
        {
            var page = await role.GetFromJsonAsync<JsonElement>(path + "&view=" + view);
            Assert.Contains(page.GetProperty("items").EnumerateArray(), x => x.GetProperty("requestId").GetGuid() == id);
        }
        Assert.DoesNotContain(id.ToString(), await otherTech.GetStringAsync(path));
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await company.GetAsync(Lab.TenantUrl("other") + "/dispatch?date=2030-03-31")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await tech.GetAsync(path + "&view=year")).StatusCode);
        var availability = lab.Base() + "/dispatch/availability?start=2030-03-31T00:00&end=2030-03-31T00:15";
        var roster = (await company.GetFromJsonAsync<JsonElement>(availability)).GetProperty("items").EnumerateArray().ToList();
        Assert.True(roster.Single(x => x.GetProperty("id").GetGuid() == lab.TechA).GetProperty("booked").GetBoolean());
        Assert.False(roster.Single(x => x.GetProperty("id").GetGuid() == lab.TechChat).GetProperty("booked").GetBoolean());
        var single = (await company.GetFromJsonAsync<JsonElement>(availability + "&requestId=" + id))
            .GetProperty("items").EnumerateArray().Single();
        Assert.Equal(lab.TechA, single.GetProperty("id").GetGuid());
        Assert.False(single.GetProperty("booked").GetBoolean()); // A reschedule can overlap its existing slot.
        var withConflict = await lab.Insert("assigned", lab.TechA);
        var blocked = (await company.GetFromJsonAsync<JsonElement>(availability + "&requestId=" + withConflict))
            .GetProperty("items").EnumerateArray().Single();
        Assert.True(blocked.GetProperty("booked").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync(availability + "&requestId=" + id)).StatusCode);
        var foreign = await lab.Insert("assigned", tenant: lab.TenantB);
        Assert.Equal(HttpStatusCode.NotFound, (await company.GetAsync(availability + "&requestId=" + foreign)).StatusCode);
        var adjacent = await company.GetFromJsonAsync<JsonElement>(lab.Base() + "/dispatch/availability?start=2030-03-31T00:15&end=2030-03-31T00:30");
        Assert.False(adjacent.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == lab.TechA).GetProperty("booked").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync(availability)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await company.GetAsync(lab.Base() + "/dispatch/availability?start=2030-03-31T02:15&end=2030-03-31T03:30")).StatusCode);
        using var owner = lab.Client("platform-admin", mfa: true);
        var registry = "/api/v1/platform/companies/lab/features";
        var rev = (await owner.GetFromJsonAsync<JsonElement>(registry)).GetProperty("revision").GetInt32();
        Task<HttpResponseMessage> Set(string state, int revision) => lab.Post(owner, "/api/v1/platform/companies/lab/commands",
            new { action = "feature", feature = new { key = ElectricalFeatures.Dispatch, state } }, revision: revision);
        Assert.Equal(HttpStatusCode.OK, (await Set("disabled", rev)).StatusCode);
        try { Assert.Equal(HttpStatusCode.NotFound, (await tech.GetAsync(path)).StatusCode); }
        finally { Assert.Equal(HttpStatusCode.OK, (await Set("default", rev + 1)).StatusCode); }
    }

    [Fact]
    public async Task WorkingAvailabilityConstrainsAssignmentsAndPreservesExistingBookings()
    {
        using var company = lab.Client("report-reviewer", mfa: true);
        using var technician = lab.Client("availability-tech");
        using var unrelated = lab.Client("tech-a");
        using var customer = lab.Client("customer-a");
        var member = await lab.AddTechnician("availability-tech");
        var foreign = await lab.AddTechnician("availability-other", lab.TenantB);
        var availability = lab.Base() + "/dispatch/working-time/" + member;
        var day = (int)new DateOnly(2031, 2, 11).DayOfWeek;
        var template = new WorkingSchedule(true, [new(day, "09:00", "12:00"), new(day, "13:00", "17:00")],
            [new("2031-02-11T10:00", "2031-02-11T11:00")]);
        var key = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(technician, availability, template, key, revision: 0)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(availability)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await unrelated.GetAsync(availability)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await company.GetAsync(lab.Base() + "/dispatch/working-time/" + foreign)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(company, availability, template, key, revision: 0)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(company, availability, template, key, revision: 0)).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await lab.Post(company, availability, template, revision: 0)).StatusCode);
        var mine = await technician.GetFromJsonAsync<JsonElement>(lab.Base() + "/dispatch/working-time");
        Assert.Equal(1, mine.GetProperty("revision").GetInt32());
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await lab.Post(company, availability, template with { Hours = [new(day, "09:00", "12:00"), new(day, "11:00", "13:00")] }, revision: 1)).StatusCode);

        var ticket = await lab.Insert("triage");
        var request = lab.Request(ticket);
        Task<HttpResponseMessage> Assign(string start, string end) => lab.Post(company, request + "/commands",
            new { action = "assign", technicianId = member, startsAtLocal = start, endsAtLocal = end }, revision: 1);
        var query = lab.Base() + "/dispatch/availability?requestId=" + ticket + "&technicianId=" + member;
        var preview = await company.GetFromJsonAsync<JsonElement>(query + "&start=2031-02-11T10:00&end=2031-02-11T10:30");
        Assert.Equal("absence", Assert.Single(preview.GetProperty("items").EnumerateArray()).GetProperty("unavailable").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await Assign("2031-02-11T10:00", "2031-02-11T10:30")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Assign("2031-02-11T11:30", "2031-02-11T13:30")).StatusCode);
        Assert.Equal("triage", (await company.GetFromJsonAsync<JsonElement>(request)).GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.OK, (await Assign("2031-02-11T11:00", "2031-02-11T11:30")).StatusCode);
        var booked = await technician.GetFromJsonAsync<JsonElement>(request);
        Assert.Equal("scheduled", booked.GetProperty("state").GetString());
        Assert.Equal(member, booked.GetProperty("technicianId").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(company, availability, template with
        {
            Absences = [new("2031-02-11T11:15", "2031-02-11T11:45")]
        }, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(company, request + "/commands",
            new { action = "schedule", moveAppointment = true, startsAtLocal = "2031-02-11T12:15" }, revision: 2)).StatusCode);
        Assert.Equal(booked.GetProperty("appointment").GetProperty("startsAt").GetDateTimeOffset(),
            (await technician.GetFromJsonAsync<JsonElement>(request)).GetProperty("appointment").GetProperty("startsAt").GetDateTimeOffset());
        var customerView = await customer.GetStringAsync(request);
        Assert.DoesNotContain("absences", customerView);
        Assert.DoesNotContain(member.ToString(), customerView);
    }

    [Fact]
    public void WorkingHoursRespectBothBerlinOffsetsAndSplitDays()
    {
        var fold = new WorkingSchedule(true, [new(7, "02:15", "02:45")], []);
        DateTimeOffset Slot(string stamp, string? choice = null) => Workflow.ResolveBerlinSlot(stamp, choice)!.Value;
        Assert.Null(Endpoints.WorkingConflict(fold, Slot("2026-10-25T02:15", "earlier"), Slot("2026-10-25T02:45", "earlier")));
        Assert.Null(Endpoints.WorkingConflict(fold, Slot("2026-10-25T02:15", "later"), Slot("2026-10-25T02:45", "later")));
        Assert.Equal("outside_hours", Endpoints.WorkingConflict(fold, Slot("2026-10-25T02:30", "earlier"),
            Slot("2026-10-25T02:30", "later")));
        var spring = fold with { Hours = [new(7, "01:00", "04:00")] };
        Assert.Null(Endpoints.WorkingConflict(spring, Slot("2027-03-28T01:30"), Slot("2027-03-28T03:30")));
        var overnight = fold with { Hours = [new(6, "23:00", "24:00"), new(7, "00:00", "01:00")] };
        Assert.Null(Endpoints.WorkingConflict(overnight, Slot("2026-10-24T23:30"), Slot("2026-10-25T00:30")));
    }

    [Fact]
    public async Task PlatformShutdownOverridesPlanAndCompanyAndRecordsPolicyHistory()
    {
        using var owner = lab.Client("platform-admin", mfa: true);
        using var staff = lab.Client("admin-a", mfa: true);
        using var weak = lab.Client("platform-admin");
        using var viewer = lab.Client();
        const string root = "/api/v1/platform";
        const string slug = "plan-pruefung";
        var command = root + "/companies/" + slug + "/commands";
        var catalog = Lab.TenantUrl(slug) + "/catalog";
        var exclude = new { withheld = new[] { "service.solar" } };
        var clear = new { withheld = Array.Empty<string>() };
        Assert.Equal(HttpStatusCode.Created, (await lab.Post(owner, root + "/companies",
            new { slug, name = "Solartechnik", accent = "#223344" }, revision: 0)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(owner, command, new { action = "feature",
            feature = new { key = "service.solar", state = "enabled" } }, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(owner, command,
            new { action = "plan", plan = "essential" }, revision: 2)).StatusCode);
        Assert.Contains("solar", await viewer.GetStringAsync(catalog));
        var plan = root + "/policies/essential";
        var global = root + "/policies/global";
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync(plan)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(weak, global, exclude, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(owner, global,
            new { withheld = new[] { "tenant.isolation" } }, revision: 1)).StatusCode);
        var key = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(owner, plan, exclude, key, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(owner, plan, exclude, key, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await lab.Post(owner, plan, clear, revision: 1)).StatusCode);
        Assert.DoesNotContain("solar", await viewer.GetStringAsync(catalog));
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(owner, global, exclude, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(owner, plan, clear, revision: 2)).StatusCode);
        Assert.DoesNotContain("solar", await viewer.GetStringAsync(catalog));
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(owner, global, clear, revision: 2)).StatusCode);
        Assert.Contains("solar", await viewer.GetStringAsync(catalog));
        var state = await owner.GetFromJsonAsync<JsonElement>(plan);
        Assert.Equal(2, state.GetProperty("history").GetArrayLength());
    }

    [Fact]
    public async Task PlatformProvisioningSuspensionAndAuditKeepBusinessDataBehindSeparateDatabaseRole()
    {
        using var platform = lab.Client("platform-admin", mfa: true);
        using var noMfa = lab.Client("platform-admin");
        using var company = lab.Client("admin-a", mfa: true);
        using var guest = lab.Client();
        using var customer = lab.Client("customer-a");
        const string slug = "qa-platform-company";
        const string root = "/api/v1/platform";
        var companyPath = root + "/companies/" + slug + "/commands";
        var create = new { slug, name = "Werkstatt Prüfbetrieb", accent = "#0A6159" };
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(noMfa, root + "/companies", create, revision: 0)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(company, root + "/companies", create, revision: 0)).StatusCode);
        var key = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.Created, (await lab.Post(platform, root + "/companies", create, key, revision: 0)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await lab.Post(platform, root + "/companies", create, key, revision: 0)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(platform, root + "/companies", create, revision: 0)).StatusCode);
        var tenant = await lab.TenantId(slug);
        var request = await lab.Insert("verified", tenant: tenant);
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(Lab.TenantUrl(slug))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await customer.GetAsync(lab.Request(request, slug))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await platform.GetAsync(lab.Request(request, slug))).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await lab.Post(platform, companyPath,
            new { action = "brand", name = "Werkstatt Prüfung", accent = "#1A6159" }, revision: 1)).StatusCode);
        var publicCompany = await guest.GetFromJsonAsync<JsonElement>(Lab.TenantUrl(slug));
        Assert.Equal("#1a6159", publicCompany.GetProperty("accent").GetString());
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await lab.Post(platform, companyPath,
            new { action = "suspend", reason = "Geplante Prüfung" }, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(platform, companyPath,
            new { action = "suspend", reason = "Geplante Prüfung" }, revision: 2)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(Lab.TenantUrl(slug))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync(lab.Request(request, slug))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(platform, companyPath,
            new { action = "activate", reason = "Prüfung abgeschlossen" }, revision: 3)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await customer.GetAsync(lab.Request(request, slug))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(platform, companyPath,
            new { action = "deactivate", reason = "Prüfmandant beendet" }, revision: 4)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync(lab.Request(request, slug))).StatusCode);

        var audit = (await platform.GetFromJsonAsync<JsonElement>(root + "/audit")).GetProperty("items").EnumerateArray();
        Assert.Equal(5, audit.Count(x => x.GetProperty("slug").GetString() == slug));
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(root + "/audit")).StatusCode);
        await using var privileged = new NpgsqlConnection(lab.PlatformConnection);
        await privileged.OpenAsync();
        var blocked = await Assert.ThrowsAsync<PostgresException>(() => Lab.Read<long>(privileged, "select count(*) from ts.requests"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, blocked.SqlState);
        await using var normal = new NpgsqlConnection(lab.Runtime);
        await normal.OpenAsync();
        var blockedAudit = await Assert.ThrowsAsync<PostgresException>(() => Lab.Read<long>(normal, "select count(*) from ts.platform_audit"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, blockedAudit.SqlState);
        var blockedWrite = await Assert.ThrowsAsync<PostgresException>(() =>
            Lab.Execute(normal, "update ts.tenants set name='Forbidden'"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, blockedWrite.SqlState);
    }

    [Fact]
    public async Task PlatformSystemStatusRequiresAssuranceAndReportsOnlySanitizedReadiness()
    {
        const string endpoint = "/api/v1/platform/system-status";
        using var guest = lab.Client();
        using var company = lab.Client("admin-a", mfa: true);
        using var noMfa = lab.Client("platform-admin");
        using var platform = lab.Client("platform-admin", mfa: true);
        using var listener = new MeterListener();
        KeyValuePair<string, object?>[]? captured = null;
        double? elapsed = null;
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Meter.Name == ReleaseGate.MeterName) current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            if (instrument.Name == "taskservice.readiness.checks" && value == 1) captured = tags.ToArray();
        });
        listener.SetMeasurementEventCallback<double>((instrument, value, _, _) =>
        {
            if (instrument.Name == "taskservice.readiness.duration") elapsed = value;
        });
        listener.Start();

        foreach (var actor in new[] { guest, company, noMfa })
            Assert.Equal(HttpStatusCode.Forbidden, (await actor.GetAsync(endpoint)).StatusCode);
        Assert.Null(captured);
        using var response = await platform.GetAsync(endpoint);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var status = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("blocked", status.GetProperty("readiness").GetString());
        Assert.Equal("configuration", status.GetProperty("blockedAt").GetString());
        Assert.False(status.GetProperty("enforced").GetBoolean());
        Assert.True(status.GetProperty("pushHeld").GetBoolean());
        Assert.Equal(new[] { "blockedAt", "checkedAt", "demo", "enforced", "mailHeld", "pushHeld", "readiness" },
            status.EnumerateObject().Select(x => x.Name).Order(StringComparer.Ordinal));
        Assert.NotNull(captured);
        Assert.Equal(new[] { "outcome", "stage" }, captured.Select(x => x.Key));
        Assert.Equal(new object?[] { "blocked", "configuration" }, captured.Select(x => x.Value));
        Assert.True(elapsed >= 0);
    }

    [Fact]
    public async Task DomainClaimRequiresExactFreshTxtAndRetiresOnlyOneTenantRoute()
    {
        const string alias = "lab.customer.example.test";
        using var settings = new TestEnvironment(new()
        {
            ["TenantDomains__RegistryEnabled"] = "true", ["TenantDomains__EnforceHostBindings"] = "true",
            ["TenantDomains__VerifiedAliases__0__Host"] = alias, ["TenantDomains__VerifiedAliases__0__TenantSlug"] = "lab",
            ["TenantDomains__PlatformSuffix"] = "companies.example.test",
            ["TenantDomains__OwnershipResolver"] = "https://resolver.example.test/dns-query"
        });
        using var dns = new FixtureDomainResolver();
        await using var host = lab.IsolatedHost().WithWebHostBuilder(web => web.ConfigureServices(services =>
            services.AddSingleton(new DomainOwnershipResolver(dns))));
        using var owner = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        owner.DefaultRequestHeaders.Add("X-Test-Subject", "platform-admin");
        owner.DefaultRequestHeaders.Add("X-Test-Mfa", "1");
        using var anonymous = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        const string domain = "/api/v1/platform/companies/lab/domains";
        async Task<HttpStatusCode> AliasResponse()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, lab.Base() + "/catalog");
            request.Headers.Host = alias;
            using var result = await anonymous.SendAsync(request);
            return result.StatusCode;
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.GetAsync(domain)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await AliasResponse());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(owner, domain,
            new { action = "reserve", hostname = "admin.companies.example.test" }, revision: 0)).StatusCode);
        using var reserved = await lab.Post(owner, domain, new { action = "reserve", hostname = alias.ToUpperInvariant() }, revision: 0);
        Assert.Equal(HttpStatusCode.Created, reserved.StatusCode);
        var claim = await reserved.Content.ReadFromJsonAsync<JsonElement>();
        var proof = claim.GetProperty("txtValue").GetString()!;
        dns.Name = claim.GetProperty("txtName").GetString()!;
        Assert.Equal("_taskservice-verification." + alias, dns.Name);
        Assert.DoesNotContain(proof, await owner.GetStringAsync(domain));
        const string other = "/api/v1/platform/companies/other/domains";
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(owner, other, new { action = "reserve", hostname = alias }, revision: 0)).StatusCode);
        Assert.DoesNotContain(alias, await owner.GetStringAsync(other));

        var verify = new { action = "verify", hostname = alias };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(owner, domain, verify, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await AliasResponse());
        dns.Text = proof;
        dns.WrongOwner = true;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(owner, domain, verify, revision: 1)).StatusCode);
        dns.WrongOwner = false;
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(owner, domain, verify, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await AliasResponse());
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await lab.Post(owner, domain, verify, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(owner, domain, new { action = "retire", hostname = alias }, revision: 2)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await AliasResponse());
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(lab.Base() + "/catalog")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(owner, other, new { action = "reserve", hostname = alias }, revision: 0)).StatusCode);
    }

    private sealed class FixtureDomainResolver : HttpMessageHandler, IHttpClientFactory
    {
        public string Name { get; set; } = "";
        public string? Text { get; set; }
        public bool WrongOwner { get; set; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("resolver.example.test", request.RequestUri?.Host);
            Assert.Equal("/dns-query", request.RequestUri?.AbsolutePath);
            Assert.Contains(Uri.EscapeDataString(Name), request.RequestUri?.Query);
            Assert.Contains("type=TXT", request.RequestUri?.Query);
            var answer = Text is null ? [] : new[] { new { name = (WrongOwner ? "wrong." : "") + Name + ".", type = 16, data = $"\"{Text}\"" } };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = JsonContent.Create(new { Status = 0, Answer = answer }, options: new JsonSerializerOptions()) });
        }
    }

    [Fact]
    public async Task LinkedCustomerCanCorrectEarlyRequestContactWithoutChangingIdentityOrAssignment()
    {
        using var owner = lab.Client("customer-a", customerRealm: true);
        using var unrelated = lab.Client("customer-b", customerRealm: true);
        using var staff = lab.Client("admin-a", mfa: true);
        using var guest = lab.Client();
        var own = await lab.Insert("verified");
        var assigned = await lab.Insert("assigned", lab.TechA);
        var endpoint = lab.Request(own) + "/contact-correction";
        var change = new RequestContactCorrection("Synthetic updated name", "+49 123456700");
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(staff, endpoint, change, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lab.Post(guest, endpoint, change, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(unrelated, endpoint, change, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lab.Post(owner, Lab.TenantUrl("other") + $"/requests/{own}/contact-correction", change, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await lab.Post(owner, lab.Request(assigned) + "/contact-correction", change, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lab.Post(owner, endpoint, change with { Phone = "no-phone" }, revision: 1)).StatusCode);
        var key = Guid.NewGuid().ToString("D");
        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.OK, (await lab.Post(owner, endpoint, change, key, revision: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await lab.Post(owner, endpoint, change, revision: 1)).StatusCode);
        var current = await owner.GetFromJsonAsync<JsonElement>(lab.Request(own));
        Assert.Equal(2, current.GetProperty("revision").GetInt32());
        Assert.Equal(change.Name, current.GetProperty("contactName").GetString());
        Assert.Equal(change.Phone, current.GetProperty("contactPhone").GetString());
        await using var db = lab.OpenFixtureDatabase();
        var request = await db.Requests.SingleAsync(row => row.TenantId == lab.TenantA && row.Id == own);
        Assert.Equal("qa@example.invalid", request.ContactEmail);
        Assert.Equal("verified", request.State);
        Assert.Null(request.TechnicianId);
        Assert.Equal(1, await db.Audit.CountAsync(item => item.TenantId == lab.TenantA && item.ObjectId == own &&
            item.Action == "privacy.request_contact.corrected"));
    }

    [Fact]
    public async Task PrivacyCasesAreScopedAuditedAndNeverEraseBusinessRecords()
    {
        using var owner = lab.Client("customer-a", customerRealm: true);
        using var unrelated = lab.Client("customer-b", customerRealm: true);
        using var admin = lab.Client("admin-a", mfa: true);
        using var tech = lab.Client("tech-a");
        using var guest = lab.Client();
        var requestId = await lab.Insert("assigned", lab.TechA);
        var endpoint = lab.Request(requestId) + "/privacy/cases";
        var queue = lab.Base() + "/privacy/cases";
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync(endpoint)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(endpoint)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await unrelated.GetAsync(endpoint)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(Lab.TenantUrl("other") + $"/requests/{requestId}/privacy/cases")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync(queue)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync(queue)).StatusCode);
        var key = Guid.NewGuid().ToString("D");
        var created = await lab.Post(owner,endpoint,new PrivacyCaseCreate("erasure"),key);
        Assert.Equal(HttpStatusCode.Created,created.StatusCode);
        var item = (await created.Content.ReadFromJsonAsync<PrivacyCaseView>())!;
        Assert.Equal(item.Id,(await (await lab.Post(owner,endpoint,new PrivacyCaseCreate("erasure"),key)).Content.ReadFromJsonAsync<PrivacyCaseView>())!.Id);
        Assert.Equal(HttpStatusCode.Conflict,(await lab.Post(owner,endpoint,new PrivacyCaseCreate("erasure"))).StatusCode);
        var command = queue + $"/{item.Id}/commands";
        Assert.Equal(HttpStatusCode.Forbidden,(await lab.Post(tech,command,new PrivacyCaseCommand("review",null),revision:1)).StatusCode);
        Assert.Contains((await admin.GetFromJsonAsync<PrivacyCasePage>(queue))!.Items,row=>row.Id==item.Id);
        Assert.Equal(HttpStatusCode.Conflict,(await lab.Post(admin,command,new PrivacyCaseCommand("hold","QA-HOLD"),revision:1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await lab.Post(admin,command,new PrivacyCaseCommand("review",null),revision:1)).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed,(await lab.Post(admin,command,new PrivacyCaseCommand("hold","QA-HOLD"),revision:1)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,(await lab.Post(admin,command,new PrivacyCaseCommand("hold",null),revision:2)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await lab.Post(admin,command,new PrivacyCaseCommand("hold","QA-HOLD"),revision:2)).StatusCode);
        Assert.Equal("hold",Assert.Single((await owner.GetFromJsonAsync<PrivacyCaseView[]>(endpoint))!).State);
        Assert.DoesNotContain("QA-HOLD",await owner.GetStringAsync(endpoint));
        Assert.Equal(HttpStatusCode.Conflict,(await lab.Post(admin,command,new PrivacyCaseCommand("close","QA-CLOSE"),revision:3)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await lab.Post(admin,command,new PrivacyCaseCommand("resume","QA-RESUME"),revision:3)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await lab.Post(admin,command,new PrivacyCaseCommand("close","QA-CLOSE"),revision:4)).StatusCode);
        Assert.Equal("closed",Assert.Single((await owner.GetFromJsonAsync<PrivacyCaseView[]>(endpoint))!).State);
        Assert.DoesNotContain((await admin.GetFromJsonAsync<PrivacyCasePage>(queue))!.Items,row=>row.Id==item.Id);
        Assert.Contains((await admin.GetFromJsonAsync<PrivacyCasePage>(queue+"?closed=true"))!.Items,row=>row.Id==item.Id&&row.DecisionReference=="QA-CLOSE");
        await using var db = lab.OpenFixtureDatabase();
        Assert.Equal("assigned",(await db.Requests.FindAsync(lab.TenantA,requestId))!.State);
        Assert.Equal(5,await db.Audit.CountAsync(row=>row.TenantId==lab.TenantA&&row.ObjectId==item.Id&&row.Action.StartsWith("privacy.case.")));
        await using var runtime = new NpgsqlConnection(lab.Runtime);
        await runtime.OpenAsync();
        Assert.Equal(0L,await Lab.Read<long>(runtime,"SELECT count(*) FROM ts.privacy_cases"));
        await using var tx = await runtime.BeginTransactionAsync();
        await Lab.Scope(runtime,lab.TenantB);
        Assert.Equal(0L,await Lab.Read<long>(runtime,"SELECT count(*) FROM ts.privacy_cases"));
    }

    [Fact]
    public async Task CompanyHandoverInventoryRequiresEffectivePolicyAndCompanyAdministrator()
    {
        using var environment = Lab.PreserveConnectionEnvironment();
        await using var isolated = new Lab();
        await isolated.InitializeAsync();
        using var platform = isolated.Client("platform-admin", mfa: true);
        using var admin = isolated.Client("admin-a", mfa: true);
        using var technician = isolated.Client("tech-a");
        using var customer = isolated.Client("customer-a", customerRealm: true);
        const string company = "/api/v1/platform/companies/lab";
        var endpoint = isolated.Base() + "/handover/inventory";
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(endpoint)).StatusCode);
        var first = await platform.GetFromJsonAsync<JsonElement>(company + "/features");
        Task<HttpResponseMessage> Set(string state, int revision) => isolated.Post(platform, company + "/commands",
            new { action = "feature", feature = new { key = ElectricalFeatures.CompanyHandover, state } }, revision: revision);
        var revision = first.GetProperty("revision").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await Set("enabled", revision)).StatusCode);
        foreach (var actor in new[] { technician, customer, platform })
            Assert.Equal(HttpStatusCode.Forbidden, (await actor.GetAsync(endpoint)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(Lab.TenantUrl("other") + "/handover/inventory")).StatusCode);
        using var response = await admin.GetAsync(endpoint);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("qa@example.invalid", raw);
        Assert.DoesNotContain("Synthetisch", raw);
        Assert.DoesNotContain(isolated.FixtureB.ToString("D"), raw);
        var inventory = JsonSerializer.Deserialize<JsonElement>(raw);
        Assert.Equal("lab", inventory.GetProperty("company").GetProperty("slug").GetString());
        Assert.Contains(inventory.GetProperty("catalog").EnumerateArray(), service => service.GetProperty("id").GetString() == "inspection");
        Assert.Contains(inventory.GetProperty("requests").EnumerateArray(), item => item.GetProperty("id").GetGuid() == isolated.FixtureA);
        await using var db = isolated.OpenFixtureDatabase();
        var administrator = await db.Members.SingleAsync(row => row.TenantId == isolated.TenantA && row.Name == "admin-a");
        var office = new Branch(isolated.TenantA, Guid.NewGuid(), "Synthetic office", true);
        var assignment = new BranchAssignment(isolated.TenantA, administrator.Id, office.Id);
        db.Add(office);
        await db.SaveChangesAsync();
        db.Add(assignment);
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(endpoint)).StatusCode);
        db.Remove(assignment);
        await db.SaveChangesAsync();
        Assert.Equal(1, await db.Audit.CountAsync(item => item.TenantId == isolated.TenantA && item.Action == "company.handover.started"));
        Assert.Equal(HttpStatusCode.OK, (await Set("disabled", revision + 1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(endpoint)).StatusCode);
    }

    [Fact]
    public async Task CustomerRequestDataExportIsPrivateAuditedAndTenantScoped()
    {
        using var owner = lab.Client("customer-a", customerRealm: true);
        using var otherCustomer = lab.Client("customer-b", customerRealm: true);
        using var staff = lab.Client("admin-a", mfa: true);
        using var guest = lab.Client();
        var ownRequest = await lab.Insert("assigned", lab.TechA);
        var outside = await lab.Insert("verified", tenant: lab.TenantB);
        var history = lab.Request(ownRequest) + "/commands";
        const string privateMarker = "Synthetic internal-only note";
        var room = lab.Base() + "/rooms/internal?requestId=" + ownRequest;
        Assert.Equal(HttpStatusCode.Created, (await lab.Post(staff, room, new { body = privateMarker })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lab.Post(staff, history, new { action = "set_priority", priority = "urgent" }, revision: 1)).StatusCode);
        var endpoint = lab.Base() + "/privacy/request-export";
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync(endpoint)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync(endpoint)).StatusCode);
        using var result = await owner.GetAsync(endpoint);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.True(result.Headers.CacheControl?.NoStore);
        Assert.Equal("attachment", result.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("application/json", result.Content.Headers.ContentType?.MediaType);
        var raw = await result.Content.ReadAsStringAsync();
        Assert.DoesNotContain(outside.ToString("D"), raw);
        Assert.DoesNotContain(privateMarker, raw);
        Assert.DoesNotContain("urgent", raw);
        var entries = JsonSerializer.Deserialize<JsonElement>(raw).GetProperty("requests").EnumerateArray().ToArray();
        var record = Assert.Single(entries, item => item.GetProperty("id").GetGuid() == ownRequest);
        Assert.Equal("under_review", record.GetProperty("state").GetString());
        Assert.False(record.TryGetProperty("technicianId", out _));
        Assert.Empty((await otherCustomer.GetFromJsonAsync<JsonElement>(endpoint)).GetProperty("requests").EnumerateArray());
        var foreign = await owner.GetFromJsonAsync<JsonElement>(Lab.TenantUrl("other") + "/privacy/request-export");
        Assert.Contains(foreign.GetProperty("requests").EnumerateArray(), item => item.GetProperty("id").GetGuid() == outside);
        Assert.DoesNotContain(foreign.GetProperty("requests").EnumerateArray(), item => item.GetProperty("id").GetGuid() == ownRequest);
        await using var db = lab.OpenFixtureDatabase();
        Assert.True(await db.Audit.AnyAsync(entry => entry.TenantId == lab.TenantA && entry.Action == "privacy.request_export.started"));
    }

    [Fact]
    public async Task VerifiedPublicAliasEnforcesHostTenantOriginAndCanonicalLogin()
    {
        using var settings = new TestEnvironment(new()
        {
            ["TenantDomains__EnforceHostBindings"] = "true",
            ["TenantDomains__VerifiedAliases__0__Host"] = "electrician.example.test",
            ["TenantDomains__VerifiedAliases__0__TenantSlug"] = "lab"
        });
        await using var host = lab.IsolatedHost();
        using var browser = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        async Task<HttpResponseMessage> Read(string hostname, string path, HttpMethod? method = null)
        {
            using var request = new HttpRequestMessage(method ?? HttpMethod.Get, path);
            request.Headers.Host = hostname;
            return await browser.SendAsync(request);
        }

        const string alias = "electrician.example.test";
        var landing = await Read(alias, "/");
        Assert.Equal(HttpStatusCode.Redirect, landing.StatusCode);
        Assert.Equal("/unternehmen/lab", landing.Headers.Location?.OriginalString);
        var catalog = await Read(alias, lab.Base() + "/catalog");
        Assert.Equal(HttpStatusCode.OK, catalog.StatusCode);
        Assert.True(catalog.Headers.CacheControl?.NoStore);
        var company = await (await Read(alias, lab.Base())).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("lab", company.GetProperty("slug").GetString());
        var login = await Read(alias, "/api/v1/login?returnTo=%2F%2Fother.invalid&mode=workforce");
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Equal("https://localhost/unternehmen/lab/konto", login.Headers.Location?.AbsoluteUri);
        foreach (var path in new[] {"/plattform", "/signin-oidc", "/api/v1/auth/login",
            "/unternehmen/other", "/unternehmen/lab/betrieb", Lab.TenantUrl("other") + "/catalog", lab.Request(lab.FixtureA)})
            Assert.Equal(HttpStatusCode.NotFound, (await Read(alias, path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Read(alias, "/hubs/conversations/negotiate")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Read(alias, lab.Base() + "/requests", HttpMethod.Post)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Read(alias + ":444", lab.Base())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Read("unclaimed.example.test", lab.Base())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Read("localhost", Lab.TenantUrl("other") + "/catalog")).StatusCode);
        if (Environment.GetEnvironmentVariable("TASKSERVICE_ALIAS_BROWSER") is { Length: > 0 } browserScript)
        {
            using var browserSettings = new TestEnvironment(new() { ["PublicBaseUrl"] = "https://canonical.example.test" });
            await lab.RunBrowser(browserScript, invoice: false);
        }
    }

    [Theory]
    [InlineData("Firma.Example.Test", "firma.example.test")]
    [InlineData("büro.example.test", "xn--bro-hoa.example.test")]
    [InlineData("*.example.test", null)]
    [InlineData("example.test/other", null)]
    [InlineData("example.test:443", null)]
    [InlineData("example.test.", null)]
    [InlineData("192.0.2.1", null)]
    [InlineData("example..test", null)]
    public void TenantAliasCanonicalizesDnsNamesAndRejectsOtherHostForms(string value, string? expected) =>
        Assert.Equal(expected, TenantHostBoundary.NormalizeHostname(value));

    [Fact]
    public async Task OutboundCompletionUsesScopedDestinationAndSignsEveryRetry()
    {
        using var environment = Lab.PreserveConnectionEnvironment();
        await using var isolated = new Lab();
        await isolated.InitializeAsync();
        var connection = Guid.NewGuid().ToString("D");
        var otherConnection = Guid.NewGuid().ToString("D");
        var secret = RandomNumberGenerator.GetBytes(32);
        const string endpoint = "https://synthetic.example.test/v1/events";
        var target = $"Integration__Outbound__Destinations__{connection}__";
        using var integration = new TestEnvironment(new()
        {
            ["Demo__Enabled"] = "false", ["Integration__Outbound__Enabled"] = "true",
            [target + "Verified"] = "true", [target + "TenantSlug"] = "lab",
            [target + "Endpoint"] = endpoint, [target + "Secret"] = "whsec_" + Convert.ToBase64String(secret),
            [target + "AllowedEventTypes__0"] = "request.completed",
            [$"Integration__Outbound__Destinations__{otherConnection}__Verified"] = "true",
            [$"Integration__Outbound__Destinations__{otherConnection}__TenantSlug"] = "other"
        });
        using var owner = isolated.Client("platform-admin", mfa: true);
        using var admin = isolated.Client("admin-a", mfa: true);
        using var technician = isolated.Client("tech-a");
        using var reviewer = isolated.Client("report-reviewer", mfa: true);
        using var publisher = isolated.Client("report-publisher", mfa: true);
        const string policyPath = "/api/v1/platform/companies/lab";
        var policy = await owner.GetFromJsonAsync<JsonElement>(policyPath + "/features");
        Assert.Equal(HttpStatusCode.OK, (await isolated.Post(owner, policyPath + "/commands", new
        {
            action = "feature", feature = new { key = ElectricalFeatures.IntegrationOutbound, state = "enabled" }
        }, revision: policy.GetProperty("revision").GetInt32())).StatusCode);

        var request = await isolated.Insert("in_progress", isolated.TechA);
        var requestPath = isolated.Request(request);
        var report = requestPath + "/report/commands";
        Assert.Equal(HttpStatusCode.OK, (await isolated.Post(technician, report, new
        {
            action = "submit", activities = new[] { new { description = "Synthetic work", minutes = 15 } }, result = "Synthetic report"
        }, revision: 0)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await isolated.Post(reviewer, report, new { action = "approve", version = 1 }, revision: 1)).StatusCode);
        Assert.True(await isolated.ProcessReport());
        Assert.Equal(HttpStatusCode.OK, (await isolated.Post(publisher, report, new { action = "publish", version = 1 }, revision: 2)).StatusCode);
        var retryKey = Guid.NewGuid().ToString("D");
        var completion = new { action = "complete" };
        for (var attempt = 0; attempt < 2; attempt++)
            Assert.Equal(HttpStatusCode.OK, (await isolated.Post(admin, requestPath + "/commands", completion, retryKey, 1)).StatusCode);

        await using var database = isolated.OpenFixtureDatabase();
        Task<Outbox> Item() => database.Outbox.AsNoTracking().SingleAsync(job => job.Kind == OutboundIntegrations.Kind);
        var queued = await Item();
        Assert.Equal(isolated.TenantA, queued.TenantId);
        Assert.DoesNotContain("request.completed", queued.Payload);
        var status = isolated.Base() + "/integrations/outbound";
        Assert.Equal(HttpStatusCode.Forbidden, (await technician.GetAsync(status)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(Lab.TenantUrl("other") + "/integrations/outbound")).StatusCode);
        var pending = await admin.GetFromJsonAsync<OutboundDeliveryState>(status);
        Assert.False(pending!.Held);
        Assert.Equal(1, pending.Pending);
        var currentRevision = (await owner.GetFromJsonAsync<JsonElement>(policyPath + "/features")).GetProperty("revision").GetInt32();
        Task<HttpResponseMessage> SetOutboundScope(string state, int revision) => isolated.Post(owner, policyPath + "/commands", new
        {
            action = "scoped_feature", scopedFeature = new { scope = "role", role = "admin", key = ElectricalFeatures.IntegrationOutbound, state }
        }, revision: revision);
        Assert.Equal(HttpStatusCode.OK, (await SetOutboundScope("disabled", currentRevision)).StatusCode);
        Assert.False((await admin.GetFromJsonAsync<JsonElement>(isolated.Base())).GetProperty("outboundIntegrationsAvailable").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(status)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(status + "/failures")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await isolated.Post(admin, status + $"/failures/{queued.Id}/commands",
            new OutboundFailureCommand("retry", DateTimeOffset.UtcNow))).StatusCode);
        var hostServices = isolated.HostServices;
        using var provider = new SyntheticIntegrationRecipient(endpoint, secret, queued.Id, request);
        var config = hostServices.GetRequiredService<IConfiguration>();
        var protection = hostServices.GetRequiredService<IDataProtectionProvider>();
        var transport = new OutboundTransport(provider, config);
        await using var worker = isolated.CreateWorkerServices();
        var dispatcher = new OutboundIntegrationWorker(worker.GetRequiredService<IServiceScopeFactory>(), protection, transport,
            NullLogger<OutboundIntegrationWorker>.Instance);
        await dispatcher.Dispatch(CancellationToken.None);
        await dispatcher.Dispatch(CancellationToken.None);
        Assert.Equal(1, provider.Attempts);
        Assert.Equal(HttpStatusCode.OK, (await SetOutboundScope("default", currentRevision + 1)).StatusCode);
        Assert.True((await admin.GetFromJsonAsync<JsonElement>(isolated.Base())).GetProperty("outboundIntegrationsAvailable").GetBoolean());
        var after = await Item();
        Assert.InRange(after.AvailableAt, DateTimeOffset.UtcNow.AddSeconds(118), DateTimeOffset.UtcNow.AddSeconds(121));
        Assert.Null(after.CompletedAt);
        await database.Outbox.Where(job => job.Id == queued.Id && job.TenantId == isolated.TenantA)
            .ExecuteUpdateAsync(set => set.SetProperty(job => job.AvailableAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        await dispatcher.Dispatch(CancellationToken.None);
        Assert.Equal(2, provider.Attempts);
        var dead = await Item();
        Assert.Null(dead.CompletedAt);
        var failures = status + "/failures";
        Assert.Equal(HttpStatusCode.Forbidden, (await technician.GetAsync(failures)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(Lab.TenantUrl("other") + "/integrations/outbound/failures")).StatusCode);
        var page = await admin.GetFromJsonAsync<OutboundFailurePage>(failures);
        var failure = Assert.Single(page!.Items);
        Assert.Equal(queued.Id, failure.Id);
        Assert.False(failure.MayRetry);
        Assert.Equal(dead.DeadAt, failure.DeadAt);
        Assert.Equal(2, failure.Attempts);
        var resolution = failures + $"/{failure.Id}/commands";
        var replay = new OutboundFailureCommand("retry", failure.DeadAt);
        Assert.Equal(HttpStatusCode.Conflict, (await isolated.Post(admin, resolution, replay)).StatusCode);
        config["Integration:Outbound:AllowManualReplay"] = "true";
        Assert.True(Assert.Single((await admin.GetFromJsonAsync<OutboundFailurePage>(failures))!.Items).MayRetry);
        Assert.Equal(HttpStatusCode.NotFound, (await isolated.Post(admin, resolution,
            replay with { DeadAt = failure.DeadAt.AddSeconds(-1) })).StatusCode);
        var recoveryKey = Guid.NewGuid().ToString("D");
        for (var attempt = 0; attempt < 2; attempt++)
            Assert.Equal(HttpStatusCode.OK, (await isolated.Post(admin, resolution, replay, recoveryKey)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await isolated.Post(admin, resolution, replay)).StatusCode);
        Assert.Null((await Item()).DeadAt);
        await dispatcher.Dispatch(CancellationToken.None);
        Assert.Equal(3, provider.Attempts);
        Assert.NotNull((await Item()).CompletedAt);
        Assert.Equal(1, await database.Audit.CountAsync(entry => entry.TenantId == isolated.TenantA && entry.ObjectId == queued.Id &&
            entry.Action == "integration.outbound.retry"));
        var completed = await admin.GetFromJsonAsync<OutboundDeliveryState>(status);
        Assert.Equal(0, completed!.Pending);
        Assert.NotNull(completed.LastDelivered);
        Assert.True(await database.Audit.AnyAsync(entry => entry.TenantId == isolated.TenantA && entry.ObjectId == queued.Id &&
            entry.Action == "integration.outbound.sent"));
        Assert.Null(OutboundIntegrations.Destination(config, connection, "other"));
    }

    private sealed class SyntheticIntegrationRecipient(string endpoint, byte[] key, Guid id, Guid resource)
        : HttpMessageHandler, IHttpClientFactory
    {
        private byte[]? original;
        public int Attempts { get; private set; }
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(endpoint, request.RequestUri?.AbsoluteUri);
            var raw = await request.Content!.ReadAsByteArrayAsync(ct);
            original ??= raw;
            Assert.Equal(original, raw);
            var eventId = Assert.Single(request.Headers.GetValues("webhook-id"));
            var timestamp = Assert.Single(request.Headers.GetValues("webhook-timestamp"));
            Assert.Equal(id.ToString("D"), eventId);
            byte[] signed = [.. System.Text.Encoding.ASCII.GetBytes($"{eventId}.{timestamp}."), .. raw];
            Assert.Equal("v1," + Convert.ToBase64String(HMACSHA256.HashData(key, signed)),
                Assert.Single(request.Headers.GetValues("webhook-signature")));
            using var body = JsonDocument.Parse(raw);
            Assert.Equal(resource, body.RootElement.GetProperty("resourceId").GetGuid());
            Assert.Equal("lab", body.RootElement.GetProperty("tenant").GetString());
            Assert.Equal(new[] { "state" }, body.RootElement.GetProperty("data").EnumerateObject().Select(x => x.Name));
            return ++Attempts switch
            {
                1 => new(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(120)) } },
                2 => new(HttpStatusCode.UnprocessableEntity),
                _ => new(HttpStatusCode.NoContent),
            };
        }
    }

    [Fact]
    public async Task OpenApi31IsServedAndPlatformAccessRequiresAssurance()
    {
        using var guest = lab.Client();
        using var platform = lab.Client("platform-admin", mfa: true);
        var api = await guest.GetFromJsonAsync<JsonElement>("/api/openapi/v1.json");
        var incoming = api.GetProperty("paths").GetProperty("/api/v1/inbound/{connectionId}").GetProperty("post");
        Assert.Equal("application/json", incoming.GetProperty("requestBody").GetProperty("content").EnumerateObject().First().Name);
        var headers = incoming.GetProperty("parameters").EnumerateArray().Where(x => x.GetProperty("in").GetString() == "header")
            .Select(x => x.GetProperty("name").GetString()).ToArray();
        Assert.Contains("webhook-id", headers);
        Assert.Contains("webhook-timestamp", headers);
        Assert.Contains("webhook-signature", headers);
        var documented = incoming.GetProperty("responses");
        foreach (var status in new[] { "200", "202", "403", "404", "409", "413", "415", "422", "429" })
            Assert.True(documented.TryGetProperty(status, out _), $"Missing webhook response {status}");
        Assert.StartsWith("3.1.", api.GetProperty("openapi").GetString());
        Assert.True(api.GetProperty("paths").TryGetProperty("/api/v1/tenants/{slug}/requests", out _));
        var inbox = api.GetProperty("paths").GetProperty("/api/v1/tenants/{slug}/integrations/inbox").GetProperty("get");
        var inboxResponses = inbox.GetProperty("responses");
        Assert.True(inboxResponses.GetProperty("200").GetProperty("content").TryGetProperty("application/json", out _));
        Assert.True(inboxResponses.TryGetProperty("403", out _));
        Assert.True(inboxResponses.TryGetProperty("404", out _));
        const string mappings = "/api/v1/tenants/{slug}/integrations/connections/{connectionId}/mappings";
        var mappingRead = api.GetProperty("paths").GetProperty(mappings).GetProperty("get").GetProperty("responses");
        Assert.True(mappingRead.GetProperty("200").GetProperty("content").TryGetProperty("application/json", out _));
        var mappingWrite = api.GetProperty("paths").GetProperty(mappings + "/{externalId}/commands").GetProperty("post").GetProperty("responses");
        Assert.True(mappingWrite.GetProperty("201").GetProperty("content").TryGetProperty("application/json", out _));
        Assert.True(mappingWrite.TryGetProperty("409", out _));
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync("/api/v1/platform/overview")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await platform.GetAsync("/api/v1/platform/overview")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await platform.GetAsync(lab.Request(lab.FixtureA))).StatusCode);
    }
}

public sealed class Lab : IAsyncLifetime
{
    private const string Issuer = "https://identity.example.invalid";
    private string admin = "";
    private WebApplicationFactory<Program> factory = null!;
    public string Runtime { get; private set; } = "";
    public string PlatformConnection { get; private set; } = "";
    private string worker = "";
    public Guid TenantA { get; } = Guid.NewGuid();
    public Guid TenantB { get; } = Guid.NewGuid();
    public Guid TechA { get; } = Guid.NewGuid();
    public Guid TechChat { get; } = Guid.NewGuid();
    public Guid FixtureA { get; private set; }
    public Guid FixtureB { get; private set; }
    public static string TenantUrl(string slug = "lab") => $"/api/v1/tenants/{slug}";
    public static string RequestUrl(Guid id, string slug = "lab") => TenantUrl(slug) + $"/requests/{id}";
    public string Base() => TenantUrl("lab");
    public string Request(Guid id, string? slug = null) => RequestUrl(id, slug ?? "lab");

    public async Task InitializeAsync()
    {
        var bootstrap = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TASKSERVICE_TEST_ADMIN_DB")
            ?? throw new InvalidOperationException("Provide a disposable localhost PostgreSQL server."));
        if (bootstrap.Host is not ("127.0.0.1" or "localhost"))
            throw new InvalidOperationException("Tests only run against a disposable local PostgreSQL server.");
        var dbName = "ts_test_" + Guid.NewGuid().ToString("N");
        await using (var conn = new NpgsqlConnection(bootstrap.ConnectionString))
        {
            await conn.OpenAsync();
            await Execute(conn, $"""
                DO $$ BEGIN CREATE ROLE taskservice_api LOGIN PASSWORD 'local-test-only'; EXCEPTION WHEN duplicate_object THEN NULL; END $$;
                DO $$ BEGIN CREATE ROLE taskservice_worker LOGIN PASSWORD 'local-test-only'; EXCEPTION WHEN duplicate_object THEN NULL; END $$;
                DO $$ BEGIN CREATE ROLE taskservice_platform LOGIN PASSWORD 'local-test-only'; EXCEPTION WHEN duplicate_object THEN NULL; END $$;
                """);
            await Execute(conn, $"CREATE DATABASE {dbName}");
        }
        bootstrap.Database = dbName;
        admin = bootstrap.ConnectionString;
        var runtime = new NpgsqlConnectionStringBuilder(admin)
        {
            Username = "taskservice_api", Password = "local-test-only", MaxPoolSize = 10
        };
        Runtime = runtime.ConnectionString;
        worker = new NpgsqlConnectionStringBuilder(Runtime) { Username = "taskservice_worker" }.ConnectionString;
        PlatformConnection = new NpgsqlConnectionStringBuilder(Runtime) { Username = "taskservice_platform" }.ConnectionString;
        await using (var db = new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(admin).Options))
            await db.Database.MigrateAsync();
        await using (var conn = new NpgsqlConnection(admin))
        {
            await conn.OpenAsync();
            await Execute(conn, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "grants.sql")));
            await Execute(conn, $"""
                INSERT INTO ts.tenants VALUES ('{TenantA}','lab','Werkstatt Nord','#0a6159',true),
                                             ('{TenantB}','other','Werkstatt Süd','#0a6159',true);
                """);
            foreach (var (subject, id, role) in new[] { ("admin-a", Guid.NewGuid(), "admin"),
                ("tech-a", TechA, "technician"), ("tech-chat", TechChat, "technician"),
                ("report-reviewer", Guid.NewGuid(), "dispatcher"), ("report-publisher", Guid.NewGuid(), "dispatcher"),
                ("report-author", Guid.NewGuid(), "admin"), ("invoice-uploader", Guid.NewGuid(), "dispatcher") })
                await Execute(conn, $"""
                    INSERT INTO ts.members VALUES ('{TenantA}','{id}','{Actor.SubjectKey(Issuer, subject)}','{subject}','{role}',true)
                    """);
            await Execute(conn, $"""
                INSERT INTO ts.report_permissions
                SELECT m.tenant_id, m.id, p.permission FROM ts.members m JOIN (VALUES
                    ('report-reviewer', 'report.approve'), ('report-publisher', 'report.publish'),
                    ('report-author', 'report.create'), ('report-author', 'report.approve')
                ) p(name, permission) ON p.name = m.name WHERE m.tenant_id = '{TenantA}'
                """);
            await Execute(conn, $"""
                INSERT INTO ts.invoice_permissions
                SELECT m.tenant_id, m.id, p.permission FROM ts.members m JOIN (VALUES
                    ('report-reviewer', 'invoice.approve'), ('report-publisher', 'invoice.publish'),
                    ('invoice-uploader', 'invoice.upload'), ('invoice-uploader', 'invoice.approve')
                ) p(name, permission) ON p.name = m.name WHERE m.tenant_id = '{TenantA}'
                """);
        }
        FixtureA = await Insert("verified");
        FixtureB = await Insert("verified", tenant: TenantB);
        Environment.SetEnvironmentVariable("ConnectionStrings__Runtime", Runtime);
        Environment.SetEnvironmentVariable("ConnectionStrings__Platform", PlatformConnection);
        Environment.SetEnvironmentVariable("PublicBaseUrl", "https://localhost");
        Environment.SetEnvironmentVariable("Mail__Host", "mail.example.invalid");
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(
                new Dictionary<string, string?> { ["Identity:PrivilegedAcr"] = "verified-mfa" }));
            b.ConfigureServices(s =>
            {
                s.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestIdentity>("test", _ => { });
                s.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = "test");
            });
        });
    }

    public WebApplicationFactory<Program> IsolatedHost() => factory.WithWebHostBuilder(_ => { });

    public HttpClient Client(string? subject = null, bool mfa = false, bool customerRealm = false)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });
        if (subject is not null)
            client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
        if (mfa)
            client.DefaultRequestHeaders.Add("X-Test-Mfa", "1");
        if (customerRealm)
            client.DefaultRequestHeaders.Add("X-Test-Customer", "1");
        return client;
    }

    public HubConnection ChatConnection(string subject)
    {
        var client = factory.Server.CreateWebSocketClient();
        client.ConfigureRequest = request =>
        {
            request.Headers["Origin"] = "https://localhost";
            request.Headers["X-Test-Subject"] = subject;
        };
        return new HubConnectionBuilder().WithUrl("https://localhost/hubs/conversations", options =>
        {
            options.SkipNegotiation = true;
            options.Transports = HttpTransportType.WebSockets;
            options.WebSocketFactory = async (context, ct) => await client.ConnectAsync(context.Uri, ct);
        }).Build();
    }

    public Task<HttpResponseMessage> Submit(HttpClient c, string title, string? key = null) =>
        Post(c, Base() + "/requests", new { title, description = "Synthetischer Test", email = "qa@example.invalid" }, key);

    public async Task<HttpResponseMessage> Post(HttpClient c, string path, object body, string? key = null, int? revision = null)
    {
        var state = await c.GetFromJsonAsync<JsonElement>("/api/v1/session");
        using var r = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        r.Headers.Add("X-CSRF-Token", state.GetProperty("csrfToken").GetString());
        r.Headers.Add("Origin", "https://localhost");
        r.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        if (revision is not null)
            r.Headers.TryAddWithoutValidation("If-Match", $"\"r{revision}\"");
        return await c.SendAsync(r);
    }

    public async Task<HttpResponseMessage> Upload(HttpClient client, string path, byte[] content,
        string name = "Rechnung.xml", Guid? id = null, int revision = 0, string? key = null)
    {
        var session = await client.GetFromJsonAsync<JsonElement>("/api/v1/session");
        using var data = new ByteArrayContent(content);
        data.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        var query = id is null ? "" : $"?invoiceId={id}";

        using var request = new HttpRequestMessage(HttpMethod.Post, path + "/upload" + query) { Content = data };
        request.Headers.Add("Origin", "https://localhost");
        request.Headers.Add("X-Invoice-Name", Uri.EscapeDataString(name));
        request.Headers.Add("X-CSRF-Token", session.GetProperty("csrfToken").GetString());
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        request.Headers.TryAddWithoutValidation("If-Match", $"\"r{revision}\"");
        return await client.SendAsync(request);
    }

    public async Task OperateNativeAccount(IServiceProvider services, object command)
    {
        await using var db = new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(admin).Options);
        await NativeAccountOperator.Run(db, services.GetRequiredService<IDataProtectionProvider>(),
            new StringReader(JsonSerializer.Serialize(command)), CancellationToken.None);
    }

    public async Task PreparePushReport(Guid request)
    {
        await using var db = new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(admin).Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE ts.requests
              SET state='in_progress', technician_id=(SELECT id FROM ts.members WHERE tenant_id={TenantA} AND name='push-technician')
              WHERE tenant_id={TenantA} AND id={request};
            INSERT INTO ts.report_permissions (tenant_id, member_id, permission)
            SELECT tenant_id, id, CASE name WHEN 'push-reviewer' THEN 'report.approve' ELSE 'report.publish' END
            FROM ts.members WHERE tenant_id={TenantA} AND name IN ('push-reviewer','push-publisher');
            """);
    }

    internal async Task<(PushReceipt, string)> PushProof(IDataProtectionProvider protection, string endpoint)
    {
        await using var db = new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(admin).Options);
        var hash = PushSubscriptions.Hash(endpoint);
        var row = await db.Set<PushDevice>().SingleAsync(d => d.TenantId == TenantA && d.EndpointHash == hash);
        var proof = new PushReceipt(row.TenantId, row.Id, row.SessionId);
        return (proof, PushSubscriptions.ReceiptProtector(protection).Protect(JsonSerializer.Serialize(proof)));
    }

    public ServiceProvider PushWorkerServices() => new ServiceCollection()
        .AddDbContext<ServiceDb>(options => options.UseNpgsql(worker)).BuildServiceProvider();

    public async Task<bool> PushState(Guid tenant, string expected)
    {
        await using var cn = new NpgsqlConnection(admin);
        await cn.OpenAsync();
        return await Read<bool>(cn, $"SELECT EXISTS (SELECT FROM ts.outbox WHERE tenant_id='{tenant}' AND kind='push_document' AND {expected})");
    }

    public async Task RetryPush(Guid tenant)
    {
        await using var db = new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(admin).Options);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE ts.outbox SET available_at=now() WHERE tenant_id={tenant} AND kind='push_document' AND completed_at IS NULL");
    }

    public async Task<long> DemoHeldMail(Guid tenant)
    {
        await using var cn = new NpgsqlConnection(admin);
        await cn.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM ts.outbox WHERE tenant_id=$1 AND kind='mail_held'", cn);
        command.Parameters.Add(new NpgsqlParameter { Value = tenant });
        return (long)(await command.ExecuteScalarAsync())!;
    }

    public async Task<long> VisibleInvoiceFiles(Guid tenant)
    {
        await using var connection = new NpgsqlConnection(Runtime);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        await Scope(connection, tenant);
        return await Read<long>(connection, "select count(*) from ts.invoice_files");
    }

    public static InvoiceScanner? LocalClamAv() =>
        int.TryParse(Environment.GetEnvironmentVariable("TASKSERVICE_TEST_CLAMAV_PORT"), out var port)
            ? new ClamAvScanner(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["ClamAv:Host"] = "127.0.0.1", ["ClamAv:Port"] = port.ToString() }).Build())
            : null;

    public async Task<bool> ProcessInvoice(InvoiceScanner scanner)
    {
        await using var db = new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(worker).Options);
        return await InvoiceScanWorker.ProcessNext(db, TenantA, scanner, NullLogger.Instance, CancellationToken.None);
    }

    public async Task<bool> ProcessPhoto(InvoiceScanner scanner)
    {
        await using var db = new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(worker).Options);
        return await RequestPhotoScan.ProcessNext(db, TenantA, scanner, NullLogger.Instance, CancellationToken.None);
    }

    public async Task<List<MailPayload>> InspectionPublicationMail(Guid request)
    {
        await using var conn = new NpgsqlConnection(admin);
        await conn.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT payload FROM ts.outbox WHERE tenant_id=$1 AND kind='mail_document'", conn);
        command.Parameters.Add(new NpgsqlParameter { Value = TenantA });
        await using var rows = await command.ExecuteReaderAsync();
        var protector = factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("taskservice-outbox-mail-v1");
        var result = new List<MailPayload>();
        while (await rows.ReadAsync())
        {
            var message = JsonSerializer.Deserialize<MailPayload>(protector.Unprotect(rows.GetString(0)))!;
            if (message.Document is { Kind: "inspection" } notice && notice.RequestId == request)
                result.Add(message);
        }
        return result;
    }

    public async Task<bool> CanDeliverDocumentMail(MailPayload message)
    {
        await using var db = new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(worker).Options);
        return await DocumentNotifications.CanDeliver(db, TenantA, message, CancellationToken.None);
    }

    public async Task<bool> OutboxCompleted(Guid tenant, Guid id)
    {
        await using var db = new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(worker).Options);
        await using var tx = await db.ForTenant(tenant, CancellationToken.None);
        return await db.Outbox.AnyAsync(x => x.TenantId == tenant && x.Id == id && x.CompletedAt != null);
    }

    public async Task<string> TokenFor(Guid request, IServiceProvider? services = null)
    {
        await using var conn = new NpgsqlConnection(admin);
        await conn.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT payload FROM ts.outbox WHERE kind='mail'", conn);
        await using var rows = await command.ExecuteReaderAsync();
        var protector = (services ?? factory.Services).GetRequiredService<IDataProtectionProvider>().CreateProtector("taskservice-outbox-mail-v1");
        while (await rows.ReadAsync())
        {
            var content = JsonSerializer.Deserialize<MailPayload>(protector.Unprotect(rows.GetString(0)))!.Content;
            if (content.Contains(request.ToString()))
                return content[(content.LastIndexOf('#') + 1)..];
        }
        throw new InvalidOperationException("No verification message for test request.");
    }

    public async Task<Guid> TenantId(string slug)
    {
        await using var db = new NpgsqlConnection(admin);
        await db.OpenAsync();
        await using var query = new NpgsqlCommand("select id from ts.tenants where slug=$1", db);
        query.Parameters.Add(new NpgsqlParameter { Value = slug });
        return (Guid)(await query.ExecuteScalarAsync())!;
    }

    public async Task<Guid> Insert(string state, Guid? technician = null, Guid? tenant = null)
    {
        var id = Guid.NewGuid();
        await using var conn = new NpgsqlConnection(admin);
        await conn.OpenAsync();
        var tech = technician is { } t ? $"'{t}'" : "null";
        await Execute(conn, $"""
            INSERT INTO ts.requests (tenant_id,id,title,description,contact_email,customer_key,technician_id,state,revision,created_at)
            VALUES ('{tenant ?? TenantA}','{id}','Testvorgang','Synthetisch','qa@example.invalid',
                    '{Actor.SubjectKey(Issuer, "customer-a")}',{tech},'{state}',1,now())
            """);
        return id;
    }

    public async Task<Guid> AddTechnician(string subject, Guid? tenant = null)
    {
        var id = Guid.NewGuid();
        await using var db = new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(admin).Options);
        db.Members.Add(new(tenant ?? TenantA, id, Actor.SubjectKey(Issuer, subject), subject, "technician", true));
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<(Guid Request, Guid Reinspection)> CreateNativeInspectionFixture(IServiceProvider services, string password)
    {
        const string emailSuffix = "@taskservice-demo.invalid";
        foreach (var (name, role, tenant) in new[]
        {
            ("inspection-admin", "admin", "lab"), ("inspection-tech", "technician", "lab"),
            ("inspection-reviewer", "dispatcher", "lab"), ("inspection-publisher", "dispatcher", "lab"),
            ("inspection-foreign", "admin", "other"), ("inspection-customer", "customer", ""),
            ("inspection-stranger", "customer", "")
        })
            await OperateNativeAccount(services, new
            {
                action = "provision", email = name + emailSuffix, name, role, tenant, password,
                totpSecretHex = role == "customer" ? null : Convert.ToHexString(RandomNumberGenerator.GetBytes(20))
            });

        await using var db = new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(admin).Options);
        var technician = await db.Members.SingleAsync(m => m.TenantId == TenantA && m.Name == "inspection-tech");
        var customerEmail = "inspection-customer" + emailSuffix;
        var customer = await db.NativeAccounts.SingleAsync(a => a.Email == customerEmail);
        var customerKey = Actor.SubjectKey("urn:taskservice:local:v1", customer.Id.ToString("D"));
        var id = await Insert("assigned", technician.Id);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE ts.requests SET customer_key={customerKey}, contact_email={customerEmail}
            WHERE tenant_id={TenantA} AND id={id};
            INSERT INTO ts.report_permissions (tenant_id, member_id, permission)
            SELECT tenant_id, id, CASE name WHEN 'inspection-reviewer' THEN 'report.approve' ELSE 'report.publish' END
            FROM ts.members WHERE tenant_id={TenantA} AND name IN ('inspection-reviewer','inspection-publisher');
            """);
        var failed = DateTimeOffset.UtcNow.AddMinutes(-5);
        var fixtureMail = Workflow.ProtectMail(factory.Services.GetRequiredService<IDataProtectionProvider>(),
            customerEmail, "Synthetic failure", "Synthetic browser failure");
        db.Outbox.Add(new(TenantA, Guid.NewGuid(), "mail_document", fixtureMail, failed)
            { Attempts = 8, DeadAt = failed });
        await db.SaveChangesAsync();
        await SeedChatHistory(id);
        return (id, await Insert("assigned", technician.Id));
    }

    public async Task SeedChatHistory(Guid request)
    {
        await using var db = new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(admin).Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ts.messages (tenant_id,request_id,channel,author,body,sent_at)
            SELECT {TenantA}, {request}, 'customer', 'Test', 'Synthetic chat history ' || n, now()
            FROM generate_series(1,105) n ORDER BY n
            """);
    }

    public async Task RunBrowser(string script, bool invoice, bool nativeInspection = false,
        Dictionary<string, string?>? appSettings = null, Dictionary<string, string>? browserInputs = null,
        bool exposeTestCertificate = false, bool nativeSessions = false,
        Func<IServiceProvider, string, string, Task<Dictionary<string, string>>>? prepare = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var webRoot = Environment.GetEnvironmentVariable("TASKSERVICE_BROWSER_WEBROOT")
            ?? throw new InvalidOperationException("Provide the absolute path to the built web application.");
        using var key = RSA.Create(2048);
        var certificateRequest = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        certificateRequest.CertificateExtensions.Add(names.Build());
        using var certificate = certificateRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        using var nativeEnvironment = nativeInspection || nativeSessions ? new TestEnvironment(new()
        {
            ["Identity__Mode"] = "native", ["Demo__Enabled"] = "true", ["Identity__DemoPasswordOnly"] = "true",
            ["Mail__DeliveryMode"] = "disabled", ["TenantDomains__RegistryEnabled"] = "true"
        }) : null;
        await using var browserHost = factory.WithWebHostBuilder(builder =>
        {
            builder.UseWebRoot(webRoot);
            builder.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
            if (appSettings is not null)
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(appSettings));
            builder.ConfigureServices(services =>
                services.AddSingleton<InvoiceScanner>(LocalClamAv() ?? new FixtureInvoiceScanner(clean: true)));
            if (configureServices is not null) builder.ConfigureServices(configureServices);
            if (nativeInspection || nativeSessions)
                builder.ConfigureServices(services =>
                    services.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = IdentitySessions.Selector));
        });
        browserHost.UseKestrel();
        browserHost.StartServer();
        var origin = browserHost.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!
            .Addresses.Single(x => x.StartsWith("https://127.0.0.1:", StringComparison.Ordinal));
        var password = nativeInspection ? Convert.ToHexString(RandomNumberGenerator.GetBytes(24)) : null;
        var platformTotp = nativeInspection ? Convert.ToHexString(RandomNumberGenerator.GetBytes(20)) : null;
        var (id, reinspection) = password is null ? (await Insert(invoice ? "in_progress" : "assigned", TechA), Guid.Empty)
            : await CreateNativeInspectionFixture(browserHost.Services, password);
        if (nativeInspection)
            await OperateNativeAccount(browserHost.Services, new
            {
                action = "provision", email = "inspection-platform@taskservice-demo.invalid", role = "platform",
                password, totpSecretHex = platformTotp
            });
        var preparedInputs = prepare is null ? null : await prepare(browserHost.Services, origin, certificate.ExportCertificatePem());
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var scanner = LocalClamAv() ?? new FixtureInvoiceScanner(clean: true);
        var dispatch = Task.Run(async () =>
        {
            while (!timeout.IsCancellationRequested)
            {
                if (invoice)
                    await ProcessInvoice(scanner);
                else
                    await ProcessReport();
                if (nativeInspection)
                    await ProcessPhoto(scanner);
                await Task.Delay(500, timeout.Token);
            }
        });

        var args = new ProcessStartInfo("python3") { RedirectStandardOutput = true, RedirectStandardError = true };
        args.ArgumentList.Add(script);
        args.Environment["TASKSERVICE_BROWSER_BASE"] = origin;
        if (exposeTestCertificate) args.Environment["TASKSERVICE_BROWSER_CERTIFICATE"] = certificate.ExportCertificatePem();
        args.Environment["TASKSERVICE_BROWSER_REQUEST"] = id.ToString();
        if (browserInputs is not null)
            foreach (var (name, value) in browserInputs) args.Environment[name] = value;
        if (preparedInputs is not null)
            foreach (var (name, value) in preparedInputs) args.Environment[name] = value;
        if (password is not null)
        {
            args.Environment["TASKSERVICE_BROWSER_PASSWORD"] = password;
            args.Environment["TASKSERVICE_BROWSER_PLATFORM_TOTP"] = platformTotp;
            args.Environment["TASKSERVICE_BROWSER_REINSPECTION_REQUEST"] = reinspection.ToString();
        }
        using var browser = Process.Start(args) ?? throw new InvalidOperationException("Could not start Playwright.");
        var stdout = browser.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = browser.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await browser.WaitForExitAsync(timeout.Token);
            Assert.True(browser.ExitCode == 0, $"{await stdout}\n{await stderr}");
            Console.WriteLine(await stdout);
        }
        finally
        {
            if (!browser.HasExited)
                browser.Kill(entireProcessTree: true);
            await timeout.CancelAsync();
            try { await dispatch; } catch (OperationCanceledException) { }
        }
    }

    public async Task<bool> ProcessReport()
    {
        await using var db = new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(worker).Options);
        return await ReportWorker.ProcessNext(db, TenantA, NullLogger.Instance, CancellationToken.None);
    }

    internal ServiceDb OpenFixtureDatabase() => new(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(admin).Options);
    internal IServiceProvider HostServices => factory.Services;

    internal static TestEnvironment PreserveConnectionEnvironment() => new(new()
    {
        ["ConnectionStrings__Runtime"] = Environment.GetEnvironmentVariable("ConnectionStrings__Runtime"),
        ["ConnectionStrings__Platform"] = Environment.GetEnvironmentVariable("ConnectionStrings__Platform"),
        ["PublicBaseUrl"] = Environment.GetEnvironmentVariable("PublicBaseUrl"),
        ["Mail__Host"] = Environment.GetEnvironmentVariable("Mail__Host")
    });

    internal ServiceProvider CreateWorkerServices() => new ServiceCollection()
        .AddDbContext<ServiceDb>(options => options.UseNpgsql(worker)).BuildServiceProvider();

    public async Task Revoke(Guid id)
    {
        await using var conn = new NpgsqlConnection(admin);
        await conn.OpenAsync();
        await Execute(conn, $"UPDATE ts.members SET active=false WHERE id='{id}' AND tenant_id='{TenantA}'");
    }

    public static async Task Execute(NpgsqlConnection conn, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    public static async Task<T> Read<T>(NpgsqlConnection conn, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        return (T)(await cmd.ExecuteScalarAsync())!;
    }

    public static Task Scope(NpgsqlConnection conn, Guid id) =>
        Execute(conn, $"SELECT set_config('taskservice.tenant','{id}',true)");

    public async Task DisposeAsync()
    {
        if (factory is not null)
            await factory.DisposeAsync();
        if (admin.Length == 0)
            return;
        var database = new NpgsqlConnectionStringBuilder(admin);
        var name = database.Database;
        database.Database = "postgres";
        await using var conn = new NpgsqlConnection(database.ConnectionString);
        await conn.OpenAsync();
        await Execute(conn, $"DROP DATABASE {name} WITH (FORCE)");
    }

    public sealed class TestIdentity(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory log, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, log, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var sub = Request.Headers["X-Test-Subject"].ToString();
            if (sub.Length == 0)
                return Task.FromResult(AuthenticateResult.NoResult());
            var claims = new List<System.Security.Claims.Claim>
                { new("sub", sub), new("ts:issuer", Issuer),
                    new("ts:realm", Request.Headers["X-Test-Customer"] == "1" ? "customer" : IdentitySessions.WorkforceClaim) };
            if (Request.Headers["X-Test-Email"].ToString() is { Length: > 0 } email)
                claims.Add(new("email", email));
            if (Request.Headers["X-Test-Email-Verified"] == "1")
                claims.Add(new("email_verified", "true"));
            if (Request.Headers["X-Test-Mfa"] == "1")
                claims.Add(new(IdentitySessions.AssuranceClaim, "verified-mfa"));
            if (sub == "platform-admin")
                claims.Add(new("taskservice_role", "platform_admin"));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
}

public sealed class FixtureInvoiceScanner(bool clean) : InvoiceScanner
{
    public Task<bool> IsClean(byte[] content, CancellationToken ct) => Task.FromResult(clean);
}

public sealed class UnavailableInvoiceScanner : InvoiceScanner
{
    public Task<bool> IsClean(byte[] content, CancellationToken ct) => throw new IOException("Synthetic scanner outage.");
}

internal sealed class MockPushProvider(string endpoint) : HttpMessageHandler, IHttpClientFactory
{
    public int Attempts { get; private set; }

    public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(endpoint, request.RequestUri?.AbsoluteUri);
        Assert.Equal("vapid", request.Headers.Authorization?.Scheme);
        Assert.Equal("aes128gcm", Assert.Single(request.Content!.Headers.ContentEncoding));
        Assert.DoesNotContain("account-update", await request.Content.ReadAsStringAsync(ct));
        if (++Attempts > 1) return new(HttpStatusCode.Created);
        return new(HttpStatusCode.TooManyRequests)
        {
            Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(120)) }
        };
    }
}

internal sealed class FakeOidcProvider(string issuer, string clientId) : HttpMessageHandler
{
    public SymmetricSecurityKey Key { get; } = new(RandomNumberGenerator.GetBytes(32));
    public string Challenge { get; set; } = "";
    public string Nonce { get; set; } = "";
    public string Subject { get; set; } = "";
    public bool AddMfa { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Assert.Equal(issuer + "/token", request.RequestUri?.AbsoluteUri);
        var body = QueryHelpers.ParseQuery("?" + await request.Content!.ReadAsStringAsync(cancellationToken));
        Assert.Equal("authorization_code", body["grant_type"].ToString());
        Assert.Equal("synthetic-signed-identity", body["code"].ToString());
        Assert.Equal(Challenge, Base64UrlEncoder.Encode(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(body["code_verifier"].ToString()))));
        var now = DateTime.UtcNow;
        List<System.Security.Claims.Claim> claims =
        [
            new System.Security.Claims.Claim("sub", Subject),
            new System.Security.Claims.Claim("nonce", Nonce),
            new System.Security.Claims.Claim("iat", new DateTimeOffset(now).ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64),
            new System.Security.Claims.Claim("acr", "verified-mfa"),
            new System.Security.Claims.Claim("amr", "pwd"),
            new System.Security.Claims.Claim(IdentitySessions.AuthenticationMethodClaim, "mfa")
        ];
        if (AddMfa)
            claims.Add(new("amr", "mfa"));
        var token = new JwtSecurityToken(issuer, clientId, claims, now.AddSeconds(-5), now.AddMinutes(10),
            new SigningCredentials(Key, SecurityAlgorithms.HmacSha256));
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                token_type = "Bearer", access_token = "fixture-access", expires_in = 600,
                id_token = new JwtSecurityTokenHandler().WriteToken(token)
            })
        };
    }
}


internal sealed class TestEnvironment : IDisposable
{
    private readonly Dictionary<string, string?> previous;

    public TestEnvironment(Dictionary<string, string?> variables)
    {
        previous = variables.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        foreach (var (key, value) in variables)
            Environment.SetEnvironmentVariable(key, value);
    }

    public void Dispose()
    {
        foreach (var (key, value) in previous)
            Environment.SetEnvironmentVariable(key, value);
    }
}
