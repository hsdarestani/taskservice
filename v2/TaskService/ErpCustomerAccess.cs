using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

internal static class ErpCustomerAccess
{
    // Call within the target tenant transaction, using the company from the current verified portal context.
    internal static Task<bool> IsGranted(ServiceDb db, Tenant target, Guid currentCompany, Guid customerId,
        ClaimsPrincipal principal, CancellationToken ct)
    {
        if (target.CompanyId != currentCompany || !target.Active || !target.Company.Active ||
            target.Company.Edition != Editions.Erp || IdentitySessions.IsWorkforce(principal) ||
            Actor.Subject(principal) is not { } subject)
            return Task.FromResult(false);

        return db.Set<ErpCustomerGrant>().AnyAsync(grant =>
            grant.CompanyId == currentCompany && grant.TenantId == target.Id && grant.CustomerId == customerId &&
            grant.SubjectKey == subject && grant.RevokedAt == null &&
            db.Set<ErpCustomer>().Any(customer => customer.TenantId == grant.TenantId &&
                customer.Id == grant.CustomerId && customer.Active) &&
            (grant.ContactId == null || db.Set<ErpContact>().Any(contact => contact.TenantId == grant.TenantId &&
                contact.CustomerId == grant.CustomerId && contact.Id == grant.ContactId && contact.Active)), ct);
    }
}
