using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261129001300_ScopedFeatures")]
public sealed class ScopedFeatureMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE ts.tenants ADD COLUMN scoped_feature_denials text[] NOT NULL DEFAULT '{}';
        GRANT UPDATE (scoped_feature_denials) ON ts.tenants TO taskservice_platform;

        -- The platform role receives only a bounded staff directory, never login subjects or credentials.
        CREATE FUNCTION ts.feature_staff(target uuid, term text, selected uuid)
        RETURNS TABLE(member_id uuid, display_name text, member_role text)
        LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp
        AS $function$
        BEGIN
            PERFORM pg_catalog.set_config('taskservice.tenant',target::text,true);
            RETURN QUERY SELECT m.id, m.name::text, m.role::text FROM ts.members m
              WHERE m.tenant_id = target AND m.active
                AND (selected IS NULL OR m.id = selected)
                AND (term = '' OR strpos(lower(m.name),lower(term)) > 0 OR strpos(m.id::text,lower(term)) > 0)
              ORDER BY m.name,m.id LIMIT 50;
        END;
        $function$;
        REVOKE ALL ON FUNCTION ts.feature_staff(uuid,text,uuid) FROM PUBLIC;
        GRANT EXECUTE ON FUNCTION ts.feature_staff(uuid,text,uuid) TO taskservice_platform;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.tenants IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.tenants WHERE cardinality(scoped_feature_denials)>0) THEN
                RAISE EXCEPTION 'Export and clear scoped feature restrictions before reverting.';
            END IF;
        END $$;
        DROP FUNCTION ts.feature_staff(uuid,text,uuid);
        ALTER TABLE ts.tenants DROP COLUMN scoped_feature_denials;
        """);
}
