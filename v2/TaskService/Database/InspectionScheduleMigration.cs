using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261129001900_InspectionSchedules")]
public sealed class InspectionScheduleMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE ts.inspection_schedule_versions (
          tenant_id uuid NOT NULL, id uuid NOT NULL, revision integer NOT NULL CHECK(revision > 0),
          asset_id uuid NOT NULL, asset_kind text GENERATED ALWAYS AS ('asset'::text) STORED,
          source_request_id uuid NOT NULL, kind text NOT NULL CHECK(kind IN ('periodic','reinspection')),
          due_on date NOT NULL, interval_months integer NOT NULL,
          status text NOT NULL CHECK(status IN ('open','closed','cancelled')),
          completed_request_id uuid, note text NOT NULL, member_id uuid NOT NULL, at timestamptz NOT NULL,
          PRIMARY KEY(tenant_id,id,revision),
          CHECK((kind='periodic' AND interval_months BETWEEN 1 AND 120) OR (kind='reinspection' AND interval_months=0)),
          FOREIGN KEY(tenant_id,asset_id,asset_kind) REFERENCES ts.register_entries(tenant_id,id,kind),
          FOREIGN KEY(tenant_id,source_request_id) REFERENCES ts.inspections(tenant_id,request_id),
          FOREIGN KEY(tenant_id,completed_request_id) REFERENCES ts.inspections(tenant_id,request_id),
          FOREIGN KEY(tenant_id,member_id) REFERENCES ts.members(tenant_id,id));
        CREATE INDEX inspection_schedule_asset ON ts.inspection_schedule_versions(tenant_id,asset_id,kind);
        CREATE INDEX inspection_schedule_completion ON ts.inspection_schedule_versions(tenant_id,completed_request_id);
        ALTER TABLE ts.inspection_schedule_versions ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.inspection_schedule_versions FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.inspection_schedule_versions
          USING (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid)
          WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid);
        GRANT SELECT, INSERT ON ts.inspection_schedule_versions TO taskservice_api;
        """);
    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.inspection_schedule_versions IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.inspection_schedule_versions) THEN
                RAISE EXCEPTION 'Archive inspection schedules before reverting.';
            END IF;
        END $$;
        DROP TABLE ts.inspection_schedule_versions;
        """);
}
public sealed record InspectionScheduleVersion(Guid TenantId, Guid Id, int Revision, Guid AssetId,
    Guid SourceRequestId, string Kind, DateOnly DueOn, int IntervalMonths, string Status,
    Guid? CompletedRequestId, string Note, Guid MemberId, DateTimeOffset At);
