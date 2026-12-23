using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261129001500_Inspections")]
public sealed class InspectionMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE ts.inspections (
          tenant_id uuid NOT NULL, request_id uuid NOT NULL, asset_id uuid NOT NULL,
          asset_kind text GENERATED ALWAYS AS ('asset'::text) STORED,
          revision integer NOT NULL CHECK (revision > 0),
          status text NOT NULL CHECK (status IN ('draft','submitted','returned','approved')),
          author_id uuid NOT NULL, template text NOT NULL, evidence text NOT NULL,
          updated_at timestamptz NOT NULL,
          PRIMARY KEY (tenant_id,request_id),
          FOREIGN KEY (tenant_id,request_id) REFERENCES ts.requests(tenant_id,id),
          FOREIGN KEY (tenant_id,asset_id,asset_kind) REFERENCES ts.register_entries(tenant_id,id,kind),
          FOREIGN KEY (tenant_id,author_id) REFERENCES ts.members(tenant_id,id));
        CREATE TABLE ts.inspection_history (
          tenant_id uuid NOT NULL, request_id uuid NOT NULL, revision integer NOT NULL,
          member_id uuid NOT NULL, action text NOT NULL, snapshot text NOT NULL, at timestamptz NOT NULL,
          PRIMARY KEY (tenant_id,request_id,revision),
          FOREIGN KEY (tenant_id,request_id) REFERENCES ts.inspections(tenant_id,request_id),
          FOREIGN KEY (tenant_id,member_id) REFERENCES ts.members(tenant_id,id));
        ALTER TABLE ts.inspections ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.inspections FORCE ROW LEVEL SECURITY;
        ALTER TABLE ts.inspection_history ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.inspection_history FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.inspections
          USING (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid)
          WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid);
        CREATE POLICY tenant_scope ON ts.inspection_history
          USING (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid)
          WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid);
        GRANT SELECT, INSERT ON ts.inspections, ts.inspection_history TO taskservice_api;
        GRANT UPDATE(revision,status,author_id,evidence,updated_at) ON ts.inspections TO taskservice_api;
        """);
    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.inspection_history, ts.inspections IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS (SELECT FROM ts.inspections) THEN
          RAISE EXCEPTION 'Archive inspection records before reverting.';
        END IF; END $$;
        DROP TABLE ts.inspection_history, ts.inspections;
        """);
}
public sealed record Inspection(Guid TenantId, Guid RequestId, Guid AssetId, string Template, Guid AuthorId,
    string Evidence, DateTimeOffset UpdatedAt)
{
    public int Revision { get; set; } = 1;
    public string Status { get; set; } = "draft";
    public Guid AuthorId { get; set; } = AuthorId;
    public string Evidence { get; set; } = Evidence;
    public string? FollowUp { get; set; }
    public string? InstrumentSnapshot { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = UpdatedAt;
}
public sealed record InspectionHistory(Guid TenantId, Guid RequestId, int Revision, Guid MemberId,
    string Action, string Snapshot, DateTimeOffset At);
