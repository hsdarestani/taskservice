using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261129001600_InspectionFollowUp")]
public sealed class InspectionFollowUpMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE ts.inspections ADD COLUMN follow_up text;
        GRANT UPDATE(follow_up) ON ts.inspections TO taskservice_api;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.inspections IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.inspections WHERE follow_up IS NOT NULL) THEN
                RAISE EXCEPTION 'Archive corrective action records before reverting.';
            END IF;
        END $$;
        ALTER TABLE ts.inspections DROP COLUMN follow_up;
        """);
}
