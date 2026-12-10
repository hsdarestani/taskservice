using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261205003300_IntegrationMapping")]
public sealed class IntegrationMappingMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE ts.integration_mappings (
            tenant_id uuid NOT NULL,
            connection_id uuid NOT NULL,
            external_id uuid NOT NULL,
            request_id uuid NOT NULL,
            revision integer NOT NULL CHECK (revision > 0),
            active boolean NOT NULL,
            updated_at timestamptz NOT NULL,
            PRIMARY KEY (tenant_id, connection_id, external_id),
            FOREIGN KEY (tenant_id, request_id) REFERENCES ts.requests (tenant_id, id)
        );
        CREATE UNIQUE INDEX integration_mapping_active_request ON ts.integration_mappings (tenant_id, connection_id, request_id) WHERE active;
        ALTER TABLE ts.integration_mappings ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.integration_mappings FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.integration_mappings
            USING (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid)
            WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid);
        GRANT SELECT, INSERT ON ts.integration_mappings TO taskservice_api;
        GRANT UPDATE (revision, active, updated_at) ON ts.integration_mappings TO taskservice_api;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.integration_mappings IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.integration_mappings) THEN
                RAISE EXCEPTION 'Archive integration mappings before reverting.';
            END IF;
        END $$;
        DROP TABLE ts.integration_mappings;
        """);
}
