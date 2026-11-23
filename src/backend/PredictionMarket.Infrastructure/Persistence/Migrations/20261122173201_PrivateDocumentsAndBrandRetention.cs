using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PrivateDocumentsAndBrandRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "StoredSha256",
                table: "verification_documents",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "brand_media_assets",
                columns: table => new
                {
                    ObjectName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    UnreferencedSince = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PurgeStartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PurgedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_brand_media_assets", x => x.ObjectName);
                });

            migrationBuilder.CreateIndex(
                name: "IX_brand_media_assets_UnreferencedSince",
                table: "brand_media_assets",
                column: "UnreferencedSince",
                filter: "\"PurgedAt\" IS NULL");
            migrationBuilder.Sql("""
                CREATE FUNCTION premarex_brand_object(url text) RETURNS text
                LANGUAGE sql IMMUTABLE STRICT AS $$
                  SELECT substring(split_part(split_part(url,'?',1),'#',1) from
                    '/api/media/(white-labels/[A-Fa-f0-9-]{32,36}/(?:logo|favicon)[.](?:png|jpg|jpeg|webp|gif))$')
                $$;
                CREATE FUNCTION premarex_sync_brand_media() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE previous_names text[] := '{}'; current_names text[] := '{}'; object_name text;
                BEGIN
                  IF TG_OP <> 'INSERT' THEN
                    previous_names := ARRAY[premarex_brand_object(OLD."LogoUrl"),premarex_brand_object(OLD."LogoDarkUrl"),premarex_brand_object(OLD."FaviconUrl")];
                  END IF;
                  IF TG_OP <> 'DELETE' THEN
                    current_names := ARRAY[premarex_brand_object(NEW."LogoUrl"),premarex_brand_object(NEW."LogoDarkUrl"),premarex_brand_object(NEW."FaviconUrl")];
                  END IF;
                  FOR object_name IN SELECT DISTINCT key FROM unnest(previous_names || current_names) AS key WHERE key IS NOT NULL ORDER BY key LOOP
                    IF object_name = ANY(current_names) THEN
                      INSERT INTO brand_media_assets ("ObjectName","UnreferencedSince") VALUES (object_name,NULL)
                      ON CONFLICT ("ObjectName") DO UPDATE SET "UnreferencedSince"=NULL WHERE brand_media_assets."PurgeStartedAt" IS NULL;
                      IF NOT FOUND THEN RAISE EXCEPTION 'Brand image has expired; upload the image again' USING ERRCODE='23514', CONSTRAINT='ck_brand_asset_retired'; END IF;
                    ELSE
                      INSERT INTO brand_media_assets ("ObjectName","UnreferencedSince") VALUES (object_name,now())
                      ON CONFLICT ("ObjectName") DO UPDATE SET "UnreferencedSince"=now() WHERE brand_media_assets."PurgeStartedAt" IS NULL;
                    END IF;
                  END LOOP;
                  RETURN NULL;
                END $$;
                CREATE TRIGGER premarex_brand_media_references AFTER INSERT OR DELETE OR UPDATE OF "LogoUrl","LogoDarkUrl","FaviconUrl"
                    ON whitelabels FOR EACH ROW EXECUTE FUNCTION premarex_sync_brand_media();
                INSERT INTO brand_media_assets ("ObjectName")
                SELECT DISTINCT key FROM whitelabels w CROSS JOIN LATERAL unnest(ARRAY[
                  premarex_brand_object(w."LogoUrl"),premarex_brand_object(w."LogoDarkUrl"),premarex_brand_object(w."FaviconUrl")]) key
                WHERE key IS NOT NULL ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE verification_documents,whitelabels,brand_media_assets IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                  IF EXISTS (SELECT FROM verification_documents WHERE "StoredSha256" IS NOT NULL)
                    OR EXISTS (SELECT FROM brand_media_assets WHERE "PurgeStartedAt" IS NOT NULL) THEN
                    RAISE EXCEPTION 'Protected media history exists; restore verified private files before downgrading';
                  END IF;
                END $$;
                DROP TRIGGER premarex_brand_media_references ON whitelabels;
                DROP FUNCTION premarex_sync_brand_media();
                DROP FUNCTION premarex_brand_object(text);
                """);
            migrationBuilder.DropTable(
                name: "brand_media_assets");

            migrationBuilder.DropColumn(
                name: "StoredSha256",
                table: "verification_documents");
        }
    }
}
