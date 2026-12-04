using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261204002600_RequestPriority")]
public sealed class RequestPriorityMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE ts.requests ADD COLUMN priority text NOT NULL DEFAULT 'normal'
            CHECK (priority IN ('normal','high','urgent'));
        CREATE INDEX ix_requests_dispatch_priority ON ts.requests (tenant_id, priority, id)
            WHERE priority <> 'normal' AND state NOT IN ('completed','cancelled');
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.requests IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.requests WHERE priority <> 'normal') THEN
                RAISE EXCEPTION 'Preserve non-default dispatch priorities before reverting.';
            END IF;
        END $$;
        DROP INDEX ts.ix_requests_dispatch_priority;
        ALTER TABLE ts.requests DROP COLUMN priority;
        """);
}
