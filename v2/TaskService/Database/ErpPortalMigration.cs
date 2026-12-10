using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261209008000_ErpPortal")]
public sealed class ErpPortalMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE ts.erp_portals (
            tenant_id uuid PRIMARY KEY REFERENCES ts.tenants(id),
            revision integer NOT NULL CHECK (revision > 0),
            appearance_json jsonb NOT NULL,
            logo_id uuid,
            logo bytea CHECK (octet_length(logo) BETWEEN 45 AND 131072),
            logo_checksum bytea CHECK (octet_length(logo_checksum) = 32),
            CHECK (num_nonnulls(logo_id, logo, logo_checksum) IN (0, 3)),
            hide_default_logo boolean NOT NULL DEFAULT false
        );
        ALTER TABLE ts.erp_portals ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.erp_portals FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.erp_portals
            USING (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid)
            WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid AND EXISTS (
                SELECT FROM ts.tenants t JOIN ts.companies c ON c.id = t.company_id
                WHERE t.id = tenant_id AND t.active AND c.active AND c.edition = 'erp'));
        CREATE POLICY platform_sync_summary ON ts.erp_sync_status FOR SELECT TO taskservice_platform USING (true);
        GRANT SELECT (tenant_id, last_success_at, last_failure_at) ON ts.erp_sync_status TO taskservice_platform;
        GRANT SELECT, INSERT ON ts.erp_portals TO taskservice_api;
        GRANT UPDATE (revision, appearance_json, logo_id, logo, logo_checksum, hide_default_logo)
            ON ts.erp_portals TO taskservice_api;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.erp_portals IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.erp_portals) THEN
                RAISE EXCEPTION 'Preserve ERP portal settings before reverting.';
            END IF;
        END $$;
        REVOKE SELECT (tenant_id, last_success_at, last_failure_at) ON ts.erp_sync_status FROM taskservice_platform;
        DROP POLICY platform_sync_summary ON ts.erp_sync_status;
        DROP TABLE ts.erp_portals;
        """);
}

public sealed record ErpPortalRow(Guid TenantId)
{
    public int Revision { get; set; }
    public string AppearanceJson { get; set; } = "{}";
    public string StageTwoJson { get; set; } = "{}";
    public string ProspectJson { get; set; } = "{}";
    public Guid? LogoId { get; set; }
    public byte[]? Logo { get; set; }
    public byte[]? LogoChecksum { get; set; }
    public bool HideDefaultLogo { get; set; }
}
