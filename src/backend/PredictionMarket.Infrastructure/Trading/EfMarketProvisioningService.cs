using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Safety;

namespace PredictionMarket.Infrastructure.Trading;

internal sealed class EfMarketProvisioningService(
    PredictionMarketDbContext db,
    IConfiguration configuration,
    TimeProvider clock) : IMarketProvisioningService
{
    public Task<MarketPublicationResult> ScheduleAsync(Guid marketId, CancellationToken cancellationToken = default) =>
        PublishAsync(marketId, PublicationAction.Schedule, cancellationToken);

    public Task<MarketPublicationResult> OpenAsync(Guid marketId, CancellationToken cancellationToken = default) =>
        PublishAsync(marketId, PublicationAction.Open, cancellationToken);

    private async Task<MarketPublicationResult> PublishAsync(
        Guid marketId,
        PublicationAction action,
        CancellationToken cancellationToken)
    {
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, cancellationToken);
        await AcquireMarketAdvisoryLockAsync(marketId, cancellationToken);
        var market = await LockMarketAsync(marketId, cancellationToken)
            ?? throw new DomainException("Market was not found.");

        var alreadyApplied = action == PublicationAction.Schedule
            ? market.Status != MarketStatus.Draft
            : market.Status is not (MarketStatus.Draft or MarketStatus.Scheduled);
        if (market.Status is MarketStatus.Settled or MarketStatus.Cancelled)
        {
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return new MarketPublicationResult(market.Id, market.Status, true, Guid.Empty, 0, 0);
        }

        var provisioning = await EnsureProvisionedAsync(market, cancellationToken);
        if (!alreadyApplied)
        {
            var now = clock.GetUtcNow();
            if (action == PublicationAction.Schedule) market.Schedule(now); else market.Open(now);
            db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.lifecycle-changed", market.Id,
                RealtimePayloadJson.Serialize(new
                {
                    MarketId = market.Id,
                    Status = market.Status.ToString(),
                    Action = action.ToString().ToLowerInvariant(),
                    provisioning.SystemAccountId,
                    provisioning.CompleteSets,
                    provisioning.CollateralAtoms
                }), now));
        }

        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return new MarketPublicationResult(market.Id, market.Status, alreadyApplied, provisioning.SystemAccountId,
            provisioning.CompleteSets, provisioning.CollateralAtoms);
    }

    private async Task<ProvisioningState> EnsureProvisionedAsync(Market market, CancellationToken cancellationToken)
    {
        if (market.Outcomes.Count is < MarketConstants.MinOutcomes or > MarketConstants.MaxOutcomes)
            throw new DomainException("A market must define all outcomes before provisioning.");

        var outcomeIds = market.Outcomes.Select(x => x.Id).ToArray();
        var config = await db.MarketMakerConfigs.SingleOrDefaultAsync(x => x.MarketId == market.Id, cancellationToken);
        var state = await db.MarketMakerStates.SingleOrDefaultAsync(x => x.MarketId == market.Id, cancellationToken);
        var collateral = await LockCollateralAsync(market.Id, cancellationToken);
        var positions = await db.Positions.Where(x => outcomeIds.Contains(x.OutcomeId)).ToListAsync(cancellationToken);

        if (collateral is not null)
        {
            if (config is null) throw new DomainException("Provisioned market is missing its system market-maker configuration.");
            var marketMaker = await LockWalletAsync(config.SystemAccountId, cancellationToken)
                ?? throw new DomainException("Configured system market-maker account was not found.");
            if (marketMaker.Kind is not (WalletAccountKind.SystemMarketMaker or WalletAccountKind.MarketMakerRisk))
                throw new DomainException("Configured liquidity account is not a system market maker.");
            var existingCollateralWallet = await LockWalletAsync(collateral.AccountId, cancellationToken)
                ?? throw new DomainException("Market collateral wallet was not found.");
            ValidateExistingProvisioning(market, collateral, existingCollateralWallet, positions);
            if (state is null) db.MarketMakerStates.Add(MarketMakerState.Create(market.Id, clock.GetUtcNow()));
            return new ProvisioningState(config.SystemAccountId, collateral.OutstandingSets, collateral.LockedAtoms);
        }

        if (positions.Any(x => x.Quantity != 0 || x.ReservedQuantity != 0) ||
            await db.LedgerJournals.AnyAsync(x => x.IdempotencyKey == SplitKey(market.Id), cancellationToken))
            throw new DomainException("Partial market provisioning exists without collateral; manual reconciliation is required.");

        var marketMakerAccount = config is null
            ? await LockFirstMarketMakerAsync(cancellationToken)
            : await LockWalletAsync(config.SystemAccountId, cancellationToken);
        if (marketMakerAccount is null || marketMakerAccount.Kind != WalletAccountKind.SystemMarketMaker)
            throw new DomainException("A funded system market-maker account is required before publishing a market.");

        var completeSets = configuration.GetValue("MarketProvisioning:CompleteSets", 50L);
        if (completeSets is < 30 or > 10_000)
            throw new InvalidOperationException("MarketProvisioning:CompleteSets must be between 30 and 10,000.");
        var collateralAtoms = checked(completeSets * MarketConstants.PayoutAtoms);
        if (marketMakerAccount.AvailableAtoms < collateralAtoms)
            throw new DomainException("System collateral account has insufficient VUSD to collateralize the market.");

        var now = clock.GetUtcNow();
        var collateralWallet = WalletAccount.CreateSystem(WalletAccountKind.MarketCollateral, $"Collateral {market.Id}", now);
        collateral = MarketCollateral.Create(market.Id, collateralWallet.Id);
        marketMakerAccount.Debit(collateralAtoms, now);
        collateralWallet.Credit(collateralAtoms, now);
        collateral.Split(completeSets);
        db.WalletAccounts.Add(collateralWallet);
        db.MarketCollaterals.Add(collateral);

        var journal = LedgerJournal.Create(LedgerJournalType.Split, $"admin:split:{market.Id}", SplitKey(market.Id), now)
            .Add(marketMakerAccount.Id, LedgerBucket.Available, -collateralAtoms)
            .Add(collateralWallet.Id, LedgerBucket.Collateral, collateralAtoms);
        journal.EnsureBalanced();
        db.LedgerJournals.Add(journal);
        foreach (var outcome in market.Outcomes.OrderBy(x => x.SortOrder))
        {
            var position = Position.Create(marketMakerAccount.Id, outcome.Id);
            position.Mint(completeSets);
            db.Positions.Add(position);
            db.PositionMovements.Add(PositionMovement.Create(outcome.Id, null, marketMakerAccount.Id,
                PositionMovementType.Mint, completeSets, SplitKey(market.Id), now));
        }

        if (config is null) db.MarketMakerConfigs.Add(MarketMakerConfig.Create(market.Id, marketMakerAccount.Id, now));
        if (state is null) db.MarketMakerStates.Add(MarketMakerState.Create(market.Id, now));
        return new ProvisioningState(marketMakerAccount.Id, completeSets, collateralAtoms);
    }

    private static void ValidateExistingProvisioning(
        Market market,
        MarketCollateral collateral,
        WalletAccount collateralWallet,
        IReadOnlyCollection<Position> positions)
    {
        if (collateral.OutstandingSets < 0 ||
            collateral.LockedAtoms != checked(collateral.OutstandingSets * MarketConstants.PayoutAtoms) ||
            collateralWallet.Kind != WalletAccountKind.MarketCollateral ||
            collateralWallet.AvailableAtoms != collateral.LockedAtoms ||
            collateralWallet.ReservedAtoms != 0)
            throw new DomainException("Market collateral projection is inconsistent.");
        if (collateral.OutstandingSets == 0 &&
            positions.Any(x => x.Quantity != 0 || x.ReservedQuantity != 0))
            throw new DomainException("A zero-inventory market cannot retain outcome supply or reservations.");
        foreach (var outcome in market.Outcomes)
        {
            var supply = positions.Where(x => x.OutcomeId == outcome.Id).Sum(x => checked(x.Quantity));
            if (supply != collateral.OutstandingSets)
                throw new DomainException($"Outcome {outcome.Id} supply is not fully backed by complete-set collateral.");
        }
    }

    private async Task<Market?> LockMarketAsync(Guid marketId, CancellationToken cancellationToken)
    {
        Market? market;
        if (db.Database.IsNpgsql())
        {
            market = await db.Markets.FromSqlInterpolated($"SELECT * FROM markets WHERE \"Id\" = {marketId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken);
            if (market is not null) await db.Entry(market).Collection(x => x.Outcomes).LoadAsync(cancellationToken);
        }
        else
        {
            market = await db.Markets.Include(x => x.Outcomes).SingleOrDefaultAsync(x => x.Id == marketId, cancellationToken);
        }
        return market;
    }

    private Task<MarketCollateral?> LockCollateralAsync(Guid marketId, CancellationToken cancellationToken) =>
        db.Database.IsNpgsql()
            ? db.MarketCollaterals.FromSqlInterpolated(
                    $"SELECT * FROM market_collateral WHERE \"MarketId\" = {marketId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken)
            : db.MarketCollaterals.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);

    private Task<WalletAccount?> LockWalletAsync(Guid accountId, CancellationToken cancellationToken) =>
        db.Database.IsNpgsql()
            ? db.WalletAccounts.FromSqlInterpolated(
                    $"SELECT * FROM wallet_accounts WHERE \"Id\" = {accountId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken)
            : db.WalletAccounts.SingleOrDefaultAsync(x => x.Id == accountId, cancellationToken);

    private async Task<WalletAccount?> LockFirstMarketMakerAsync(CancellationToken cancellationToken)
    {
        if (db.Database.IsNpgsql())
            return (await db.WalletAccounts.FromSqlRaw(
                    "SELECT * FROM wallet_accounts WHERE \"Kind\" = 'SystemMarketMaker' ORDER BY \"CreatedAt\", \"Id\" LIMIT 1 FOR UPDATE")
                .ToListAsync(cancellationToken)).SingleOrDefault();
        return await db.WalletAccounts.Where(x => x.Kind == WalletAccountKind.SystemMarketMaker)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).FirstOrDefaultAsync(cancellationToken);
    }

    private async Task AcquireMarketAdvisoryLockAsync(Guid marketId, CancellationToken cancellationToken)
    {
        if (!db.Database.IsNpgsql()) return;
        var transaction = db.Database.CurrentTransaction?.GetDbTransaction() as NpgsqlTransaction
            ?? throw new InvalidOperationException("A PostgreSQL transaction is required before taking a market lock.");
        await using var command = ((NpgsqlConnection)db.Database.GetDbConnection()).CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT pg_advisory_xact_lock(hashtextextended(@market_id, 0))";
        command.Parameters.AddWithValue("market_id", marketId.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string SplitKey(Guid marketId) => $"admin:split:{marketId}";
    private sealed record ProvisioningState(Guid SystemAccountId, long CompleteSets, long CollateralAtoms);
    private enum PublicationAction { Schedule, Open }
}
