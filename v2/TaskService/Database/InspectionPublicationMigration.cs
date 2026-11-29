using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261129002100_InspectionPublication")]
public sealed class InspectionPublicationMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE ts.inspection_customer_files (
          tenant_id uuid NOT NULL, request_id uuid NOT NULL, revision integer NOT NULL,
          checksum bytea NOT NULL CHECK(octet_length(checksum)=32),
          content bytea NOT NULL CHECK(octet_length(content) BETWEEN 1 AND 1048576),
          created_at timestamptz NOT NULL,
          PRIMARY KEY(tenant_id,request_id,revision),
          FOREIGN KEY(tenant_id,request_id,revision) REFERENCES ts.inspection_protocol_files(tenant_id,request_id,revision));
        CREATE TABLE ts.inspection_publications (
          tenant_id uuid NOT NULL, request_id uuid NOT NULL, sequence integer NOT NULL CHECK(sequence>0),
          revision integer NOT NULL, action text NOT NULL CHECK(action IN ('publish','revoke')),
          recipient_key text NOT NULL, member_id uuid NOT NULL, reason text NOT NULL, at timestamptz NOT NULL,
          PRIMARY KEY(tenant_id,request_id,sequence),
          FOREIGN KEY(tenant_id,request_id,revision) REFERENCES ts.inspection_customer_files(tenant_id,request_id,revision),
          FOREIGN KEY(tenant_id,member_id) REFERENCES ts.members(tenant_id,id));
        ALTER TABLE ts.inspection_customer_files ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.inspection_customer_files FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.inspection_customer_files
          USING (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid)
          WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid);
        ALTER TABLE ts.inspection_publications ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.inspection_publications FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.inspection_publications
          USING (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid)
          WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid);
        GRANT SELECT, INSERT ON ts.inspection_customer_files, ts.inspection_publications TO taskservice_api;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.inspection_publications, ts.inspection_customer_files IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.inspection_publications) OR EXISTS (SELECT FROM ts.inspection_customer_files) THEN
                RAISE EXCEPTION 'Archive customer protocol documents and publication records before reverting.';
            END IF;
        END $$;
        DROP TABLE ts.inspection_publications, ts.inspection_customer_files;
        """);
}
public sealed record InspectionCustomerFile(Guid TenantId, Guid RequestId, int Revision,
    byte[] Checksum, byte[] Content, DateTimeOffset CreatedAt);
public sealed record InspectionPublication(Guid TenantId, Guid RequestId, int Sequence, int Revision,
    string Action, string RecipientKey, Guid MemberId, string Reason, DateTimeOffset At);
