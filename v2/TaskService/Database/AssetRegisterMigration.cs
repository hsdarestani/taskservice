using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261128001200_AssetRegister")]
public sealed class AssetRegisterMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE ts.register_entries (
          tenant_id uuid NOT NULL REFERENCES ts.tenants, id uuid NOT NULL,
          kind text NOT NULL CHECK (kind IN ('customer','building','asset')), parent_id uuid,
          parent_kind text GENERATED ALWAYS AS (CASE kind WHEN 'building' THEN 'customer' WHEN 'asset' THEN 'building' END) STORED,
          label varchar(160) NOT NULL, reference varchar(120) NOT NULL, details varchar(1600) NOT NULL,
          revision integer NOT NULL CHECK (revision > 0),
          CHECK ((kind = 'customer') = (parent_id IS NULL)),
          PRIMARY KEY (tenant_id,id), UNIQUE (tenant_id,id,kind),
          FOREIGN KEY (tenant_id,parent_id,parent_kind) REFERENCES ts.register_entries(tenant_id,id,kind));
        CREATE INDEX register_children ON ts.register_entries(tenant_id,parent_id,id);
        ALTER TABLE ts.register_entries ENABLE ROW LEVEL SECURITY;
        ALTER TABLE ts.register_entries FORCE ROW LEVEL SECURITY;
        CREATE POLICY tenant_scope ON ts.register_entries
          USING (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid)
          WITH CHECK (tenant_id = nullif(current_setting('taskservice.tenant',true),'')::uuid);
        GRANT SELECT, INSERT ON ts.register_entries TO taskservice_api;
        GRANT UPDATE(label,reference,details,revision) ON ts.register_entries TO taskservice_api;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.register_entries IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS (SELECT FROM ts.register_entries) THEN
          RAISE EXCEPTION 'Preserve customer, building and asset records before reverting.';
        END IF; END $$;
        DROP TABLE ts.register_entries;
        """);
}

public sealed record RegisterEntry(Guid TenantId, Guid Id, string Kind, Guid? ParentId,
    string Label, string Reference, string Details, int Revision)
{
    public string Label { get; set; } = Label;
    public string Reference { get; set; } = Reference;
    public string Details { get; set; } = Details;
    public int Revision { get; set; } = Revision;
}
