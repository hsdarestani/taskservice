using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskService.Database;

[DbContext(typeof(ServiceDb))]
[Migration("20261204002700_WorkPhoto")]
public sealed class WorkPhotoMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE ts.request_photos ADD COLUMN workforce_only boolean NOT NULL DEFAULT false;
        ALTER TABLE ts.request_photos DROP CONSTRAINT request_photos_ordinal_check;
        ALTER TABLE ts.request_photos ADD CONSTRAINT request_photos_evidence_ordinal CHECK (
            (NOT workforce_only AND ordinal BETWEEN 1 AND 3) OR
            (workforce_only AND ordinal BETWEEN 4 AND 9));
        CREATE POLICY request_photo_workforce_access ON ts.request_photos AS RESTRICTIVE FOR SELECT TO taskservice_api
            USING (NOT workforce_only OR request_id::text = current_setting('taskservice.work_photo_request', true));
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        LOCK TABLE ts.request_photos IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT FROM ts.request_photos WHERE workforce_only) THEN
                RAISE EXCEPTION 'Preserve private work evidence before reverting.';
            END IF;
        END $$;
        DROP POLICY request_photo_workforce_access ON ts.request_photos;
        ALTER TABLE ts.request_photos DROP CONSTRAINT request_photos_evidence_ordinal;
        ALTER TABLE ts.request_photos DROP COLUMN workforce_only;
        ALTER TABLE ts.request_photos ADD CONSTRAINT request_photos_ordinal_check CHECK (ordinal BETWEEN 1 AND 3);
        """);
}
