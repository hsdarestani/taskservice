using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261209005000_ErpRegistration")]
public sealed class ErpRegistrationMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE ts.companies
            ADD COLUMN external_scope varchar(64) COLLATE "C" CHECK (external_scope ~ '^[A-Za-z0-9_-]+$'),
            ADD COLUMN external_reference varchar(160) COLLATE "C" CHECK (external_reference ~ '^[!-~]+$'),
            ADD CONSTRAINT company_external_identity CHECK ((external_scope IS NULL) = (external_reference IS NULL)),
            ADD UNIQUE (external_scope, external_reference);

        ALTER TABLE ts.platform_audit ALTER COLUMN tenant_id DROP NOT NULL,
            ADD COLUMN company_id uuid REFERENCES ts.companies,
            ADD COLUMN target_id uuid,
            ADD CONSTRAINT platform_audit_scope CHECK (num_nonnulls(tenant_id, company_id) = 1);

        CREATE TABLE ts.erp_installation_credentials (
            installation_id uuid PRIMARY KEY REFERENCES ts.erp_installations,
            public_key bytea CHECK (octet_length(public_key) = 91),
            key_version integer NOT NULL DEFAULT 0 CHECK (key_version >= 0),
            registered_at timestamptz,
            revoked_at timestamptz,
            code_digest bytea UNIQUE CHECK (octet_length(code_digest) = 32),
            code_expires_at timestamptz,
            CHECK ((code_digest IS NULL) = (code_expires_at IS NULL)),
            CHECK ((registered_at IS NULL) = (key_version = 0)),
            CHECK (public_key IS NOT NULL OR registered_at IS NULL OR revoked_at IS NOT NULL),
            CHECK (revoked_at IS NULL OR (public_key IS NULL AND code_digest IS NULL))
        );
        CREATE TABLE ts.erp_proof_nonces (
            installation_id uuid NOT NULL REFERENCES ts.erp_installations,
            nonce varchar(43) COLLATE "C" NOT NULL,
            expires_at timestamptz NOT NULL,
            PRIMARY KEY (installation_id, nonce)
        );
        CREATE INDEX erp_nonces_expiry ON ts.erp_proof_nonces (expires_at);

        ALTER TABLE ts.erp_installation_credentials ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.erp_installation_credentials FORCE ROW LEVEL SECURITY;
        ALTER TABLE ts.erp_proof_nonces ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.erp_proof_nonces FORCE ROW LEVEL SECURITY;
        CREATE POLICY platform_credentials ON ts.erp_installation_credentials TO taskservice_platform USING (true) WITH CHECK (true);
        CREATE POLICY platform_nonces ON ts.erp_proof_nonces TO taskservice_platform USING (true) WITH CHECK (true);
        GRANT SELECT, INSERT, UPDATE ON ts.erp_installation_credentials TO taskservice_platform;
        GRANT SELECT, INSERT, DELETE ON ts.erp_proof_nonces TO taskservice_platform;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        SET LOCAL row_security = off;
        LOCK TABLE ts.companies, ts.platform_audit, ts.erp_installation_credentials, ts.erp_proof_nonces IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.erp_installation_credentials) OR
               EXISTS (SELECT FROM ts.companies WHERE external_scope IS NOT NULL) OR
               EXISTS (SELECT FROM ts.platform_audit WHERE company_id IS NOT NULL) THEN
                RAISE EXCEPTION 'Preserve ERP registrations and company audit history before reverting.';
            END IF;
        END $$;
        DROP TABLE ts.erp_proof_nonces, ts.erp_installation_credentials;
        ALTER TABLE ts.platform_audit DROP CONSTRAINT platform_audit_scope,
            DROP COLUMN target_id, DROP COLUMN company_id, ALTER COLUMN tenant_id SET NOT NULL;
        ALTER TABLE ts.companies DROP CONSTRAINT company_external_identity, DROP COLUMN external_reference, DROP COLUMN external_scope;
        """);
}
