using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EconomicReleaseResolvedEvidenceInvariant : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The old schema allowed a Resolved release to omit its own copy of the evidence even though each of its
            // three linked market resolutions already stored that immutable JSON. Take the strongest old-worker
            // boundary first: EXCLUSIVE conflicts with SELECT ... FOR UPDATE's ROW SHARE table lock, so an in-flight
            // old resolution can finish before this transaction locks its downstream link and resolution tables.
            // This ordering avoids a rolling-deploy deadlock while the copy and validation run.
            migrationBuilder.Sql(
                """
                LOCK TABLE economic_releases IN EXCLUSIVE MODE;
                LOCK TABLE economic_release_markets IN SHARE ROW EXCLUSIVE MODE;
                LOCK TABLE market_resolutions IN SHARE ROW EXCLUSIVE MODE;

                WITH linked_evidence AS (
                    SELECT erm."ReleaseId",
                           (MIN(mr."EvidenceJson"::text))::jsonb AS "EvidenceJson"
                    FROM economic_release_markets AS erm
                    INNER JOIN market_resolutions AS mr ON mr."Id" = erm."ResolutionId"
                    GROUP BY erm."ReleaseId"
                    HAVING COUNT(*) = 3
                       AND COUNT(DISTINCT mr."EvidenceJson"::text) = 1
                )
                UPDATE economic_releases AS release
                SET "EvidenceJson" = linked."EvidenceJson"
                FROM linked_evidence AS linked
                WHERE release."Id" = linked."ReleaseId"
                  AND release."Status" = 'Resolved'
                  AND release."EvidenceJson" IS NULL;

                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1
                        FROM economic_releases
                        WHERE "Status" = 'Resolved'
                          AND ("EvidenceJson" IS NULL OR "ActualObservedAt" IS NULL)
                    ) THEN
                        RAISE EXCEPTION 'Cannot enforce resolved economic-release evidence: a resolved row lacks three identical linked resolution records or its actual-observation timestamp.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_economic_releases_resolved",
                table: "economic_releases");

            migrationBuilder.AddCheckConstraint(
                name: "ck_economic_releases_resolved",
                table: "economic_releases",
                sql: "(\"Status\" <> 'Resolved') OR (\"Result\" IS NOT NULL AND \"ActualValueNum\" IS NOT NULL AND \"EpsilonUsed\" IS NOT NULL AND \"ActualObservedAt\" IS NOT NULL AND \"EvidenceJson\" IS NOT NULL AND \"ResolvedAt\" IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // This rollback only restores the former, weaker check. Evidence copied during Up remains immutable and
            // no column or economic history is removed, so old binaries remain compatible in either direction.
            migrationBuilder.DropCheckConstraint(
                name: "ck_economic_releases_resolved",
                table: "economic_releases");

            migrationBuilder.AddCheckConstraint(
                name: "ck_economic_releases_resolved",
                table: "economic_releases",
                sql: "(\"Status\" <> 'Resolved') OR (\"Result\" IS NOT NULL AND \"ActualValueNum\" IS NOT NULL AND \"EpsilonUsed\" IS NOT NULL AND \"ResolvedAt\" IS NOT NULL)");
        }
    }
}
