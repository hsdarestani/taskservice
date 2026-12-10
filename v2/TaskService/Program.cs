using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaskService.Database;
using TaskService;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);

if (args is ["migrate"])
{
    var migration = builder.Configuration.GetConnectionString("Migration")
        ?? throw new InvalidOperationException("A separate Migration connection string is required.");
    await using var db = new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(migration).Options);
    await db.Database.MigrateAsync();
    return;
}

var protection = builder.Services.AddDataProtection().SetApplicationName("TaskServiceV2");
if (builder.Configuration["DataProtection:KeyDirectory"] is { Length: > 0 } keys)
    protection.PersistKeysToFileSystem(new DirectoryInfo(keys));

string Connection(string name) => builder.Configuration.GetConnectionString(name)
    ?? throw new InvalidOperationException($"Missing {name} connection string.");

if (args is ["native-account"])
{
    if (string.IsNullOrWhiteSpace(builder.Configuration["DataProtection:KeyDirectory"]))
        throw new InvalidOperationException("The shared Data Protection key directory is required.");
    await using var operatorHost = builder.Build();
    await using var db = new ServiceDb(new DbContextOptionsBuilder<ServiceDb>().UseNpgsql(Connection("Migration")).Options);
    try
    {
        await NativeAccountOperator.Run(db, operatorHost.Services.GetRequiredService<IDataProtectionProvider>(),
            Console.In, CancellationToken.None);
        Console.WriteLine("Account operation completed.");
    }
    catch (Exception error)
    {
        Console.Error.WriteLine($"Account operation stopped ({error.GetType().Name}).");
        Environment.ExitCode = 1;
    }
    return;
}

if (args is ["worker"])
{
    builder.Services.AddDbContext<ServiceDb>(options => options.UseNpgsql(Connection("Worker")));
    builder.Services.AddSingleton<WorkerJobMetrics>();
    if (!NativeIdentity.MailHeld(builder.Configuration))
    {
        builder.Services.AddSingleton<MailTransport>();
        builder.Services.AddHostedService<MailWorker>();
    }
    if (PushSettings.Available(builder.Configuration))
    {
        builder.Services.AddHttpClient("web-push", client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(PushTransport.CreateHandler)
            .RemoveAllLoggers();
        builder.Services.AddSingleton<PushTransport>();
        builder.Services.AddHostedService<PushWorker>();
    }
    if (OutboundIntegrations.Enabled(builder.Configuration))
    {
        builder.Services.AddHttpClient("outbound-integrations", client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(PushTransport.CreateHandler).RemoveAllLoggers();
        builder.Services.AddSingleton<OutboundTransport>();
        builder.Services.AddHostedService<OutboundIntegrationWorker>();
    }
    builder.Services.AddHostedService<ReportWorker>();
    builder.Services.AddSingleton<InvoiceScanner, ClamAvScanner>();
    builder.Services.AddHostedService<InvoiceScanWorker>();
    await builder.Build().RunAsync();
    return;
}

builder.Services.AddDbContext<ServiceDb>(options => options.UseNpgsql(Connection("Runtime")));
builder.Services.AddSingleton<InvoiceScanner, ClamAvScanner>();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddSignalR(options =>
{
    options.MaximumParallelInvocationsPerClient = 1;
    options.MaximumReceiveMessageSize = 4 * 1024;
});
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-Token";
    options.Cookie.Name = "__Host-taskservice-csrf";
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.Path = "/";
});
builder.Services.AddSingleton<ReleaseGate>();
builder.Services.AddHttpClient("domain-ownership", client => client.Timeout = TimeSpan.FromSeconds(6))
    .ConfigurePrimaryHttpMessageHandler(PushTransport.CreateHandler).RemoveAllLoggers();
builder.Services.AddSingleton<DomainOwnershipResolver>();
builder.Services.AddHttpClient(ErpRelay.ClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(PushTransport.CreateHandler).RemoveAllLoggers();
builder.Services.AddSingleton<ErpRelay>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    foreach (var (policy, limit) in new[] { ("erp-register", 20), ("erp-proof", 60), ("erp-api", 120), ("erp-self-registration", 10) })
        options.AddPolicy(policy, http => RateLimitPartition.GetFixedWindowLimiter(
            http.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions
            { PermitLimit = limit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.AddPolicy("erp-documents", http => RateLimitPartition.GetFixedWindowLimiter(
        Actor.Subject(http.User) ?? http.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions
        { PermitLimit = 40, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.AddConcurrencyLimiter("logo-upload", limiter => { limiter.PermitLimit = 1; limiter.QueueLimit = 0; });
    options.AddConcurrencyLimiter("invoice-upload", limiter => { limiter.PermitLimit = 3; limiter.QueueLimit = 0; });
    options.AddConcurrencyLimiter("work-photo-upload", limiter => { limiter.PermitLimit = 2; limiter.QueueLimit = 0; });
    options.AddPolicy("platform-status", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions
        { PermitLimit = 12, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.AddPolicy("domain-proof", http => RateLimitPartition.GetFixedWindowLimiter(
        Actor.Subject(http.User) ?? http.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions
        { PermitLimit = 12, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.AddPolicy("company-handover", http => RateLimitPartition.GetConcurrencyLimiter(
        Actor.Subject(http.User) ?? http.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new ConcurrencyLimiterOptions
        { PermitLimit = 1, QueueLimit = 0 }));
    options.AddPolicy("customer-export", http => RateLimitPartition.GetFixedWindowLimiter(
        Actor.Subject(http.User) ?? http.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions
        { PermitLimit = 10, Window = TimeSpan.FromHours(1), QueueLimit = 0 }));
    options.AddPolicy("native-auth", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 16, Window = TimeSpan.FromMinutes(1) }));
    options.AddPolicy("invitations", http => RateLimitPartition.GetFixedWindowLimiter(
        Actor.Subject(http.User) ?? http.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 20,
            Window = TimeSpan.FromMinutes(10),
            QueueLimit = 0
        }));
    options.AddPolicy("incoming-webhook", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 90,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));
    options.AddPolicy("guest", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 8,
            Window = TimeSpan.FromMinutes(5),
            QueueLimit = 0
        }));
});
var nativeIdentity = NativeIdentity.Enabled(builder.Configuration);
var identityConfigured = !nativeIdentity && new[] { "Authority", "ClientId", "ClientSecret" }
    .All(key => !string.IsNullOrWhiteSpace(builder.Configuration[$"Identity:{key}"]));

var authentication = builder.Services.AddAuthentication(IdentitySessions.Selector)
    .AddPolicyScheme(IdentitySessions.Selector, "TaskService session", options => options.ForwardDefaultSelector = IdentitySessions.CookieFor)
    .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, options => ConfigureCookie(options, workforce: false))
    .AddCookie(IdentitySessions.WorkforceCookie, options => ConfigureCookie(options, workforce: true))
    .AddCookie(IdentitySessions.DemoWorkforceCookie, options => ConfigureDemoCookie(options, workforce: true))
    .AddCookie(IdentitySessions.DemoCustomerCookie, options => ConfigureDemoCookie(options, workforce: false))
    .AddScheme<AuthenticationSchemeOptions, ErpManagementHandler>(ErpAuthentication.Management, _ => { })
    .AddScheme<AuthenticationSchemeOptions, ErpAccessHandler>(ErpAuthentication.Access, _ => { });
void ConfigureCookie(CookieAuthenticationOptions options, bool workforce)
{
    IdentitySessions.ConfigureCookie(options, workforce);
    if (nativeIdentity)
        options.Events.OnValidatePrincipal = context => NativeIdentity.ValidateCookie(context, workforce);
}
void ConfigureDemoCookie(CookieAuthenticationOptions options, bool workforce)
{
    IdentitySessions.ConfigureCookie(options, workforce);
    options.Cookie.Name = workforce ? "__Host-taskservice-demo-workforce" : "__Host-taskservice-demo-customer";
    options.ExpireTimeSpan = TimeSpan.FromMinutes(45);
    options.Events.OnValidatePrincipal = context => NativeIdentity.ValidateCookie(context, workforce);
}
if (identityConfigured)
{
    authentication.AddOpenIdConnect(OpenIdConnectDefaults.AuthenticationScheme,
        options => IdentitySessions.ConfigureOidc(options, builder.Configuration, workforce: false));
    authentication.AddOpenIdConnect(IdentitySessions.WorkforceOidc,
        options => IdentitySessions.ConfigureOidc(options, builder.Configuration, workforce: true));
}
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(ErpAuthentication.Management, policy => policy.AddAuthenticationSchemes(ErpAuthentication.Management)
        .RequireAuthenticatedUser().RequireClaim("management_scope"));
    foreach (var (policyName, scope) in new[]
    {
        (ErpAuthentication.Access, ErpAuthentication.TenantScope), (ErpAuthentication.CustomerScope, ErpAuthentication.CustomerScope),
        (ErpAuthentication.RequestScope, ErpAuthentication.RequestScope), (ErpAuthentication.UserScope, ErpAuthentication.UserScope)
    })
        options.AddPolicy(policyName, policy => policy.AddAuthenticationSchemes(ErpAuthentication.Access)
            .RequireAuthenticatedUser().RequireAssertion(context => ErpAuthentication.HasScope(context.User, scope)));
});

var app = builder.Build();
if (ProxyTrust.Options(app.Configuration) is { } proxyOptions)
    app.UseForwardedHeaders(proxyOptions);
if (app.Environment.IsProduction())
    app.UseHsts();
app.UseExceptionHandler();
app.Use(async (http, next) =>
{
    http.Response.Headers["X-Content-Type-Options"] = "nosniff";
    http.Response.Headers["Referrer-Policy"] = "no-referrer";
    http.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; " +
        "object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
    if (http.Request.Path.StartsWithSegments("/api"))
        http.Response.Headers.CacheControl = "no-store";
    if (http.Request.Path == "/sw.js")
        http.Response.Headers.CacheControl = "no-store";
    if (http.Request.Path.StartsWithSegments("/hubs"))
    {
        var origin = http.Request.Headers.Origin.ToString();
        if (!string.Equals(origin, $"{http.Request.Scheme}://{http.Request.Host}", StringComparison.OrdinalIgnoreCase))
        {
            http.Response.StatusCode = 403;
            return;
        }
        http.Response.Headers.CacheControl = "no-store";
    }
    await next();
});
if (TenantHostBoundary.FromConfiguration(app.Configuration) is { } tenantHosts)
    app.Use(tenantHosts.Invoke);
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.Use(async (http, next) =>
{
    if (!DemoPresentation.AllowsRequest(http))
    {
        await ApiProblem.Denied().ExecuteAsync(http);
        return;
    }
    await next();
});
app.UseAuthorization();
app.UseRateLimiter();
app.MapOpenApi("/api/openapi/{documentName}.json");
app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
var enforceRelease = app.Configuration.GetValue<bool>("Operations:RequireProductionReadiness");
app.MapGet("/health/ready", async (ServiceDb db, IOptionsMonitor<OpenIdConnectOptions> oidc, ReleaseGate gate, CancellationToken ct) =>
    (nativeIdentity || identityConfigured) && (enforceRelease ? await gate.Check(db, app.Configuration, oidc, ct) is null
        : await db.Database.CanConnectAsync(ct))
        ? Results.Ok(new { status = "ready" })
        : Results.StatusCode(503));
app.MapGet("/api/v1/session", (HttpContext http, IAntiforgery antiforgery) =>
{
    var canonicalTenantUrl = http.Items[TenantHostBoundary.CanonicalTenantUrl] as string;
    return Results.Ok(new
    {
        signedIn = Actor.Subject(http.User) is not null,
        csrfToken = canonicalTenantUrl is null ? antiforgery.GetAndStoreTokens(http).RequestToken : "",
        email = nativeIdentity ? http.User.FindFirst("email")?.Value : null,
        native = nativeIdentity,
        presentationSession = http.User.HasClaim(claim => claim.Type == DemoPresentation.TenantClaim),
        customerLinks = NativeIdentity.CustomerLinksEnabled(app.Configuration),
        demo = NativeIdentity.Demo(app.Configuration),
        demoTenant = NativeIdentity.Demo(app.Configuration) ? app.Configuration["Routing:DefaultTenantSlug"] : null,
        mailEnabled = !NativeIdentity.MailHeld(app.Configuration),
        canonicalTenantUrl
    });
});
app.MapGet("/api/v1/login", (string? returnTo, string? mode) =>
{
    if (nativeIdentity)
        return Results.LocalRedirect("/anmelden?returnTo=" + Uri.EscapeDataString(SafeReturnPath(returnTo)) +
            (mode == IdentitySessions.WorkforceClaim ? "&mode=workforce" : ""));
    if (!identityConfigured)
        return ApiProblem.Error(503, "identity_unavailable", "Die Anmeldung ist noch nicht konfiguriert.");
    var properties = new AuthenticationProperties { RedirectUri = SafeReturnPath(returnTo) };
    var scheme = mode == IdentitySessions.WorkforceClaim ? IdentitySessions.WorkforceOidc : OpenIdConnectDefaults.AuthenticationScheme;
    return Results.Challenge(properties, [scheme]);
});
app.MapPost("/api/v1/logout", async (HttpContext http, ServiceDb db, CancellationToken ct) =>
{
    if (nativeIdentity)
        await NativeIdentity.RevokeSession(db, http.User, ct);
    // Cookie sign-out clears the selected realm only.
    await http.SignOutAsync(IdentitySessions.CookieFor(http));
    return Results.NoContent();
}).AddEndpointFilter<CsrfFilter>();
if (nativeIdentity)
    app.MapNativeIdentity();
DemoPresentation.Map(app);
Endpoints.MapPushSession(app);
app.MapTaskService();
app.MapHub<ConversationHub>("/hubs/conversations", options =>
{
    options.CloseOnAuthenticationExpiration = true;
    options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets;
});
if (app.Configuration["Routing:DefaultTenantSlug"] is { Length: > 0 and <= 63 } defaultTenant)
    // The canonical root is the product website. Keep the existing default-tenant entry for
    // installed applications and notifications; verified tenant aliases retain their own root.
    app.MapGet("/service", async (ServiceDb db, CancellationToken ct) =>
        await db.ActiveTenants.AnyAsync(t => t.Slug == defaultTenant, ct)
            ? Results.Redirect("/unternehmen/" + Uri.EscapeDataString(defaultTenant))
            : Results.StatusCode(503));
app.MapFallback("/api/{**path}", () => Results.NotFound());
app.MapFallbackToFile("index.html");
await app.RunAsync();

static string SafeReturnPath(string? value)
{
    if (!string.IsNullOrWhiteSpace(value) && value.Length <= 256 && value[0] == '/' &&
        !value.StartsWith("//", StringComparison.Ordinal) && !value.Contains('\\') &&
        !value.Contains('%') && value.All(c => char.IsAsciiLetterOrDigit(c) || "/-".Contains(c)))
        return value;
    return "/";
}

public partial class Program;
