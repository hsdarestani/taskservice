using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261209008200_ErpProspects")]
public sealed class ErpProspectsMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE ts.erp_portals ADD COLUMN prospect_json jsonb NOT NULL DEFAULT '{}';
        GRANT UPDATE (prospect_json) ON ts.erp_portals TO taskservice_api;
        ALTER TABLE ts.requests
            ADD COLUMN prospect_state varchar(16) CHECK (prospect_state IN
                ('unverified','review','accepted','rejected','spam','converted','anonymized')),
            ADD COLUMN prospect_disposed_at timestamptz,
            ADD COLUMN prospect_forwarded_at timestamptz,
            ADD COLUMN prospect_retention_hold boolean NOT NULL DEFAULT false,
            ADD COLUMN prospect_mail_id uuid,
            ADD CONSTRAINT prospect_request_boundary CHECK (prospect_state IS NULL OR (
                erp_customer_id IS NULL AND
                (prospect_state NOT IN ('unverified','review') OR state = 'received' AND prospect_forwarded_at IS NULL) AND
                (prospect_state <> 'unverified' OR customer_key IS NULL) AND
                (prospect_state NOT IN ('review','accepted','rejected','spam','converted') OR customer_key IS NOT NULL) AND
                (prospect_state <> 'accepted' OR prospect_forwarded_at IS NOT NULL OR state = 'received') AND
                (prospect_state NOT IN ('rejected','spam','anonymized') OR state = 'cancelled' AND prospect_forwarded_at IS NULL) AND
                (prospect_state <> 'converted' OR prospect_forwarded_at IS NOT NULL)));
        CREATE INDEX prospect_request_queue ON ts.requests (tenant_id, prospect_state, id) WHERE prospect_state IS NOT NULL;
        CREATE INDEX prospect_request_throttle ON ts.requests (tenant_id, contact_email, created_at) WHERE prospect_state IS NOT NULL;
        CREATE TABLE ts.erp_prospect_conversions (
            tenant_id uuid NOT NULL,
            request_id uuid NOT NULL,
            approval_id uuid NOT NULL,
            customer_id uuid NOT NULL,
            contact_id uuid NOT NULL,
            is_primary boolean NOT NULL,
            approved_at timestamptz NOT NULL,
            completed_at timestamptz,
            PRIMARY KEY (tenant_id, request_id),
            FOREIGN KEY (tenant_id, request_id) REFERENCES ts.requests (tenant_id, id),
            FOREIGN KEY (tenant_id, customer_id, contact_id) REFERENCES ts.erp_contacts (tenant_id, customer_id, id)
        );
        ALTER TABLE ts.erp_prospect_conversions ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.erp_prospect_conversions FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.erp_prospect_conversions TO taskservice_api
            USING (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid)
            WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant', true),'')::uuid AND EXISTS (
                SELECT FROM ts.erp_tenant_links link JOIN ts.companies c ON c.id = link.company_id
                WHERE link.tenant_id = erp_prospect_conversions.tenant_id AND c.active AND c.edition = 'erp'));
        GRANT SELECT, INSERT ON ts.erp_prospect_conversions TO taskservice_api;
        GRANT UPDATE (approval_id, customer_id, contact_id, is_primary, approved_at, completed_at)
            ON ts.erp_prospect_conversions TO taskservice_api;

        CREATE FUNCTION ts.anonymize_erp_prospect(target uuid, request uuid, principal text) RETURNS boolean
        LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $body$
        DECLARE retention integer;
        DECLARE mail_id uuid;
        DECLARE allowed boolean;
        BEGIN
            IF target IS DISTINCT FROM nullif(current_setting('taskservice.tenant', true),'')::uuid THEN RETURN false; END IF;
            SELECT (p.prospect_json ->> 'retentionDays')::integer INTO retention
            FROM ts.erp_portals p WHERE p.tenant_id = target;
            IF retention IS NULL OR retention NOT BETWEEN 1 AND 3650 THEN RETURN false; END IF;

            SELECT true, r.prospect_mail_id INTO allowed, mail_id
            FROM ts.requests r JOIN ts.tenants t ON t.id = r.tenant_id JOIN ts.companies c ON c.id = t.company_id
            WHERE r.tenant_id = target AND r.id = request AND t.active AND c.active AND c.edition = 'erp'
                AND EXISTS (SELECT FROM ts.members m WHERE m.tenant_id = target AND m.subject_key = principal
                            AND m.active AND m.role = 'admin')
                AND NOT EXISTS (SELECT FROM ts.branch_assignments b JOIN ts.members m ON m.tenant_id = b.tenant_id AND m.id = b.member_id
                                WHERE b.tenant_id = target AND b.branch_id IS NOT NULL AND m.subject_key = principal)
                AND r.prospect_state IN ('unverified','rejected','spam') AND r.prospect_forwarded_at IS NULL
                AND NOT r.prospect_retention_hold AND coalesce(r.prospect_disposed_at, r.created_at) <= now() - make_interval(days => retention)
                AND NOT EXISTS (SELECT FROM ts.privacy_cases p WHERE p.tenant_id = target AND p.request_id = request)
                AND NOT EXISTS (SELECT FROM ts.erp_request_receipts e WHERE e.tenant_id = target AND e.request_id = request)
                FOR UPDATE OF r;
            IF NOT coalesce(allowed, false) THEN RETURN false; END IF;
            PERFORM 1 FROM ts.outbox o WHERE o.tenant_id = target AND (o.id = mail_id OR
                CASE WHEN o.kind = 'request_photo_scan' THEN o.payload::jsonb ->> 'requestId' = request::text ELSE false END)
                FOR UPDATE;
            IF EXISTS (SELECT FROM ts.outbox o WHERE o.tenant_id = target AND o.leased_until > now() AND
                o.completed_at IS NULL AND o.dead_at IS NULL AND (o.id = mail_id OR
                CASE WHEN o.kind = 'request_photo_scan' THEN o.payload::jsonb ->> 'requestId' = request::text ELSE false END))
            THEN RETURN false; END IF;

            DELETE FROM ts.outbox o WHERE o.tenant_id = target AND (o.id = mail_id OR
                CASE WHEN o.kind = 'request_photo_scan' THEN o.payload::jsonb ->> 'requestId' = request::text ELSE false END);
            DELETE FROM ts.request_photo_files f WHERE f.tenant_id = target AND f.request_id = request;
            DELETE FROM ts.request_photos p WHERE p.tenant_id = target AND p.request_id = request;
            DELETE FROM ts.claims c WHERE c.tenant_id = target AND c.request_id = request;
            DELETE FROM ts.messages m WHERE m.tenant_id = target AND m.request_id = request;
            DELETE FROM ts.commands c WHERE c.tenant_id = target AND
                (c.resource_id = request OR c.operation IN ('room:customer:' || request, 'room:internal:' || request));
            UPDATE ts.history h SET private_note = NULL WHERE h.tenant_id = target AND h.request_id = request AND h.private_note IS NOT NULL;
            UPDATE ts.requests r SET title = 'Anfrage anonymisiert', description = '', contact_email = 'redacted@taskservice.invalid',
                contact_name = NULL, contact_phone = NULL, customer_key = NULL, intake_answers_json = '[]', service_category = NULL,
                prospect_state = 'anonymized', prospect_mail_id = NULL, state = 'cancelled', revision = revision + 1
                WHERE r.tenant_id = target AND r.id = request;
            INSERT INTO ts.audit (tenant_id,id,actor,action,object_id,at)
                VALUES (target,gen_random_uuid(),principal,'erp.prospect.anonymized',request,now());
            RETURN true;
        END;
        $body$;
        REVOKE ALL ON FUNCTION ts.anonymize_erp_prospect(uuid,uuid,text) FROM PUBLIC;
        GRANT EXECUTE ON FUNCTION ts.anonymize_erp_prospect(uuid,uuid,text) TO taskservice_api;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.requests, ts.erp_portals, ts.erp_prospect_conversions IN ACCESS EXCLUSIVE MODE;
        SET LOCAL row_security = off;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.requests WHERE prospect_state IS NOT NULL) OR
               EXISTS (SELECT FROM ts.erp_portals WHERE prospect_json <> '{}') THEN
                RAISE EXCEPTION 'Preserve prospect requests, conversion history and policy before reverting.';
            END IF;
        END $$;
        DROP FUNCTION ts.anonymize_erp_prospect(uuid,uuid,text);
        DROP TABLE ts.erp_prospect_conversions;
        ALTER TABLE ts.requests DROP CONSTRAINT prospect_request_boundary, DROP COLUMN prospect_state,
            DROP COLUMN prospect_disposed_at, DROP COLUMN prospect_forwarded_at,
            DROP COLUMN prospect_retention_hold, DROP COLUMN prospect_mail_id;
        ALTER TABLE ts.erp_portals DROP COLUMN prospect_json;
        """);
}

public sealed record ErpProspectConversion(Guid TenantId, Guid RequestId)
{
    public Guid ApprovalId { get; set; }
    public Guid CustomerId { get; set; }
    public Guid ContactId { get; set; }
    public bool IsPrimary { get; set; }
    public DateTimeOffset ApprovedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}
