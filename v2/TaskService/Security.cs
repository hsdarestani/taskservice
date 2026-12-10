using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public sealed class CsrfFilter(IAntiforgery antiforgery) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (HttpMethods.IsGet(http.Request.Method))
            return await next(context);

        var origin = http.Request.Headers.Origin.ToString();
        var expected = $"{http.Request.Scheme}://{http.Request.Host}";
        if (!string.Equals(origin, expected, StringComparison.OrdinalIgnoreCase) ||
            !await antiforgery.IsRequestValidAsync(http))
            return ApiProblem.Error(403, "invalid_request_origin", "Die Anfrage konnte nicht bestätigt werden.");
        return await next(context);
    }
}

public sealed record Actor(string Key, Member? Membership, Guid? BranchId = null)
{
    public bool IsCompany => Membership?.Role is "admin" or "dispatcher";
    public bool IsTechnician => Membership?.Role == "technician";

    public Guid[] CustomerOrganizations { get; init; } = [];
    public Guid? PrimaryCustomer { get; init; }
    public bool CanRead(ServiceRequest request) =>
        request.ProspectState is not ("unverified" or "anonymized") &&
        (IsCompany || IsTechnician && request.TechnicianId == Membership!.Id ||
         Key != Guest.Key && (request.ErpCustomerId is { } organization && PrimaryCustomer == organization ||
             request.CustomerKey == Key && (request.ErpCustomerId is null || CustomerOrganizations.Contains(request.ErpCustomerId.Value))));

    public static Actor Guest { get; } = new("guest", null);

    public static string? Subject(ClaimsPrincipal principal)
    {
        var issuer = principal.FindFirstValue("ts:issuer");
        var subject = principal.FindFirstValue("sub");
        return principal.Identity?.IsAuthenticated == true && issuer is { Length: > 0 } && subject is { Length: > 0 }
            ? SubjectKey(issuer, subject)
            : null;
    }

    public static string SubjectKey(string issuer, string subject) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{issuer.Length}:{issuer}{subject}")));

    public static async Task<Actor> Read(ServiceDb db, Tenant tenant, HttpContext http, CancellationToken ct)
    {
        if (Subject(http.User) is not { } key)
            return Guest;
        var demoTenant = http.User.FindFirstValue(DemoPresentation.TenantClaim);
        if (demoTenant is not null && demoTenant != tenant.Id.ToString("D"))
            return Guest;
        if (!IdentitySessions.IsWorkforce(http.User))
        {
            if (tenant.Company.Edition != Editions.Erp) return new(key, null);
            var grants = await ErpCustomerAccess.ActiveGrants(db, tenant, key).Select(x => new { x.CustomerId, x.IsPrimary }).ToArrayAsync(ct);
            return new(key, null)
            {
                CustomerOrganizations = grants.Select(x => x.CustomerId).ToArray(),
                PrimaryCustomer = grants.FirstOrDefault(x => x.IsPrimary)?.CustomerId
            };
        }
        var erpTenant = http.User.FindFirstValue(NativeIdentity.ErpTenantClaim);
        if (erpTenant is not null && erpTenant != tenant.Id.ToString("D")) return Guest;
        var member = await db.Members.AsNoTracking()
            .SingleOrDefaultAsync(m => m.TenantId == tenant.Id && m.SubjectKey == key && m.Active, ct);
        var config = http.RequestServices.GetRequiredService<IConfiguration>();
        if (member is not null && !DemoPresentation.AllowsMembership(http.User, member.Role))
            return Guest;
        if (member?.Role is "admin" or "dispatcher" &&
            !IdentitySessions.HasPrivilegedAssurance(http.User, config) &&
            !(demoTenant is not null && http.User.HasClaim(IdentitySessions.AssuranceClaim, DemoPresentation.WorkforceAssurance)) &&
            !(erpTenant is not null && tenant.Company.Edition == Editions.Erp && ErpOnboarding.StaffEnabled(config)))
            member = null;
        if (member?.Role == "technician" && !ElectricalFeatures.SupportsEdition(tenant, ElectricalFeatures.Dispatch))
            return Guest;

        var branch = member is null ? null : await db.Set<BranchAssignment>().AsNoTracking()
            .Where(a => a.TenantId == tenant.Id && a.MemberId == member.Id).Select(a => a.BranchId).SingleOrDefaultAsync(ct);
        return new(key, member, branch);
    }
}

public static class ApiProblem
{
    public static IResult Error(int status, string code, string detail) =>
        Results.Problem(statusCode: status, type: $"urn:taskservice:problem:{code}", detail: detail,
            extensions: new Dictionary<string, object?> { ["code"] = code });
    public static IResult NotFound() => Error(404, "not_found", "Der angeforderte Vorgang wurde nicht gefunden.");
    public static IResult Denied() => Error(403, "forbidden", "Sie haben keine Berechtigung für diese Aktion.");
}
