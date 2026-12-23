using System.Data;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace TaskService.Database;

public sealed partial class ServiceDb(DbContextOptions<ServiceDb> options) : DbContext(options)
{
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<Member> Members => Set<Member>();
    public DbSet<ServiceRequest> Requests => Set<ServiceRequest>();
    public DbSet<Claim> Claims => Set<Claim>();
    public DbSet<Appointment> Appointments => Set<Appointment>();
    public DbSet<History> History => Set<History>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<Audit> Audit => Set<Audit>();
    public DbSet<Command> Commands => Set<Command>();
    public DbSet<Outbox> Outbox => Set<Outbox>();
    public DbSet<PrivacyCase> PrivacyCases => Set<PrivacyCase>();

    public async Task<IDbContextTransaction> ForTenant(Guid tenantId, CancellationToken ct,
        IsolationLevel isolation = IsolationLevel.ReadCommitted)
    {
        var transaction = await Database.BeginTransactionAsync(isolation, ct);
        try
        {
            await Database.ExecuteSqlInterpolatedAsync(
                $"SELECT set_config('taskservice.tenant', {tenantId.ToString("D")}, true)", ct);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("ts");
        model.Entity<Tenant>().ToTable("tenants").HasKey(x => x.Id);
        model.Entity<Member>().ToTable("members").HasKey(x => new { x.TenantId, x.Id });
        model.Entity<Branch>().ToTable("branches").HasKey(x => new { x.TenantId, x.Id });
        model.Entity<BranchAssignment>().ToTable("branch_assignments").HasKey(x => new { x.TenantId, x.MemberId });
        model.Entity<ServiceRequest>().ToTable("requests").HasKey(x => new { x.TenantId, x.Id });
        model.Entity<ServiceRequest>().Property(x => x.Revision).IsConcurrencyToken();
        model.Entity<Claim>().ToTable("claims").HasKey(x => new { x.TenantId, x.RequestId });
        model.Entity<Appointment>().ToTable("appointments").HasKey(x => new { x.TenantId, x.Id });
        model.Entity<WorkingAvailability>().ToTable("working_availability").HasKey(x => new { x.TenantId, x.TechnicianId });
        model.Entity<WorkingAvailability>().Property(x => x.ScheduleJson).HasColumnType("jsonb");
        model.Entity<History>().ToTable("history").HasKey(x => new { x.TenantId, x.RequestId, x.Revision });
        model.Entity<Message>().ToTable("messages").HasKey(x => new { x.TenantId, x.Sequence });
        model.Entity<Message>().Property(x => x.Sequence).ValueGeneratedOnAdd();
        model.Entity<Audit>().ToTable("audit").HasKey(x => new { x.TenantId, x.Id });
        model.Entity<Command>().ToTable("commands").HasKey(x => new { x.TenantId, x.Actor, x.Operation, x.Key });
        model.Entity<Outbox>().ToTable("outbox").HasKey(x => new { x.TenantId, x.Id });
        model.Entity<PrivacyCase>().ToTable("privacy_cases").HasKey(x => new { x.TenantId, x.Id });
        ConfigureReports(model);
        ConfigureInvoices(model);
        ConfigurePlatform(model);
        model.Entity<FeaturePlan>().ToTable("feature_plans").HasKey(x => x.Code);
        model.Entity<FeaturePolicyHistory>().ToTable("feature_policy_history").HasKey(x => new { x.Scope, x.Revision });
        ConfigureIntake(model);
        ConfigureTeam(model);
        ConfigureIntegration(model);
        model.Entity<RegisterEntry>().ToTable("register_entries").HasKey(x => new { x.TenantId, x.Id });
        model.Entity<InspectionScheduleVersion>().ToTable("inspection_schedule_versions").HasKey(x => new { x.TenantId, x.Id, x.Revision });
        model.Entity<QualificationVersion>().ToTable("qualification_versions").HasKey(x => new { x.TenantId, x.MemberId, x.Revision });
        model.Entity<InstrumentVersion>().ToTable("instrument_versions").HasKey(x => new { x.TenantId, x.Id, x.Revision });
        model.Entity<Inspection>().ToTable("inspections").HasKey(x => new { x.TenantId, x.RequestId });
        model.Entity<Inspection>().Property(x => x.Revision).IsConcurrencyToken();
        model.Entity<InspectionHistory>().ToTable("inspection_history").HasKey(x => new { x.TenantId, x.RequestId, x.Revision });
        model.Entity<InspectionHistory>().HasOne<Inspection>().WithMany().HasForeignKey(x => new { x.TenantId, x.RequestId });
        model.Entity<InspectionProtocolFile>().ToTable("inspection_protocol_files").HasKey(x => new { x.TenantId, x.RequestId, x.Revision });
        model.Entity<InspectionProtocolFile>().HasOne<InspectionHistory>().WithMany().HasForeignKey(x => new { x.TenantId, x.RequestId, x.Revision });
        model.Entity<InspectionCustomerFile>().ToTable("inspection_customer_files").HasKey(x => new { x.TenantId, x.RequestId, x.Revision });
        model.Entity<InspectionCustomerFile>().HasOne<InspectionProtocolFile>().WithMany().HasForeignKey(x => new { x.TenantId, x.RequestId, x.Revision });
        model.Entity<InspectionPublication>().ToTable("inspection_publications").HasKey(x => new { x.TenantId, x.RequestId, x.Sequence });
        model.Entity<NotificationPreference>().ToTable("notification_preferences").HasKey(x => new { x.TenantId, x.CustomerKey });
        model.Entity<CompanyLogo>().ToTable("company_logos").HasKey(x => new { x.TenantId, x.Version });
        model.Entity<TenantDomainClaim>().ToTable("tenant_domain_claims").HasKey(x => x.Hostname);
        model.Entity<PushDevice>().ToTable("push_subscriptions").HasKey(x => new { x.TenantId, x.Id });
        ConfigureNativeIdentity(model);
        ConfigureErpEdition(model);
        model.Entity<ErpPortalRow>().ToTable("erp_portals").HasKey(x => x.TenantId);
        model.Entity<ErpPortalRow>().Property(x => x.AppearanceJson).HasColumnType("jsonb");
        model.Entity<ErpPortalRow>().Property(x => x.StageTwoJson).HasColumnType("jsonb");
        model.Entity<ErpSelfRegistration>().ToTable("erp_self_registrations").HasKey(x => new { x.TenantId, x.Id });
        model.Entity<ErpSelfRegistration>().HasOne<ErpCustomerInvite>().WithMany()
            .HasForeignKey(x => new { x.TenantId, x.InvitationId });
        model.Entity<ErpPortalRow>().Property(x => x.ProspectJson).HasColumnType("jsonb");
        model.Entity<ErpProspectConversion>().ToTable("erp_prospect_conversions").HasKey(x => new { x.TenantId, x.RequestId });
        foreach (var entity in model.Model.GetEntityTypes())
        foreach (var property in entity.GetProperties())
            property.SetColumnName(NameBoundary().Replace(property.Name, "_$1").ToLowerInvariant());
    }

    [GeneratedRegex("(?<!^)([A-Z])")]
    private static partial Regex NameBoundary();
}

public sealed record Tenant(Guid Id, string Slug, string Name, string Accent, bool Active)
{
    public int Revision { get; set; } = 1;
    public int? LogoVersion { get; set; }
    public Guid CompanyId { get; set; }
    public Company Company { get; set; } = null!;
    public string ServiceFormsJson { get; set; } = "{}";
    public string PlanCode { get; set; } = "custom";
    public string[] FeatureOverrides { get; set; } = [];
    public string[] ScopedFeatureDenials { get; set; } = [];
    public string Lifecycle { get; set; } = "active";
    public string Name { get; set; } = Name;
    public string Accent { get; set; } = Accent;
    public bool Active { get; set; } = Active;
}
public sealed record Member(Guid TenantId, Guid Id, string SubjectKey, string Name, string Role, bool Active)
{
    public string Name { get; set; } = Name;
    public string Role { get; set; } = Role;
    public bool Active { get; set; } = Active;
    public int Revision { get; set; } = 1;
}
public sealed class ServiceRequest
{
    public required Guid TenantId { get; init; }
    public required Guid Id { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public required string ContactEmail { get; init; }
    public string IntakeAnswersJson { get; init; } = "[]";
    public string? ServiceCategory { get; init; }
    public string? ContactName { get; set; }
    public string? ContactPhone { get; set; }
    public string? CustomerKey { get; set; }
    public Guid? ErpCustomerId { get; init; }
    public string? ProspectState { get; set; }
    public DateTimeOffset? ProspectDisposedAt { get; set; }
    public DateTimeOffset? ProspectForwardedAt { get; set; }
    public bool ProspectRetentionHold { get; set; }
    public Guid? ProspectMailId { get; set; }
    public Guid? TechnicianId { get; set; }
    public string State { get; set; } = "received";
    public string Priority { get; set; } = "normal";
    public string? ResumeState { get; set; }
    public int Revision { get; set; } = 1;
    public required DateTimeOffset CreatedAt { get; init; }
}
public sealed record Claim(Guid TenantId, Guid RequestId, byte[] Digest, DateTimeOffset ExpiresAt)
{
    public DateTimeOffset? ConsumedAt { get; set; }
}
public sealed record Appointment(Guid TenantId, Guid Id, Guid RequestId, Guid TechnicianId,
    DateTimeOffset StartsAt, DateTimeOffset EndsAt)
{
    public bool Cancelled { get; set; }
    public string ArrivalStatus { get; set; } = "planned";
    public string TimeZone { get; init; } = "Europe/Berlin";
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? CustomerConfirmedAt { get; set; }
    public string? CustomerNote { get; set; }
}
public sealed record History(Guid TenantId, Guid RequestId, int Revision, string State, DateTimeOffset At)
{
    public string? PrivateNote { get; init; }
}
public sealed record Message(Guid TenantId, Guid? RequestId, string Channel, string Author, string Body, DateTimeOffset SentAt)
{
    public long Sequence { get; set; }
    public bool CustomerOrigin { get; init; }
}
public sealed record Audit(Guid TenantId, Guid Id, string Actor, string Action, Guid ObjectId, DateTimeOffset At);
public sealed record Command(Guid TenantId, string Actor, string Operation, string Key, byte[] Fingerprint,
    Guid ResourceId, string Response, string? Location, int? Revision, int Status);
public sealed record Outbox(Guid TenantId, Guid Id, string Kind, string Payload, DateTimeOffset AvailableAt)
{
    public DateTimeOffset AvailableAt { get; set; } = AvailableAt;
    public Guid? ErpRequestId { get; init; }
    public Guid? LeaseId { get; set; }
    public DateTimeOffset? LeasedUntil { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? DeadAt { get; set; }
}

public sealed record FeaturePlan(string Code)
{
    public string[] Withheld { get; set; } = [];
    public int Revision { get; set; } = 1;
}
public sealed record FeaturePolicyHistory(string Scope, int Revision, string Actor, string[] Withheld, DateTimeOffset RecordedAt);
