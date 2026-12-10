using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261205003200_OutboundRecovery")]
public sealed class OutboundRecoveryMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE ts.outbox ADD COLUMN manual_outbound_replays smallint NOT NULL DEFAULT 0
            CHECK (manual_outbound_replays BETWEEN 0 AND 1);
        CREATE INDEX outbox_outbound_review ON ts.outbox (tenant_id, id)
            WHERE kind = 'webhook_outbound' AND dead_at IS NOT NULL AND completed_at IS NULL;

        CREATE FUNCTION ts.outbound_failures(tenant uuid, principal text, cursor_id uuid)
        RETURNS TABLE (id uuid, attempts integer, dead_at timestamptz, replays smallint)
        LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $body$
            SELECT job.id, job.attempts, job.dead_at, job.manual_outbound_replays FROM ts.outbox job
            WHERE job.tenant_id = tenant AND tenant = nullif(current_setting('taskservice.tenant', true),'')::uuid
              AND EXISTS (SELECT FROM ts.members m WHERE m.tenant_id = tenant AND m.subject_key = principal AND m.active AND m.role = 'admin')
              AND job.kind = 'webhook_outbound' AND job.dead_at IS NOT NULL AND job.completed_at IS NULL
              AND (cursor_id IS NULL OR job.id > cursor_id)
            ORDER BY job.id LIMIT 51;
        $body$;

        CREATE FUNCTION ts.resolve_outbound_failure(tenant uuid, principal text, event_id uuid, expected_dead_at timestamptz, retry boolean)
        RETURNS integer LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $body$
            WITH changed AS (
                UPDATE ts.outbox job
                SET completed_at = CASE WHEN retry THEN NULL ELSE now() END,
                    available_at = CASE WHEN retry THEN now() ELSE job.available_at END,
                    dead_at = CASE WHEN retry THEN NULL ELSE job.dead_at END,
                    attempts = CASE WHEN retry THEN 0 ELSE job.attempts END,
                    manual_outbound_replays = CASE WHEN retry THEN 1 ELSE job.manual_outbound_replays END
                WHERE job.tenant_id = tenant AND tenant = nullif(current_setting('taskservice.tenant', true),'')::uuid
                  AND EXISTS (SELECT FROM ts.members m WHERE m.tenant_id = tenant AND m.subject_key = principal AND m.active AND m.role = 'admin')
                  AND job.id = event_id AND job.dead_at = expected_dead_at AND job.completed_at IS NULL AND job.lease_id IS NULL
                  AND job.kind = 'webhook_outbound'
                  AND (NOT retry OR (job.manual_outbound_replays = 0 AND job.dead_at >= now() - interval '7 days'))
                RETURNING job.id
            ) SELECT count(*)::integer FROM changed;
        $body$;
        REVOKE ALL ON FUNCTION ts.outbound_failures(uuid,text,uuid), ts.resolve_outbound_failure(uuid,text,uuid,timestamptz,boolean) FROM PUBLIC;
        GRANT EXECUTE ON FUNCTION ts.outbound_failures(uuid,text,uuid), ts.resolve_outbound_failure(uuid,text,uuid,timestamptz,boolean) TO taskservice_api;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.outbox WHERE manual_outbound_replays > 0) THEN
                RAISE EXCEPTION 'Preserve outbound replay history before reverting.';
            END IF;
        END $$;
        DROP FUNCTION ts.resolve_outbound_failure(uuid,text,uuid,timestamptz,boolean);
        DROP FUNCTION ts.outbound_failures(uuid,text,uuid);
        DROP INDEX ts.outbox_outbound_review;
        ALTER TABLE ts.outbox DROP COLUMN manual_outbound_replays;
        """);
}
