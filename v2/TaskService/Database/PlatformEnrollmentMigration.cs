using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261209003000_PlatformEnrollment")]
public sealed class PlatformEnrollmentMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE ts.native_accounts ADD COLUMN setup_password_hash text;
        ALTER TABLE ts.native_accounts ADD COLUMN setup_expires_at timestamptz;
        ALTER TABLE ts.native_accounts ADD CONSTRAINT native_account_platform_setup
            CHECK ((setup_password_hash IS NULL AND setup_expires_at IS NULL)
                OR (platform_admin AND setup_password_hash IS NOT NULL AND setup_expires_at IS NOT NULL));
        GRANT UPDATE (setup_password_hash, setup_expires_at) ON ts.native_accounts TO taskservice_api;

        CREATE FUNCTION ts.guard_platform_setup_update() RETURNS trigger
        LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $$
        BEGIN
            IF current_user = 'taskservice_api'
                AND (NEW.setup_password_hash IS NOT NULL OR NEW.setup_expires_at IS NOT NULL) THEN
                RAISE EXCEPTION 'Only the native account operator may issue platform enrollment'
                    USING ERRCODE = '42501';
            END IF;
            RETURN NEW;
        END;
        $$;
        CREATE TRIGGER guard_platform_setup_update
            BEFORE UPDATE OF setup_password_hash, setup_expires_at ON ts.native_accounts
            FOR EACH ROW EXECUTE FUNCTION ts.guard_platform_setup_update();
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.native_accounts IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.native_accounts WHERE setup_expires_at IS NOT NULL) THEN
                RAISE EXCEPTION 'Resolve pending platform enrollments before reverting.';
            END IF;
        END $$;
        DROP TRIGGER guard_platform_setup_update ON ts.native_accounts;
        DROP FUNCTION ts.guard_platform_setup_update();
        ALTER TABLE ts.native_accounts DROP COLUMN setup_password_hash, DROP COLUMN setup_expires_at;
        """);
}
