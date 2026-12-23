using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261205003100_DomainClaim")]
public sealed class DomainClaimMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE ts.tenant_domain_claims (
            hostname varchar(253) PRIMARY KEY,
            tenant_id uuid NOT NULL REFERENCES ts.tenants,
            revision integer NOT NULL CHECK (revision > 0),
            proof_digest bytea NOT NULL CHECK (octet_length(proof_digest) = 32),
            expires_at timestamptz NOT NULL,
            verified_at timestamptz,
            retired_at timestamptz
        );
        CREATE INDEX tenant_domain_claims_by_company ON ts.tenant_domain_claims (tenant_id, hostname);
        ALTER TABLE ts.tenant_domain_claims ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.tenant_domain_claims FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.tenant_domain_claims
            USING (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid)
            WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid);
        GRANT SELECT (tenant_id, hostname, verified_at, retired_at) ON ts.tenant_domain_claims TO taskservice_api;
        GRANT SELECT, INSERT ON ts.tenant_domain_claims TO taskservice_platform;
        GRANT UPDATE (revision, proof_digest, expires_at, verified_at, retired_at) ON ts.tenant_domain_claims TO taskservice_platform;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.tenant_domain_claims) THEN
                RAISE EXCEPTION 'Retain the company domain registry before rollback.';
            END IF;
        END $$;
        DROP TABLE ts.tenant_domain_claims;
        """);
}

public sealed record TenantDomainClaim(string Hostname, Guid TenantId)
{
    public int Revision { get; set; } = 1;
    public byte[] ProofDigest { get; set; } = [];
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
    public DateTimeOffset? RetiredAt { get; set; }
}
