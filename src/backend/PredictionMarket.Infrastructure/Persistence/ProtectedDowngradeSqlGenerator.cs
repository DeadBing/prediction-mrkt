using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure.Internal;
using Npgsql.EntityFrameworkCore.PostgreSQL.Migrations;

namespace PredictionMarket.Infrastructure.Persistence;

// Keep applied migrations intact. Guard the exact downgrade that would lose evidence, including
// scripts produced by dotnet ef for an installation that predates the latest audit migration.
#pragma warning disable EF1001 // The public PostgreSQL SQL generator requires the provider's singleton options.
internal sealed class ProtectedDowngradeSqlGenerator(MigrationsSqlGeneratorDependencies dependencies, INpgsqlSingletonOptions options)
    : NpgsqlMigrationsSqlGenerator(dependencies, options)
#pragma warning restore EF1001
{
    public override IReadOnlyList<MigrationCommand> Generate(IReadOnlyList<MigrationOperation> operations,
        IModel? model = null, MigrationsSqlGenerationOptions options = MigrationsSqlGenerationOptions.Default)
    {
        string? guard = null;
        if (operations.OfType<DropTableOperation>().Any(op => op.Name == "admin_accounts"))
            guard = """
                LOCK TABLE users, accounts, admin_accounts IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT FROM admin_accounts a JOIN users u ON u."Id"=a."Id" AND u."Role"='Admin'
                        JOIN accounts c ON c."Id"=u."AccountId" WHERE a."PasswordHash" IS DISTINCT FROM c."PasswordHash") THEN
                        RAISE EXCEPTION 'WhiteLabelTenancy cannot be rolled back: administrator and client credentials have diverged';
                    END IF;
                END $$;
                """;
        else if (operations.OfType<DropTableOperation>().Any(op => op.Name == "resolution_corrections"))
            guard = """
                LOCK TABLE market_disputes, resolution_incidents, resolution_corrections, dispute_decisions,
                    resolution_compensation_payments, resolution_correction_payouts, platform_safety_state IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT FROM market_disputes) OR EXISTS (SELECT FROM resolution_incidents)
                        OR EXISTS (SELECT FROM resolution_corrections) OR EXISTS (SELECT FROM dispute_decisions)
                        OR EXISTS (SELECT FROM resolution_compensation_payments) OR EXISTS (SELECT FROM resolution_correction_payouts)
                        OR EXISTS (SELECT FROM platform_safety_state WHERE "IsStopped" OR "StoppedAt" IS NOT NULL OR "RecoveredAt" IS NOT NULL) THEN
                        RAISE EXCEPTION 'Resolution audit or platform safety history exists; this schema cannot be rolled back';
                    END IF;
                END $$;
                """;
        else if (operations.OfType<DropColumnOperation>().Any(op => op.Table == "fills" && op.Name == "ExecutionGroupId"))
            guard = """
                LOCK TABLE fills, orders IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT FROM fills) OR EXISTS (SELECT FROM orders WHERE "SelfTradePrevented") THEN
                        RAISE EXCEPTION 'Trade or self-trade prevention history exists; CompleteSetMintFills cannot be rolled back';
                    END IF;
                END $$;
                """;
        return guard is null ? base.Generate(operations, model, options)
            : base.Generate([new SqlOperation { Sql = guard }, .. operations], model, options);
    }
}
