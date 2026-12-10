using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261209007000_ErpOnboarding")]
public sealed class ErpOnboardingMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE ts.native_accounts ADD COLUMN verified_at timestamptz,
            ADD COLUMN mail_tenant_id uuid REFERENCES ts.tenants,
            ADD COLUMN erp_managed boolean NOT NULL DEFAULT false,
            ADD CHECK ((verified_at IS NULL) = (mail_tenant_id IS NULL)),
            ADD CHECK (NOT erp_managed OR (workforce AND NOT platform_admin AND totp_cipher IS NULL));
        GRANT UPDATE (verified_at, mail_tenant_id) ON ts.native_accounts TO taskservice_api;
        ALTER TABLE ts.native_sessions ADD COLUMN erp_tenant_id uuid,
            ADD COLUMN erp_installation_id uuid,
            ADD COLUMN erp_key_version integer,
            ADD COLUMN erp_company_revision integer,
            ADD FOREIGN KEY (erp_tenant_id, erp_installation_id) REFERENCES ts.erp_tenant_links (tenant_id, installation_id),
            ADD CHECK (num_nonnulls(erp_tenant_id, erp_installation_id, erp_key_version, erp_company_revision) IN (0, 4)),
            ADD CHECK (erp_tenant_id IS NULL OR workforce);

        ALTER TABLE ts.erp_customer_grants ADD COLUMN is_primary boolean NOT NULL DEFAULT false;
        CREATE UNIQUE INDEX erp_customer_primary ON ts.erp_customer_grants (tenant_id, customer_id)
            WHERE is_primary AND revoked_at IS NULL;
        GRANT INSERT ON ts.erp_customer_grants TO taskservice_api;
        GRANT UPDATE (revoked_at) ON ts.erp_customer_grants TO taskservice_api;
        ALTER TABLE ts.requests ADD COLUMN erp_customer_id uuid,
            ADD FOREIGN KEY (tenant_id, erp_customer_id) REFERENCES ts.erp_customers (tenant_id, id);

        CREATE TABLE ts.erp_customer_invites (
            tenant_id uuid NOT NULL, id uuid NOT NULL, company_id uuid NOT NULL,
            customer_id uuid NOT NULL, contact_id uuid NOT NULL, email varchar(254) NOT NULL,
            is_primary boolean NOT NULL, delegated_by varchar(64) CHECK (delegated_by IS NULL OR (delegated_by ~ '^[0-9a-f]{64}$' AND NOT is_primary)),
            digest bytea NOT NULL CHECK (octet_length(digest) = 32),
            issued_at timestamptz NOT NULL, expires_at timestamptz NOT NULL,
            used_at timestamptz, revoked_at timestamptz,
            PRIMARY KEY (tenant_id, id),
            FOREIGN KEY (company_id, tenant_id) REFERENCES ts.tenants (company_id, id),
            FOREIGN KEY (tenant_id, customer_id, contact_id) REFERENCES ts.erp_contacts (tenant_id, customer_id, id)
        );
        CREATE UNIQUE INDEX erp_customer_invite_open ON ts.erp_customer_invites (tenant_id, customer_id, contact_id)
            WHERE used_at IS NULL AND revoked_at IS NULL;
        CREATE TABLE ts.native_customer_links (
            id uuid PRIMARY KEY, account_id uuid NOT NULL REFERENCES ts.native_accounts(id),
            purpose varchar(12) NOT NULL CHECK (purpose IN ('magic', 'recovery')),
            digest bytea NOT NULL CHECK (octet_length(digest) = 32), issued_at timestamptz NOT NULL,
            expires_at timestamptz NOT NULL, used_at timestamptz
        );
        CREATE INDEX native_customer_links_recent ON ts.native_customer_links (account_id, purpose, issued_at DESC);
        CREATE INDEX native_customer_links_expiry ON ts.native_customer_links (expires_at);
        GRANT SELECT, INSERT, DELETE, UPDATE (used_at) ON ts.native_customer_links TO taskservice_api;

        CREATE TABLE ts.erp_staff_launches (
            tenant_id uuid NOT NULL, id uuid NOT NULL, installation_id uuid NOT NULL,
            external_id varchar(160) COLLATE "C" NOT NULL, name varchar(120) NOT NULL,
            external_role varchar(64) NOT NULL, revision integer NOT NULL CHECK (revision > 0),
            company_revision integer NOT NULL, key_version integer NOT NULL,
            nonce varchar(43) COLLATE "C" NOT NULL, digest bytea NOT NULL CHECK (octet_length(digest) = 32),
            expires_at timestamptz NOT NULL, used_at timestamptz,
            PRIMARY KEY (tenant_id, id), UNIQUE (installation_id, nonce),
            FOREIGN KEY (tenant_id, installation_id) REFERENCES ts.erp_tenant_links (tenant_id, installation_id)
        );
        CREATE TABLE ts.erp_staff_users (
            tenant_id uuid NOT NULL, installation_id uuid NOT NULL, external_id varchar(160) COLLATE "C" NOT NULL,
            account_id uuid NOT NULL UNIQUE REFERENCES ts.native_accounts(id), member_id uuid NOT NULL,
            external_role varchar(64) NOT NULL, revision integer NOT NULL CHECK (revision > 0), revoked_at timestamptz,
            PRIMARY KEY (tenant_id, installation_id, external_id),
            FOREIGN KEY (tenant_id, installation_id) REFERENCES ts.erp_tenant_links (tenant_id, installation_id),
            FOREIGN KEY (tenant_id, member_id) REFERENCES ts.members (tenant_id, id)
        );
        DO $$ DECLARE relation text;
        BEGIN
            FOREACH relation IN ARRAY ARRAY['erp_customer_invites', 'erp_staff_launches', 'erp_staff_users'] LOOP
                EXECUTE format('ALTER TABLE ts.%I ENABLE ROW LEVEL SECURITY', relation);
                EXECUTE format('ALTER TABLE ts.%I FORCE ROW LEVEL SECURITY', relation);
                EXECUTE format('CREATE POLICY tenant_scope ON ts.%I TO taskservice_api
                   USING (tenant_id = nullif(current_setting(''taskservice.tenant'', true), '''')::uuid)
                   WITH CHECK (tenant_id = nullif(current_setting(''taskservice.tenant'', true), '''')::uuid)', relation);
            END LOOP;
        END $$;
        CREATE POLICY platform_launch ON ts.erp_staff_launches TO taskservice_platform USING (true) WITH CHECK (true);
        GRANT SELECT, INSERT ON ts.erp_staff_launches TO taskservice_platform;
        GRANT SELECT, UPDATE (used_at) ON ts.erp_staff_launches TO taskservice_api;
        GRANT SELECT, INSERT ON ts.erp_customer_invites, ts.erp_staff_users TO taskservice_api;
        GRANT UPDATE (used_at, revoked_at) ON ts.erp_customer_invites TO taskservice_api;
        GRANT UPDATE (external_role, revision, revoked_at) ON ts.erp_staff_users TO taskservice_api;
        GRANT UPDATE (name, role) ON ts.members TO taskservice_api;
        CREATE FUNCTION ts.guard_erp_staff_role() RETURNS trigger LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $body$
        BEGIN
            IF current_user = 'taskservice_api' AND (OLD.name, OLD.role) IS DISTINCT FROM (NEW.name, NEW.role)
                AND NOT EXISTS (SELECT FROM ts.erp_staff_users u WHERE u.tenant_id = OLD.tenant_id AND u.member_id = OLD.id
                    AND u.revoked_at IS NULL AND ts.erp_exchange_scope(u.tenant_id, u.installation_id)) THEN
                RAISE EXCEPTION 'ERP role changes require an active scoped workforce binding' USING ERRCODE = 'insufficient_privilege';
            END IF;
            RETURN NEW;
        END;
        $body$;
        CREATE TRIGGER guard_erp_staff_role BEFORE UPDATE OF name, role ON ts.members
            FOR EACH ROW EXECUTE FUNCTION ts.guard_erp_staff_role();

        CREATE FUNCTION ts.create_erp_workforce_account(target uuid, installation uuid, account uuid)
        RETURNS boolean LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $body$
            WITH created AS (
                INSERT INTO ts.native_accounts (id, email, password_hash, workforce, erp_managed)
                SELECT account, account::text || '@erp-account.invalid', '', true, true
                WHERE ts.erp_exchange_scope(target, installation)
                RETURNING id
            ) SELECT EXISTS (SELECT FROM created);
        $body$;
        REVOKE ALL ON FUNCTION ts.create_erp_workforce_account(uuid,uuid,uuid) FROM PUBLIC;
        GRANT EXECUTE ON FUNCTION ts.create_erp_workforce_account(uuid,uuid,uuid) TO taskservice_api;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        SET LOCAL row_security = off;
        LOCK TABLE ts.erp_customer_invites, ts.erp_customer_grants, ts.erp_staff_launches, ts.erp_staff_users,
            ts.native_customer_links, ts.native_accounts, ts.native_sessions, ts.requests IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.erp_customer_invites) OR EXISTS (SELECT FROM ts.erp_staff_launches) OR
               EXISTS (SELECT FROM ts.erp_staff_users) OR EXISTS (SELECT FROM ts.native_customer_links) OR
               EXISTS (SELECT FROM ts.native_accounts WHERE verified_at IS NOT NULL OR erp_managed) OR
               EXISTS (SELECT FROM ts.erp_customer_grants WHERE is_primary) OR EXISTS (SELECT FROM ts.requests WHERE erp_customer_id IS NOT NULL) THEN
                RAISE EXCEPTION 'Preserve ERP onboarding and verified account data before reverting.';
            END IF;
        END $$;
        DROP FUNCTION ts.create_erp_workforce_account(uuid,uuid,uuid);
        DROP TRIGGER guard_erp_staff_role ON ts.members;
        DROP FUNCTION ts.guard_erp_staff_role();
        REVOKE UPDATE (name, role) ON ts.members FROM taskservice_api;
        DROP TABLE ts.erp_customer_invites, ts.erp_staff_launches, ts.erp_staff_users, ts.native_customer_links;
        ALTER TABLE ts.requests DROP COLUMN erp_customer_id;
        REVOKE INSERT, UPDATE (revoked_at) ON ts.erp_customer_grants FROM taskservice_api;
        ALTER TABLE ts.erp_customer_grants DROP COLUMN is_primary;
        ALTER TABLE ts.native_sessions DROP COLUMN erp_tenant_id, DROP COLUMN erp_installation_id,
            DROP COLUMN erp_key_version, DROP COLUMN erp_company_revision;
        ALTER TABLE ts.native_accounts DROP COLUMN verified_at, DROP COLUMN mail_tenant_id, DROP COLUMN erp_managed;
        """);
}
