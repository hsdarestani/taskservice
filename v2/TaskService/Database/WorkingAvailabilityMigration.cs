using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261204002800_WorkingAvailability")]
public sealed class WorkingAvailabilityMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE ts.working_availability (
            tenant_id uuid NOT NULL,
            technician_id uuid NOT NULL,
            revision integer NOT NULL CHECK (revision > 0),
            schedule_json jsonb NOT NULL,
            PRIMARY KEY (tenant_id, technician_id),
            FOREIGN KEY (tenant_id, technician_id) REFERENCES ts.members (tenant_id, id)
        );
        ALTER TABLE ts.working_availability ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.working_availability FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.working_availability
            USING (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid)
            WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid);
        GRANT SELECT, INSERT, UPDATE ON ts.working_availability TO taskservice_api;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.working_availability IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.working_availability) THEN
                RAISE EXCEPTION 'Preserve technician working availability before reverting.';
            END IF;
        END $$;
        DROP TABLE ts.working_availability;
        """);
}

public sealed record WorkingAvailability(Guid TenantId, Guid TechnicianId)
{
    public int Revision { get; set; }
    public string ScheduleJson { get; set; } = "{}";
}
