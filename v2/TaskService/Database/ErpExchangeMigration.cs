using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261209006000_ErpExchange")]
public sealed class ErpExchangeMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE ts.erp_customers ADD COLUMN source_revision integer NOT NULL DEFAULT 0 CHECK (source_revision >= 0);
        ALTER TABLE ts.erp_contacts ADD COLUMN source_revision integer NOT NULL DEFAULT 0 CHECK (source_revision >= 0);
        ALTER TABLE ts.messages ADD COLUMN customer_origin boolean NOT NULL DEFAULT false;
        ALTER TABLE ts.erp_tenant_links ADD UNIQUE (tenant_id, installation_id);
        CREATE POLICY erp_exchange_owner_scope ON ts.erp_tenant_links FOR SELECT TO CURRENT_USER
            USING (tenant_id = nullif(current_setting('taskservice.tenant', true), '')::uuid);
        CREATE POLICY erp_exchange_owner_credential ON ts.erp_installation_credentials FOR SELECT TO CURRENT_USER
            USING (installation_id = nullif(current_setting('taskservice.erp_installation', true), '')::uuid);

        CREATE FUNCTION ts.erp_exchange_scope(target uuid, installation uuid) RETURNS boolean
        LANGUAGE sql STABLE SET search_path = pg_catalog, pg_temp AS $body$
            SELECT target = nullif(current_setting('taskservice.tenant', true), '')::uuid
                AND installation = nullif(current_setting('taskservice.erp_installation', true), '')::uuid
                AND EXISTS (SELECT FROM ts.erp_tenant_links l WHERE l.tenant_id = target AND l.installation_id = installation);
        $body$;
        REVOKE ALL ON FUNCTION ts.erp_exchange_scope(uuid,uuid) FROM PUBLIC;
        GRANT EXECUTE ON FUNCTION ts.erp_exchange_scope(uuid,uuid) TO taskservice_api;

        CREATE FUNCTION ts.erp_current_key(target uuid, installation uuid, expected integer) RETURNS boolean
        LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $body$
            SELECT ts.erp_exchange_scope(target, installation) AND EXISTS (
                SELECT FROM ts.erp_installation_credentials c WHERE c.installation_id = installation
                  AND c.revoked_at IS NULL AND c.public_key IS NOT NULL AND c.key_version = expected);
        $body$;

        DO $$ DECLARE relation text;
        BEGIN
            FOREACH relation IN ARRAY ARRAY['erp_customers', 'erp_contacts'] LOOP
                EXECUTE format('DROP POLICY tenant_scope ON ts.%I', relation);
                EXECUTE format('CREATE POLICY tenant_read ON ts.%I FOR SELECT TO taskservice_api
                    USING (tenant_id = nullif(current_setting(''taskservice.tenant'', true), '''')::uuid)', relation);
                EXECUTE format('CREATE POLICY erp_write ON ts.%I TO taskservice_api
                    USING (ts.erp_exchange_scope(tenant_id, nullif(current_setting(''taskservice.erp_installation'', true), '''')::uuid))
                    WITH CHECK (ts.erp_exchange_scope(tenant_id, nullif(current_setting(''taskservice.erp_installation'', true), '''')::uuid))', relation);
            END LOOP;
        END $$;
        GRANT INSERT ON ts.erp_customers, ts.erp_contacts TO taskservice_api;
        GRANT UPDATE (name, active, source_revision) ON ts.erp_customers TO taskservice_api;
        GRANT UPDATE (name, email, active, source_revision) ON ts.erp_contacts TO taskservice_api;

        CREATE TABLE ts.erp_request_receipts (
            tenant_id uuid NOT NULL,
            installation_id uuid NOT NULL,
            request_id uuid NOT NULL,
            lease_id uuid NOT NULL,
            external_reference varchar(160) COLLATE "C" NOT NULL CHECK (external_reference ~ '^[!-~]+$'),
            acknowledged_at timestamptz NOT NULL,
            source_revision integer NOT NULL DEFAULT 0 CHECK (source_revision >= 0),
            PRIMARY KEY (tenant_id, request_id),
            UNIQUE (tenant_id, installation_id, external_reference),
            FOREIGN KEY (tenant_id, request_id) REFERENCES ts.requests (tenant_id, id),
            FOREIGN KEY (tenant_id, installation_id) REFERENCES ts.erp_tenant_links (tenant_id, installation_id)
        );
        CREATE TABLE ts.erp_sync_status (
            tenant_id uuid PRIMARY KEY,
            installation_id uuid NOT NULL,
            last_success_at timestamptz,
            failed_operations bigint NOT NULL DEFAULT 0 CHECK (failed_operations >= 0),
            last_failure_code varchar(64),
            last_failure_at timestamptz,
            FOREIGN KEY (tenant_id, installation_id) REFERENCES ts.erp_tenant_links (tenant_id, installation_id)
        );
        DO $$ DECLARE relation text;
        BEGIN
            FOREACH relation IN ARRAY ARRAY['erp_request_receipts', 'erp_sync_status'] LOOP
                EXECUTE format('ALTER TABLE ts.%I ENABLE ROW LEVEL SECURITY', relation);
                EXECUTE format('ALTER TABLE ts.%I FORCE ROW LEVEL SECURITY', relation);
                EXECUTE format('CREATE POLICY tenant_read ON ts.%I FOR SELECT TO taskservice_api
                    USING (tenant_id = nullif(current_setting(''taskservice.tenant'', true), '''')::uuid)', relation);
                EXECUTE format('CREATE POLICY erp_write ON ts.%I TO taskservice_api
                    USING (ts.erp_exchange_scope(tenant_id, installation_id))
                    WITH CHECK (ts.erp_exchange_scope(tenant_id, installation_id))', relation);
            END LOOP;
        END $$;
        GRANT SELECT, INSERT ON ts.erp_request_receipts, ts.erp_sync_status TO taskservice_api;
        GRANT UPDATE (source_revision) ON ts.erp_request_receipts TO taskservice_api;
        GRANT UPDATE (last_success_at, failed_operations, last_failure_code, last_failure_at) ON ts.erp_sync_status TO taskservice_api;

        ALTER TABLE ts.outbox ADD COLUMN erp_request_id uuid,
            ADD FOREIGN KEY (tenant_id, erp_request_id) REFERENCES ts.requests(tenant_id, id),
            ADD CHECK ((kind = 'erp_request') = (erp_request_id IS NOT NULL));
        CREATE UNIQUE INDEX outbox_erp_request ON ts.outbox (tenant_id, erp_request_id) WHERE erp_request_id IS NOT NULL;
        CREATE INDEX requests_erp_ready ON ts.requests (tenant_id, created_at, id)
            WHERE customer_key IS NOT NULL AND state NOT IN ('received', 'completed', 'cancelled');

        CREATE FUNCTION ts.erp_lease_requests(target uuid, installation uuid, lease uuid, page_size integer)
        RETURNS TABLE (request_id uuid, attempt integer, lease_until timestamptz)
        LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $body$
        BEGIN
            IF NOT coalesce(ts.erp_exchange_scope(target, installation), false) OR page_size NOT BETWEEN 1 AND 50 THEN RETURN; END IF;

            -- Include open requests written before this migration or before ERP Edition was selected.
            INSERT INTO ts.outbox (tenant_id, id, kind, payload, available_at, attempts, erp_request_id)
                SELECT r.tenant_id, gen_random_uuid(), 'erp_request', '{}', now(), 0, r.id
                FROM ts.requests r WHERE r.tenant_id = target AND r.customer_key IS NOT NULL
                  AND r.state NOT IN ('received', 'completed', 'cancelled')
                  AND NOT EXISTS (SELECT FROM ts.outbox j WHERE j.tenant_id = target AND j.erp_request_id = r.id)
                ORDER BY r.created_at, r.id LIMIT page_size
                ON CONFLICT (tenant_id, erp_request_id) WHERE erp_request_id IS NOT NULL DO NOTHING;

            WITH exhausted AS (
                SELECT j.id FROM ts.outbox j WHERE j.tenant_id = target AND j.kind = 'erp_request'
                  AND j.completed_at IS NULL AND j.dead_at IS NULL AND j.attempts >= 8 AND j.leased_until <= now()
                ORDER BY j.leased_until, j.id LIMIT 50 FOR UPDATE SKIP LOCKED
            ) UPDATE ts.outbox j SET dead_at = now() FROM exhausted e WHERE j.tenant_id = target AND j.id = e.id;

            RETURN QUERY WITH available AS (
                SELECT j.id FROM ts.outbox j JOIN ts.requests r ON (r.tenant_id, r.id) = (j.tenant_id, j.erp_request_id)
                WHERE j.tenant_id = target AND j.kind = 'erp_request' AND j.completed_at IS NULL AND j.dead_at IS NULL
                  AND j.attempts < 8 AND j.available_at <= now() AND (j.leased_until IS NULL OR j.leased_until <= now())
                  AND r.customer_key IS NOT NULL AND r.state NOT IN ('received', 'completed', 'cancelled')
                ORDER BY j.available_at, j.id LIMIT page_size FOR UPDATE OF j SKIP LOCKED
            ) UPDATE ts.outbox j SET attempts = j.attempts + 1, lease_id = lease,
                leased_until = now() + make_interval(secs => least(900, 60 * power(2, j.attempts)))
                FROM available a WHERE j.tenant_id = target AND j.id = a.id
                RETURNING j.erp_request_id, j.attempts, j.leased_until;
        END;
        $body$;

        CREATE FUNCTION ts.erp_ack_request(target uuid, installation uuid, request uuid, lease uuid) RETURNS timestamptz
        LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $body$
            WITH changed AS (
                UPDATE ts.outbox j SET completed_at = now(), dead_at = NULL, leased_until = NULL
                WHERE j.tenant_id = target AND j.kind = 'erp_request' AND j.erp_request_id = request
                  AND j.lease_id = lease AND j.completed_at IS NULL AND ts.erp_exchange_scope(target, installation)
                RETURNING j.completed_at
            ) SELECT (SELECT completed_at FROM changed);
        $body$;

        CREATE FUNCTION ts.erp_delivery_status(target uuid, principal text)
        RETURNS TABLE (pending bigint, acknowledged bigint, failed bigint)
        LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $body$
            SELECT count(*) FILTER (WHERE j.completed_at IS NULL AND j.dead_at IS NULL
                                      AND NOT coalesce(j.attempts >= 8 AND j.leased_until <= now(), false)
                                      AND r.state NOT IN ('received', 'completed', 'cancelled')),
                   count(*) FILTER (WHERE j.completed_at IS NOT NULL),
                   count(*) FILTER (WHERE j.completed_at IS NULL AND
                       (j.dead_at IS NOT NULL OR j.attempts >= 8 AND j.leased_until <= now()))
            FROM ts.requests r LEFT JOIN ts.outbox j ON (j.tenant_id, j.erp_request_id) = (r.tenant_id, r.id)
            WHERE r.tenant_id = target AND r.customer_key IS NOT NULL
              AND target = nullif(current_setting('taskservice.tenant', true), '')::uuid
              AND EXISTS (SELECT FROM ts.members m WHERE m.tenant_id = target AND m.subject_key = principal AND m.active AND m.role = 'admin')
            HAVING target = nullif(current_setting('taskservice.tenant', true), '')::uuid
              AND EXISTS (SELECT FROM ts.members m WHERE m.tenant_id = target AND m.subject_key = principal AND m.active AND m.role = 'admin');
        $body$;
        REVOKE ALL ON FUNCTION ts.erp_current_key(uuid,uuid,integer), ts.erp_lease_requests(uuid,uuid,uuid,integer),
            ts.erp_ack_request(uuid,uuid,uuid,uuid), ts.erp_delivery_status(uuid,text) FROM PUBLIC;
        GRANT EXECUTE ON FUNCTION ts.erp_current_key(uuid,uuid,integer), ts.erp_lease_requests(uuid,uuid,uuid,integer),
            ts.erp_ack_request(uuid,uuid,uuid,uuid), ts.erp_delivery_status(uuid,text) TO taskservice_api;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        SET LOCAL row_security = off;
        LOCK TABLE ts.erp_customers, ts.erp_contacts, ts.erp_request_receipts, ts.erp_sync_status, ts.outbox IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.erp_sync_status) OR EXISTS (SELECT FROM ts.erp_request_receipts) OR
               EXISTS (SELECT FROM ts.outbox WHERE kind = 'erp_request') OR
               EXISTS (SELECT FROM ts.erp_customers WHERE source_revision > 0) OR EXISTS (SELECT FROM ts.erp_contacts WHERE source_revision > 0) THEN
                RAISE EXCEPTION 'Preserve ERP synchronization and request delivery state before reverting.';
            END IF;
        END $$;
        DROP FUNCTION ts.erp_current_key(uuid,uuid,integer), ts.erp_lease_requests(uuid,uuid,uuid,integer),
            ts.erp_ack_request(uuid,uuid,uuid,uuid), ts.erp_delivery_status(uuid,text);
        DROP TABLE ts.erp_request_receipts, ts.erp_sync_status;
        DROP INDEX ts.requests_erp_ready;
        ALTER TABLE ts.outbox DROP COLUMN erp_request_id;
        REVOKE INSERT ON ts.erp_customers, ts.erp_contacts FROM taskservice_api;
        REVOKE UPDATE (name, active, source_revision) ON ts.erp_customers FROM taskservice_api;
        REVOKE UPDATE (name, email, active, source_revision) ON ts.erp_contacts FROM taskservice_api;
        DO $$ DECLARE relation text;
        BEGIN
            FOREACH relation IN ARRAY ARRAY['erp_customers', 'erp_contacts'] LOOP
                EXECUTE format('DROP POLICY tenant_read ON ts.%I', relation);
                EXECUTE format('DROP POLICY erp_write ON ts.%I', relation);
                EXECUTE format('CREATE POLICY tenant_scope ON ts.%I TO taskservice_api
                     USING (tenant_id = nullif(current_setting(''taskservice.tenant'', true), '''')::uuid)
                     WITH CHECK (tenant_id = nullif(current_setting(''taskservice.tenant'', true), '''')::uuid)', relation);
            END LOOP;
        END $$;
        DROP FUNCTION ts.erp_exchange_scope(uuid,uuid);
        DROP POLICY erp_exchange_owner_credential ON ts.erp_installation_credentials;
        DROP POLICY erp_exchange_owner_scope ON ts.erp_tenant_links;
        ALTER TABLE ts.messages DROP COLUMN customer_origin;
        ALTER TABLE ts.erp_contacts DROP COLUMN source_revision;
        ALTER TABLE ts.erp_customers DROP COLUMN source_revision;
        ALTER TABLE ts.erp_tenant_links DROP CONSTRAINT erp_tenant_links_tenant_id_installation_id_key;
        """);
}
