using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261129002000_InspectionProtocols")]
public sealed class InspectionProtocolMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE ts.inspection_protocol_files (
          tenant_id uuid NOT NULL, request_id uuid NOT NULL, revision integer NOT NULL,
          checksum bytea NOT NULL CHECK(octet_length(checksum)=32),
          content bytea NOT NULL CHECK(octet_length(content) BETWEEN 1 AND 1048576),
          created_at timestamptz NOT NULL,
          PRIMARY KEY(tenant_id,request_id,revision),
          FOREIGN KEY(tenant_id,request_id,revision) REFERENCES ts.inspection_history(tenant_id,request_id,revision));
        ALTER TABLE ts.inspection_protocol_files ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.inspection_protocol_files FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.inspection_protocol_files
          USING (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid)
          WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid);
        GRANT SELECT, INSERT ON ts.inspection_protocol_files TO taskservice_api;
        """);
    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.inspection_protocol_files IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.inspection_protocol_files) THEN
                RAISE EXCEPTION 'Archive inspection protocols before reverting.';
            END IF;
        END $$;
        DROP TABLE ts.inspection_protocol_files;
        """);
}

public sealed record InspectionProtocolFile(Guid TenantId, Guid RequestId, int Revision,
    byte[] Checksum, byte[] Content, DateTimeOffset CreatedAt);
