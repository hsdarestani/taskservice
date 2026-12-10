using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261209008100_ErpStageTwo")]
public sealed class ErpStageTwoMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE ts.erp_portals ADD COLUMN stage_two_json jsonb NOT NULL DEFAULT '{}';
        GRANT UPDATE (stage_two_json) ON ts.erp_portals TO taskservice_api;
        CREATE POLICY tenant_relay_status ON ts.erp_installation_credentials FOR SELECT TO taskservice_api
            USING (EXISTS (SELECT FROM ts.erp_tenant_links link WHERE link.installation_id = erp_installation_credentials.installation_id));
        GRANT SELECT (installation_id, key_version, revoked_at) ON ts.erp_installation_credentials TO taskservice_api;

        CREATE TABLE ts.erp_self_registrations (
            tenant_id uuid NOT NULL,
            id uuid NOT NULL,
            customer_id uuid NOT NULL,
            contact_id uuid NOT NULL,
            email varchar(254) NOT NULL,
            digest bytea NOT NULL CHECK (octet_length(digest) = 32),
            issued_at timestamptz NOT NULL,
            expires_at timestamptz NOT NULL CHECK (expires_at > issued_at),
            verified_at timestamptz,
            decided_at timestamptz,
            invitation_id uuid,
            PRIMARY KEY (tenant_id, id),
            FOREIGN KEY (tenant_id, customer_id, contact_id) REFERENCES ts.erp_contacts(tenant_id, customer_id, id),
            FOREIGN KEY (tenant_id, invitation_id) REFERENCES ts.erp_customer_invites(tenant_id, id),
            CHECK (decided_at IS NULL OR verified_at IS NOT NULL),
            CHECK (invitation_id IS NULL OR decided_at IS NOT NULL)
        );
        CREATE INDEX erp_self_registration_contact ON ts.erp_self_registrations (tenant_id, contact_id, issued_at);
        CREATE INDEX erp_self_registration_retention ON ts.erp_self_registrations (tenant_id, expires_at);
        CREATE UNIQUE INDEX erp_self_registration_invitation ON ts.erp_self_registrations (tenant_id, invitation_id)
            WHERE invitation_id IS NOT NULL;
        ALTER TABLE ts.erp_self_registrations ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.erp_self_registrations FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.erp_self_registrations TO taskservice_api
            USING (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid)
            WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid AND EXISTS (
                SELECT FROM ts.erp_tenant_links link JOIN ts.companies c ON c.id = link.company_id
                WHERE link.tenant_id = erp_self_registrations.tenant_id AND c.active AND c.edition = 'erp'));
        GRANT SELECT, INSERT, DELETE ON ts.erp_self_registrations TO taskservice_api;
        GRANT UPDATE (verified_at, decided_at, invitation_id) ON ts.erp_self_registrations TO taskservice_api;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.erp_self_registrations, ts.erp_portals IN ACCESS EXCLUSIVE MODE;
        SET LOCAL row_security = off;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.erp_self_registrations) OR
               EXISTS (SELECT FROM ts.erp_portals WHERE stage_two_json <> '{}') THEN
                RAISE EXCEPTION 'Preserve ERP access settings and registration history before reverting.';
            END IF;
        END $$;
        DROP TABLE ts.erp_self_registrations;
        REVOKE SELECT (installation_id, key_version, revoked_at) ON ts.erp_installation_credentials FROM taskservice_api;
        DROP POLICY tenant_relay_status ON ts.erp_installation_credentials;
        ALTER TABLE ts.erp_portals DROP COLUMN stage_two_json;
        """);
}

public sealed record ErpSelfRegistration(Guid TenantId, Guid Id, Guid CustomerId, Guid ContactId,
    string Email, byte[] Digest, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt)
{
    public DateTimeOffset? VerifiedAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public Guid? InvitationId { get; set; }
}
