using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261203002300_PushSubscriptions")]
public sealed class PushSubscriptionMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE ts.push_subscriptions (
            tenant_id uuid NOT NULL REFERENCES ts.tenants(id),
            id uuid NOT NULL,
            customer_key varchar(64) NOT NULL,
            session_id uuid NOT NULL REFERENCES ts.native_sessions(id) ON DELETE CASCADE,
            endpoint_hash varchar(64) NOT NULL UNIQUE,
            payload text NOT NULL,
            PRIMARY KEY (tenant_id, id),
            UNIQUE (tenant_id, session_id)
        );
        CREATE INDEX push_subscriptions_session ON ts.push_subscriptions(session_id);
        CREATE INDEX push_subscriptions_customer ON ts.push_subscriptions(tenant_id, customer_key);
        ALTER TABLE ts.push_subscriptions ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.push_subscriptions FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.push_subscriptions
          USING (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid)
          WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid);
        GRANT SELECT, INSERT, UPDATE, DELETE ON ts.push_subscriptions TO taskservice_api;
        GRANT SELECT, DELETE ON ts.push_subscriptions TO taskservice_worker;
        GRANT SELECT (id, workforce, revoked_at, expires_at) ON ts.native_sessions TO taskservice_worker;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.push_subscriptions IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.push_subscriptions) THEN
                RAISE EXCEPTION 'Preserve customer push subscriptions before reverting.';
            END IF;
        END $$;
        REVOKE SELECT (id, workforce, revoked_at, expires_at) ON ts.native_sessions FROM taskservice_worker;
        DROP TABLE ts.push_subscriptions;
        """);
}

public sealed record PushDevice(Guid TenantId, Guid Id, string CustomerKey, Guid SessionId, string EndpointHash, string Payload);
