using Microsoft.EntityFrameworkCore;

namespace TaskService.Database;

public partial class ServiceDb
{
    public IQueryable<Tenant> ActiveTenants => Tenants.Where(x => x.Active && x.Company.Active);

    private static void ConfigureErpEdition(ModelBuilder model)
    {
        model.Entity<Company>().ToTable("companies").HasKey(x => x.Id);
        model.Entity<Tenant>().HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId);
        model.Entity<Tenant>().Navigation(x => x.Company).AutoInclude();

        model.Entity<ErpInstallationCredential>().ToTable("erp_installation_credentials").HasKey(x => x.InstallationId);
        model.Entity<ErpInstallation>().ToTable("erp_installations").HasKey(x => x.Id);
        model.Entity<ErpTenantLink>().ToTable("erp_tenant_links").HasKey(x => x.TenantId);
        model.Entity<ErpRequestReceipt>().ToTable("erp_request_receipts").HasKey(x => new { x.TenantId, x.RequestId });
        model.Entity<ErpSyncStatus>().ToTable("erp_sync_status").HasKey(x => x.TenantId);
        model.Entity<ErpCustomer>().ToTable("erp_customers").HasKey(x => new { x.TenantId, x.Id });
        model.Entity<ErpContact>().ToTable("erp_contacts").HasKey(x => new { x.TenantId, x.CustomerId, x.Id });
        model.Entity<ErpContact>().HasOne<ErpCustomer>().WithMany().HasForeignKey(x => new { x.TenantId, x.CustomerId });
        model.Entity<ErpCustomerInvite>().ToTable("erp_customer_invites").HasKey(x => new { x.TenantId, x.Id });
        model.Entity<ErpStaffLaunch>().ToTable("erp_staff_launches").HasKey(x => new { x.TenantId, x.Id });
        model.Entity<ErpStaffUser>().ToTable("erp_staff_users").HasKey(x => new { x.TenantId, x.InstallationId, x.ExternalId });
        model.Entity<ErpCustomerGrant>().ToTable("erp_customer_grants")
            .HasKey(x => new { x.TenantId, x.CustomerId, x.SubjectKey });
    }
}

public sealed record Company(Guid Id)
{
    public string Edition { get; set; } = Editions.Standalone;
    public bool Active { get; set; } = true;
    public int Revision { get; set; } = 1;
    public string? ExternalScope { get; init; }
    public string? ExternalReference { get; init; }
}

public static class Editions
{
    public const string Standalone = "standalone";
    public const string Erp = "erp";
}

public sealed record ErpInstallation(Guid Id, Guid CompanyId, string ExternalId);
public sealed class ErpInstallationCredential
{
    public required Guid InstallationId { get; init; }
    public byte[]? PublicKey { get; set; }
    public int KeyVersion { get; set; }
    public DateTimeOffset? RegisteredAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public byte[]? CodeDigest { get; set; }
    public DateTimeOffset? CodeExpiresAt { get; set; }

    public void ClearCode()
    {
        CodeDigest = null;
        CodeExpiresAt = null;
    }
}

public sealed record ErpTenantLink(Guid TenantId, Guid CompanyId, Guid InstallationId, string ExternalId);
public sealed record ErpCustomer(Guid TenantId, Guid Id, string ExternalNumber, string Name, bool Active)
{
    public string Name { get; set; } = Name;
    public bool Active { get; set; } = Active;
    public int SourceRevision { get; set; }
}
public sealed record ErpContact(Guid TenantId, Guid CustomerId, Guid Id, string ExternalId, string Name, string? Email, bool Active)
{
    public string Name { get; set; } = Name;
    public string? Email { get; set; } = Email;
    public bool Active { get; set; } = Active;
    public int SourceRevision { get; set; }
}

public sealed record ErpRequestReceipt(Guid TenantId, Guid InstallationId, Guid RequestId, Guid LeaseId,
    string ExternalReference, DateTimeOffset AcknowledgedAt)
{
    public int SourceRevision { get; set; }
}

public sealed record ErpSyncStatus(Guid TenantId, Guid InstallationId)
{
    public DateTimeOffset? LastSuccessAt { get; set; }
    public long FailedOperations { get; set; }
    public string? LastFailureCode { get; set; }
    public DateTimeOffset? LastFailureAt { get; set; }
}
public sealed record ErpCustomerGrant(Guid CompanyId, Guid TenantId, Guid CustomerId, string SubjectKey,
    Guid? ContactId, DateTimeOffset? RevokedAt)
{
    public DateTimeOffset? RevokedAt { get; set; } = RevokedAt;
    public bool IsPrimary { get; init; }
}

public sealed record ErpCustomerInvite(Guid TenantId, Guid Id, Guid CompanyId, Guid CustomerId, Guid ContactId,
    string Email, bool IsPrimary, string? DelegatedBy, byte[] Digest, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt)
{
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed record ErpStaffLaunch(Guid TenantId, Guid Id, Guid InstallationId, string ExternalId, string Name,
    string ExternalRole, int Revision, int CompanyRevision, int KeyVersion, string Nonce, byte[] Digest, DateTimeOffset ExpiresAt)
{
    public DateTimeOffset? UsedAt { get; set; }
}

public sealed record ErpStaffUser(Guid TenantId, Guid InstallationId, string ExternalId, Guid AccountId, Guid MemberId)
{
    public required string ExternalRole { get; set; }
    public int Revision { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}
