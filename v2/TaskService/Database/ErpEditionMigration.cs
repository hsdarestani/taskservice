using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261209004000_ErpEdition")]
public sealed class ErpEditionMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE ts.companies (
            id uuid PRIMARY KEY,
            edition varchar(16) NOT NULL DEFAULT 'standalone' CHECK (edition IN ('standalone', 'erp')),
            active boolean NOT NULL DEFAULT true,
            revision integer NOT NULL DEFAULT 1 CHECK (revision > 0)
        );
        INSERT INTO ts.companies (id) SELECT id FROM ts.tenants;
        ALTER TABLE ts.tenants ADD COLUMN company_id uuid;
        UPDATE ts.tenants SET company_id = id;
        ALTER TABLE ts.tenants ALTER COLUMN company_id SET NOT NULL,
            ADD FOREIGN KEY (company_id) REFERENCES ts.companies (id),
            ADD CONSTRAINT tenants_company_id_key UNIQUE (company_id, id);

        -- Existing bootstrap scripts and old application versions still insert a tenant without a parent.
        CREATE FUNCTION ts.default_tenant_company() RETURNS trigger
        LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $$
        BEGIN
            IF NEW.company_id IS NULL THEN
                INSERT INTO ts.companies (id) VALUES (NEW.id);
                NEW.company_id := NEW.id;
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER default_tenant_company BEFORE INSERT ON ts.tenants
            FOR EACH ROW EXECUTE FUNCTION ts.default_tenant_company();

        CREATE TABLE ts.erp_installations (
            id uuid PRIMARY KEY,
            company_id uuid NOT NULL REFERENCES ts.companies (id),
            external_id varchar(160) COLLATE "C" NOT NULL CHECK (external_id ~ '^[!-~]+$'),
            UNIQUE (company_id, id),
            UNIQUE (company_id, external_id)
        );
        CREATE TABLE ts.erp_tenant_links (
            tenant_id uuid PRIMARY KEY,
            company_id uuid NOT NULL,
            installation_id uuid NOT NULL,
            external_id varchar(160) COLLATE "C" NOT NULL CHECK (external_id ~ '^[!-~]+$'),
            FOREIGN KEY (company_id, tenant_id) REFERENCES ts.tenants (company_id, id),
            FOREIGN KEY (company_id, installation_id) REFERENCES ts.erp_installations (company_id, id),
            UNIQUE (installation_id, external_id)
        );
        CREATE TABLE ts.erp_customers (
            tenant_id uuid NOT NULL REFERENCES ts.erp_tenant_links (tenant_id),
            id uuid NOT NULL,
            external_number varchar(160) COLLATE "C" NOT NULL CHECK (external_number ~ '^[!-~]+$'),
            name varchar(160) NOT NULL CHECK (btrim(name) <> ''),
            active boolean NOT NULL DEFAULT true,
            PRIMARY KEY (tenant_id, id),
            UNIQUE (tenant_id, external_number)
        );
        CREATE TABLE ts.erp_contacts (
            tenant_id uuid NOT NULL,
            customer_id uuid NOT NULL,
            id uuid NOT NULL,
            external_id varchar(160) COLLATE "C" NOT NULL CHECK (external_id ~ '^[!-~]+$'),
            name varchar(160) NOT NULL CHECK (btrim(name) <> ''),
            email varchar(254),
            active boolean NOT NULL DEFAULT true,
            PRIMARY KEY (tenant_id, customer_id, id),
            FOREIGN KEY (tenant_id, customer_id) REFERENCES ts.erp_customers (tenant_id, id),
            UNIQUE (tenant_id, customer_id, external_id)
        );
        CREATE TABLE ts.erp_customer_grants (
            company_id uuid NOT NULL,
            tenant_id uuid NOT NULL,
            customer_id uuid NOT NULL,
            subject_key varchar(64) NOT NULL CHECK (subject_key ~ '^[0-9a-f]{64}$'),
            contact_id uuid,
            revoked_at timestamptz,
            PRIMARY KEY (tenant_id, customer_id, subject_key),
            FOREIGN KEY (company_id, tenant_id) REFERENCES ts.tenants (company_id, id),
            FOREIGN KEY (tenant_id, customer_id) REFERENCES ts.erp_customers (tenant_id, id),
            FOREIGN KEY (tenant_id, customer_id, contact_id) REFERENCES ts.erp_contacts (tenant_id, customer_id, id)
        );
        CREATE INDEX erp_customer_grants_subject ON ts.erp_customer_grants (tenant_id, subject_key);

        DO $$ DECLARE relation text;
        BEGIN
            FOREACH relation IN ARRAY ARRAY['erp_tenant_links', 'erp_customers', 'erp_contacts', 'erp_customer_grants'] LOOP
                EXECUTE format('ALTER TABLE ts.%I ENABLE ROW LEVEL SECURITY', relation);
                EXECUTE format('ALTER TABLE ts.%I FORCE ROW LEVEL SECURITY', relation);
                EXECUTE format(
                    'CREATE POLICY tenant_scope ON ts.%I TO taskservice_api
                     USING (tenant_id = nullif(current_setting(''taskservice.tenant'', true), '''')::uuid)
                     WITH CHECK (tenant_id = nullif(current_setting(''taskservice.tenant'', true), '''')::uuid)', relation);
            END LOOP;
        END $$;
        ALTER TABLE ts.erp_installations ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.erp_installations FORCE ROW LEVEL SECURITY;
        CREATE POLICY platform_installations ON ts.erp_installations TO taskservice_platform USING (true) WITH CHECK (true);
        CREATE POLICY tenant_installation ON ts.erp_installations TO taskservice_api
            USING (EXISTS (SELECT FROM ts.erp_tenant_links link WHERE link.installation_id = erp_installations.id));
        CREATE POLICY platform_metadata ON ts.erp_tenant_links TO taskservice_platform USING (true) WITH CHECK (true);
        GRANT SELECT ON ts.companies TO taskservice_api, taskservice_worker, taskservice_platform;
        GRANT INSERT, UPDATE (edition, active, revision) ON ts.companies TO taskservice_platform;
        GRANT SELECT, INSERT ON ts.erp_installations, ts.erp_tenant_links TO taskservice_platform;
        GRANT SELECT ON ts.erp_installations, ts.erp_tenant_links, ts.erp_customers, ts.erp_contacts, ts.erp_customer_grants TO taskservice_api;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        SET LOCAL row_security = off;
        LOCK TABLE ts.tenants, ts.companies, ts.erp_installations, ts.erp_tenant_links,
            ts.erp_customers, ts.erp_contacts, ts.erp_customer_grants IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.erp_installations) OR
               EXISTS (SELECT FROM ts.companies WHERE edition <> 'standalone' OR NOT active) OR
               EXISTS (SELECT FROM ts.tenants WHERE company_id <> id) OR
               EXISTS (SELECT FROM ts.companies c WHERE NOT EXISTS (SELECT FROM ts.tenants t WHERE t.company_id = c.id)) THEN
                RAISE EXCEPTION 'Preserve company and ERP data before reverting.';
            END IF;
        END $$;
        DROP TABLE ts.erp_customer_grants, ts.erp_contacts, ts.erp_customers, ts.erp_tenant_links, ts.erp_installations;
        DROP TRIGGER default_tenant_company ON ts.tenants;
        DROP FUNCTION ts.default_tenant_company();
        ALTER TABLE ts.tenants DROP COLUMN company_id;
        DROP TABLE ts.companies;
        """);
}
