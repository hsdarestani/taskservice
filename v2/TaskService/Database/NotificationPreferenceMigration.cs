using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261203002200_NotificationPreferences")]
public sealed class NotificationPreferenceMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE ts.notification_preferences (
          tenant_id uuid NOT NULL REFERENCES ts.tenants(id),
          customer_key varchar(64) NOT NULL,
          document_email boolean NOT NULL,
          PRIMARY KEY (tenant_id, customer_key));
        ALTER TABLE ts.notification_preferences ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.notification_preferences FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.notification_preferences
          USING (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid)
          WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid);
        GRANT SELECT, INSERT, UPDATE (document_email) ON ts.notification_preferences TO taskservice_api;
        GRANT SELECT ON ts.notification_preferences TO taskservice_worker;
        GRANT SELECT (tenant_id, id, customer_key, contact_email) ON ts.requests TO taskservice_worker;
        GRANT SELECT (tenant_id, request_id, sequence, revision, action, recipient_key)
            ON ts.inspection_publications TO taskservice_worker;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.notification_preferences IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.notification_preferences) THEN
                RAISE EXCEPTION 'Preserve customer notification preferences before reverting.';
            END IF;
        END $$;
        REVOKE SELECT (tenant_id, request_id, sequence, revision, action, recipient_key)
            ON ts.inspection_publications FROM taskservice_worker;
        REVOKE SELECT (tenant_id, id, customer_key, contact_email) ON ts.requests FROM taskservice_worker;
        DROP TABLE ts.notification_preferences;
        """);
}

public sealed record NotificationPreference(Guid TenantId, string CustomerKey, bool DocumentEmail);
