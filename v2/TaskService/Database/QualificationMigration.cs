using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261129001800_Qualifications")]
public sealed class QualificationMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE ts.qualification_versions (
          tenant_id uuid NOT NULL, member_id uuid NOT NULL, revision integer NOT NULL CHECK(revision > 0),
          title text NOT NULL, evidence_reference text NOT NULL,
          valid_from date NOT NULL, valid_until date NOT NULL CHECK(valid_until >= valid_from),
          scopes text[] NOT NULL, may_inspect boolean NOT NULL, may_review boolean NOT NULL,
          active boolean NOT NULL, recorded_by uuid NOT NULL, at timestamptz NOT NULL,
          PRIMARY KEY(tenant_id,member_id,revision),
          FOREIGN KEY(tenant_id,member_id) REFERENCES ts.members(tenant_id,id),
          FOREIGN KEY(tenant_id,recorded_by) REFERENCES ts.members(tenant_id,id));
        ALTER TABLE ts.qualification_versions ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.qualification_versions FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.qualification_versions
          USING (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid)
          WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid);
        GRANT SELECT, INSERT ON ts.qualification_versions TO taskservice_api;
        """);
    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.qualification_versions IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.qualification_versions) THEN
                RAISE EXCEPTION 'Archive qualification evidence before reverting.';
            END IF;
        END $$;
        DROP TABLE ts.qualification_versions;
        """);
}

public sealed record QualificationVersion(Guid TenantId, Guid MemberId, int Revision, string Title,
    string EvidenceReference, DateOnly ValidFrom, DateOnly ValidUntil, string[] Scopes,
    bool MayInspect, bool MayReview, bool Active, Guid RecordedBy, DateTimeOffset At);
