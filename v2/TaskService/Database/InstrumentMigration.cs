using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261129001700_Instruments")]
public sealed class InstrumentMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE ts.instrument_versions (
          tenant_id uuid NOT NULL, id uuid NOT NULL, revision integer NOT NULL CHECK (revision > 0),
          name text NOT NULL, serial text NOT NULL, certificate_reference text NOT NULL,
          calibrated_on date NOT NULL, valid_until date NOT NULL CHECK (valid_until >= calibrated_on),
          active boolean NOT NULL, member_id uuid NOT NULL, at timestamptz NOT NULL,
          PRIMARY KEY(tenant_id,id,revision),
          FOREIGN KEY(tenant_id,member_id) REFERENCES ts.members(tenant_id,id));
        CREATE INDEX instrument_serial_lookup ON ts.instrument_versions(tenant_id,lower(serial));
        ALTER TABLE ts.instrument_versions ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.instrument_versions FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.instrument_versions
          USING (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid)
          WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid);
        GRANT SELECT, INSERT ON ts.instrument_versions TO taskservice_api;
        ALTER TABLE ts.inspections ADD COLUMN instrument_snapshot text;
        GRANT UPDATE(instrument_snapshot) ON ts.inspections TO taskservice_api;
        """);
    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.instrument_versions, ts.inspections IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
          IF EXISTS (SELECT FROM ts.instrument_versions) OR EXISTS (SELECT FROM ts.inspections WHERE instrument_snapshot IS NOT NULL) THEN
            RAISE EXCEPTION 'Archive instrument evidence before reverting.';
          END IF;
        END $$;
        ALTER TABLE ts.inspections DROP COLUMN instrument_snapshot;
        DROP TABLE ts.instrument_versions;
        """);
}
public sealed record InstrumentVersion(Guid TenantId, Guid Id, int Revision, string Name, string Serial,
    string CertificateReference, DateOnly CalibratedOn, DateOnly ValidUntil, bool Active, Guid MemberId, DateTimeOffset At);
