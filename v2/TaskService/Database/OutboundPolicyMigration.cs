using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261204003000_OutboundPolicy")]
public sealed class OutboundPolicyMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        GRANT SELECT ON ts.feature_plans TO taskservice_worker;
        CREATE FUNCTION ts.outbound_delivery_state(target uuid, principal text)
        RETURNS TABLE (pending bigint, failed bigint, last_delivered timestamptz)
        LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $body$
            SELECT count(*) FILTER (WHERE job.dead_at IS NULL AND job.completed_at IS NULL),
                   count(*) FILTER (WHERE job.dead_at IS NOT NULL AND job.completed_at IS NULL),
                   (SELECT max(entry.at) FROM ts.audit entry WHERE entry.tenant_id = target AND entry.action = 'integration.outbound.sent')
            FROM ts.outbox job WHERE job.kind = 'webhook_outbound' AND job.tenant_id = target
              AND target = nullif(current_setting('taskservice.tenant', true),'')::uuid
              AND EXISTS (SELECT FROM ts.members m WHERE m.tenant_id = target AND m.subject_key = principal AND m.active AND m.role = 'admin')
            HAVING target = nullif(current_setting('taskservice.tenant', true),'')::uuid
              AND EXISTS (SELECT FROM ts.members m WHERE m.tenant_id = target AND m.subject_key = principal AND m.active AND m.role = 'admin');
        $body$;
        REVOKE ALL ON FUNCTION ts.outbound_delivery_state(uuid,text) FROM PUBLIC;
        GRANT EXECUTE ON FUNCTION ts.outbound_delivery_state(uuid,text) TO taskservice_api;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP FUNCTION ts.outbound_delivery_state(uuid,text);
        REVOKE SELECT ON ts.feature_plans FROM taskservice_worker;
        """);
}
