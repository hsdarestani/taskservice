using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261209003100_NativeWorkforceInvite")]
public sealed class NativeWorkforceInviteMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        GRANT INSERT (workforce, totp_cipher, last_totp_step) ON ts.native_accounts TO taskservice_api;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        REVOKE INSERT (workforce, totp_cipher, last_totp_step) ON ts.native_accounts FROM taskservice_api;
        """);
}
