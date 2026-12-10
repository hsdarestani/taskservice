using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261204002500_InitialInviteRevocation")]
public sealed class InitialInviteRevocationMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE FUNCTION ts.pending_initial_admin(target uuid) RETURNS uuid
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp
        AS $function$
        BEGIN
            IF ts.initial_admin_state(target) <> 'pending' THEN
                RETURN NULL;
            END IF;
            RETURN (SELECT id FROM ts.member_invites
                WHERE tenant_id = target AND role = 'admin' AND used_at IS NULL
                    AND revoked_at IS NULL AND expires_at > pg_catalog.now()
                ORDER BY expires_at DESC, id LIMIT 1);
        END;
        $function$;

        CREATE FUNCTION ts.revoke_initial_admin(target uuid, invitation uuid, operator_key text) RETURNS boolean
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp
        AS $function$
        DECLARE
            marked timestamptz;
        BEGIN
            PERFORM pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended(target::text || ':team', 0));
            IF NOT EXISTS (SELECT 1 FROM ts.tenants WHERE id = target AND active) THEN
                RETURN false;
            END IF;
            PERFORM pg_catalog.set_config('taskservice.tenant', target::text, true);
            IF EXISTS (SELECT 1 FROM ts.member_invites
                WHERE tenant_id = target AND id = invitation AND role = 'admin' AND revoked_at IS NOT NULL) THEN
                RETURN true;
            END IF;
            IF ts.pending_initial_admin(target) IS DISTINCT FROM invitation THEN
                RETURN false;
            END IF;

            UPDATE ts.member_invites SET revoked_at = pg_catalog.now()
                WHERE tenant_id = target AND id = invitation AND role = 'admin'
                    AND used_at IS NULL AND revoked_at IS NULL AND expires_at > pg_catalog.now()
                RETURNING revoked_at INTO marked;
            IF marked IS NULL THEN
                RETURN false;
            END IF;

            UPDATE ts.outbox SET completed_at = marked, lease_id = NULL, leased_until = NULL
                WHERE tenant_id = target AND id = invitation AND kind IN ('mail','mail_held')
                    AND completed_at IS NULL AND dead_at IS NULL;
            INSERT INTO ts.platform_audit (id, tenant_id, actor, action, recorded_at)
                VALUES (pg_catalog.gen_random_uuid(), target, operator_key, 'initial_admin_revoked', marked);
            RETURN true;
        END;
        $function$;

        REVOKE ALL ON FUNCTION ts.pending_initial_admin(uuid) FROM PUBLIC;
        REVOKE ALL ON FUNCTION ts.revoke_initial_admin(uuid,uuid,text) FROM PUBLIC;
        GRANT EXECUTE ON FUNCTION ts.pending_initial_admin(uuid) TO taskservice_platform;
        GRANT EXECUTE ON FUNCTION ts.revoke_initial_admin(uuid,uuid,text) TO taskservice_platform;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP FUNCTION ts.revoke_initial_admin(uuid,uuid,text);
        DROP FUNCTION ts.pending_initial_admin(uuid);
        """);
}
