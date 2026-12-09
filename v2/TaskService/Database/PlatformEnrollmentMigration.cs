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
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("Use the verified backup and rollback procedure.");
}
