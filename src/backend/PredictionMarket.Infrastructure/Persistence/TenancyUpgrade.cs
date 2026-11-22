using Microsoft.EntityFrameworkCore;

namespace PredictionMarket.Infrastructure.Persistence;

public static class TenancyUpgrade
{
    // This preflight also handles installations that have not yet applied the immutable tenancy migration.
    public static async Task MigrateAsync(PredictionMarketDbContext db, CancellationToken ct = default)
    {
        if (db.Database.IsNpgsql() && await db.Database.CanConnectAsync(ct))
            await db.Database.ExecuteSqlRawAsync("""
                DO $preflight$
                BEGIN
                  IF to_regclass('whitelabels') IS NULL OR to_regclass('admin_accounts') IS NOT NULL THEN RETURN; END IF;
                  IF EXISTS (SELECT FROM whitelabels WHERE "Slug"='premarex')
                    AND EXISTS (SELECT FROM whitelabels WHERE "Slug"='premarex-platform') THEN
                    CREATE OR REPLACE FUNCTION premarex_pick_platform_slug() RETURNS trigger LANGUAGE plpgsql AS $fn$
                    DECLARE suffix integer := 1;
                    BEGIN
                      IF NEW."Id"='6f1b8c9e-0000-4000-8000-000000000001' AND EXISTS (SELECT FROM whitelabels WHERE "Slug"=NEW."Slug") THEN
                        LOOP
                          suffix := suffix+1;
                          NEW."Slug":='premarex-platform-'||suffix;
                          EXIT WHEN NOT EXISTS (SELECT FROM whitelabels WHERE "Slug"=NEW."Slug");
                        END LOOP;
                      END IF;
                      RETURN NEW;
                    END $fn$;
                    CREATE OR REPLACE TRIGGER premarex_pick_platform_slug BEFORE INSERT ON whitelabels
                    FOR EACH ROW EXECUTE FUNCTION premarex_pick_platform_slug();
                  END IF;
                END $preflight$;
                """, ct);
        await db.Database.MigrateAsync(ct);
    }
}
