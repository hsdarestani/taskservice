using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261129001400_Branches")]
public sealed class BranchMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE ts.branches (
            tenant_id uuid NOT NULL REFERENCES ts.tenants,
            id uuid NOT NULL, name varchar(120) NOT NULL, active boolean NOT NULL DEFAULT true,
            PRIMARY KEY(tenant_id,id)
        );
        CREATE UNIQUE INDEX branches_name ON ts.branches(tenant_id, lower(name));
        CREATE TABLE ts.branch_assignments (
            tenant_id uuid NOT NULL, member_id uuid NOT NULL, branch_id uuid,
            PRIMARY KEY(tenant_id,member_id),
            FOREIGN KEY(tenant_id,member_id) REFERENCES ts.members(tenant_id,id),
            FOREIGN KEY(tenant_id,branch_id) REFERENCES ts.branches(tenant_id,id)
        );
        CREATE INDEX branch_assignments_branch ON ts.branch_assignments(tenant_id,branch_id);
        ALTER TABLE ts.branches ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.branches FORCE ROW LEVEL SECURITY;
        ALTER TABLE ts.branch_assignments ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.branch_assignments FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.branches
            USING (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid)
            WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid);
        CREATE POLICY tenant_scope ON ts.branch_assignments
            USING (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid)
            WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid);
        GRANT SELECT ON ts.branches, ts.branch_assignments TO taskservice_api;
        GRANT SELECT, INSERT ON ts.branches, ts.branch_assignments TO taskservice_platform;
        GRANT UPDATE(name,active) ON ts.branches TO taskservice_platform;
        GRANT UPDATE(branch_id) ON ts.branch_assignments TO taskservice_platform;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.branches, ts.branch_assignments IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.branches) OR EXISTS (SELECT FROM ts.branch_assignments)
               OR EXISTS (SELECT FROM ts.tenants WHERE EXISTS
                 (SELECT FROM unnest(scoped_feature_denials) AS d(value) WHERE value LIKE 'branch:%')) THEN
                RAISE EXCEPTION 'Archive and clear branch configuration before reverting.';
            END IF;
        END $$;
        DROP TABLE ts.branch_assignments, ts.branches;
        """);
}

public sealed record Branch(Guid TenantId, Guid Id, string Name, bool Active)
{
    public string Name { get; set; } = Name;
    public bool Active { get; set; } = Active;
}

public sealed record BranchAssignment(Guid TenantId, Guid MemberId, Guid? BranchId)
{
    public Guid? BranchId { get; set; } = BranchId;
}
