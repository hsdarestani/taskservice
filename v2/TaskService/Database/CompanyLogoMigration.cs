using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261203002400_CompanyLogos")]
public sealed class CompanyLogoMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE ts.company_logos (
            tenant_id uuid NOT NULL REFERENCES ts.tenants(id),
            version integer NOT NULL CHECK (version > 0),
            checksum bytea NOT NULL CHECK (octet_length(checksum) = 32),
            content bytea NOT NULL CHECK (octet_length(content) BETWEEN 45 AND 131072),
            PRIMARY KEY (tenant_id, version)
        );
        ALTER TABLE ts.tenants ADD COLUMN logo_version integer;
        ALTER TABLE ts.tenants ADD CONSTRAINT tenants_current_logo
            FOREIGN KEY (id, logo_version) REFERENCES ts.company_logos(tenant_id, version);
        ALTER TABLE ts.company_logos ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.company_logos FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.company_logos
            USING (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid)
            WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid);
        GRANT SELECT ON ts.company_logos TO taskservice_api;
        GRANT INSERT ON ts.company_logos TO taskservice_platform;
        GRANT UPDATE (logo_version) ON ts.tenants TO taskservice_platform;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.company_logos IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.company_logos) THEN
                RAISE EXCEPTION 'Preserve logo versions before reverting.';
            END IF;
        END $$;
        ALTER TABLE ts.tenants DROP COLUMN logo_version;
        DROP TABLE ts.company_logos;
        """);
}

public sealed record CompanyLogo(Guid TenantId, int Version, byte[] Checksum, byte[] Content);
