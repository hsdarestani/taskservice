using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261205003400_PrivacyCases")]
public sealed class PrivacyCaseMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE ts.privacy_cases (
            tenant_id uuid NOT NULL,
            id uuid NOT NULL,
            request_id uuid NOT NULL,
            customer_key varchar(64) NOT NULL,
            kind varchar(16) NOT NULL CHECK (kind IN ('access','correction','erasure','restriction')),
            state varchar(16) NOT NULL CHECK (state IN ('open','review','hold','closed')),
            revision integer NOT NULL CHECK (revision > 0),
            created_at timestamptz NOT NULL,
            updated_at timestamptz NOT NULL,
            decision_reference varchar(80),
            PRIMARY KEY (tenant_id, id),
            FOREIGN KEY (tenant_id, request_id) REFERENCES ts.requests (tenant_id, id)
        );
        CREATE UNIQUE INDEX privacy_case_pending ON ts.privacy_cases (tenant_id,request_id,customer_key,kind) WHERE state <> 'closed';
        CREATE INDEX privacy_case_customer ON ts.privacy_cases (tenant_id,request_id,customer_key,id);
        ALTER TABLE ts.privacy_cases ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.privacy_cases FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.privacy_cases
            USING (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid)
            WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid);
        GRANT SELECT, INSERT ON ts.privacy_cases TO taskservice_api;
        GRANT UPDATE (state,revision,updated_at,decision_reference) ON ts.privacy_cases TO taskservice_api;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.privacy_cases IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.privacy_cases) THEN
                RAISE EXCEPTION 'Archive privacy cases before reverting.';
            END IF;
        END $$;
        DROP TABLE ts.privacy_cases;
        """);
}

public sealed record PrivacyCase(Guid TenantId, Guid Id, Guid RequestId, string CustomerKey, string Kind, DateTimeOffset CreatedAt)
{
    public string State { get; set; } = "open";
    public int Revision { get; set; } = 1;
    public DateTimeOffset UpdatedAt { get; set; } = CreatedAt;
    public string? DecisionReference { get; set; }
}
