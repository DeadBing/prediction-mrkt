using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Administration;
using PredictionMarket.Infrastructure.Safety;

namespace PredictionMarket.Infrastructure.Trading;

internal sealed partial class EfAutomaticTradingControlService
{
    public async Task<AutomaticTradingSnapshot> FundAsync(Guid actorId, Guid marketId, AutomaticTradingFundingRequest request,
        CancellationToken cancellationToken = default)
    {
        var ct = cancellationToken;
        if (request.OperationId == Guid.Empty || request.CapitalAtoms is <= 0 or > 9_000_000_000_000_000 ||
            request.MaxLossAtoms < 0 || request.MaxLossAtoms > request.CapitalAtoms || request.CompleteSets is < 0 or > 1_000_000 ||
            string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length is < 5 or > 1000)
            throw new DomainException("automatic_funding_invalid");
        // Reuse the existing approval, wallet, complete-set and settlement identities.
        var approvedRequest = new MarketMakerCapitalRequest(request.OperationId, request.CapitalAtoms, request.MaxLossAtoms,
            request.CompleteSets, 200, 3, 100, 4, request.CapitalAtoms, 1_000_000, request.Reason.Trim());
        var bytes = JsonSerializer.Serialize(approvedRequest);
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, ct);
        await MarketTransactionLock.AcquireAsync(db, marketId, ct);
        await MarketMakingControlReadModel.AcquireExecutionLockAsync(db, ct);
        db.ChangeTracker.Clear();
        if (!await AdminActors.IsActiveSuperAdminAsync(db, actorId, ct)) throw new DomainException("mm_super_admin_required");
        var prior = await db.MarketMakerCapitalProposals.SingleOrDefaultAsync(x => x.Id == request.OperationId, ct);
        if (prior is not null)
        {
            if (prior.MarketId != marketId || prior.ProposedBy != actorId || prior.RequestJson != bytes || prior.ConfirmedAt is null)
                throw new DomainException("automatic_funding_idempotency_conflict");
            var replay = await SnapshotAsync(actorId, ct);
            if (tx is not null) await tx.CommitAsync(ct);
            return replay;
        }
        var market = await MarketTransactionLock.LoadMarketAsync(db, marketId, ct) ?? throw new DomainException("Market was not found.");
        var policy = await AutomaticMarketPolicy.LoadAsync(db, market, ct); var o = policy.Options;
        if (policy.Revision != request.ExpectedRevision) throw new DomainException("automatic_settings_revision_conflict");
        if (!RuntimeEnabled) throw new DomainException("automatic_runtime_disabled");
        if (!await db.Categories.AnyAsync(x => x.Id == policy.CategoryId && x.IsActive, ct))
            throw new DomainException("automatic_category_disabled");
        if (!market.AcceptsOrdersAt(clock.GetUtcNow())) throw new DomainException("automatic_market_not_tradeable");
        var outcomes = await db.Outcomes.Where(x => x.MarketId == marketId).OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToArrayAsync(ct);
        if (outcomes.Length != 2) throw new DomainException("automatic_binary_market_required");
        if (await db.MarketMakerCapitalProposals.AnyAsync(x => x.MarketId == marketId && x.ConfirmedAt == null && x.CancelledAt == null, ct))
            throw new DomainException("automatic_pending_capital_proposal");
        var capital = await db.MarketMakerCapitals.SingleOrDefaultAsync(x => x.MarketId == marketId, ct);
        if (capital?.ReturnedAt is not null || capital is { PnlBasisVersion: < 1 } || request.CapitalAtoms < (capital?.FundedAtoms ?? 0))
            throw new DomainException("automatic_funding_invalid");
        if (await db.Orders.AnyAsync(x => x.MarketId == marketId && x.Source == OrderSource.MarketMaker &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled), ct))
            throw new DomainException("mm_capital_reservations_remain");
        await ValidateAllocationAsync(marketId, market.EventId, policy, request.CapitalAtoms, request.MaxLossAtoms, ct);
        var collateral = db.Database.IsNpgsql()
            ? await db.MarketCollaterals.FromSqlInterpolated($"SELECT * FROM market_collateral WHERE \"MarketId\" = {marketId} FOR UPDATE").SingleAsync(ct)
            : await db.MarketCollaterals.SingleAsync(x => x.MarketId == marketId, ct);
        var treasuryId = await db.WalletAccounts.Where(x => x.Kind == WalletAccountKind.Treasury).Select(x => x.Id).SingleAsync(ct);
        var walletIds = new[] { treasuryId, collateral.AccountId }.Concat(capital is null ? [] : new[] { capital.AccountId }).Distinct().Order().ToArray();
        var wallets = new Dictionary<Guid, WalletAccount>();
        foreach (var id in walletIds)
            wallets[id] = db.Database.IsNpgsql()
                ? await db.WalletAccounts.FromSqlInterpolated($"SELECT * FROM wallet_accounts WHERE \"Id\" = {id} FOR UPDATE").SingleAsync(ct)
                : await db.WalletAccounts.SingleAsync(x => x.Id == id, ct);
        if (!AdminActors.IsActiveSuperAdmin(await AdminActors.LockAsync(db, actorId, ct))) throw new DomainException("mm_super_admin_required");
        var now = clock.GetUtcNow();
        if (!market.AcceptsOrdersAt(now)) throw new DomainException("automatic_market_not_tradeable");
        var config = await db.MarketMakerConfigs.SingleOrDefaultAsync(x => x.MarketId == marketId, ct);
        if (o.TradingMode == "ClassicMm" && config?.Enabled == true)
            throw new DomainException("mm_capital_reservations_remain");
        if (config?.KillSwitch == true) throw new DomainException("mm_risk_engine_not_ready");
        var wallet = capital is null ? WalletAccount.CreateSystem(WalletAccountKind.MarketMakerRisk, $"Smart MM {marketId}", now) : wallets[capital.AccountId];
        if (wallet.Kind != WalletAccountKind.MarketMakerRisk || wallet.ReservedAtoms != 0) throw new DomainException("mm_capital_account_mismatch");
        var isNew = capital is null;
        capital ??= MarketMakerCapital.Create(marketId, wallet.Id);
        var currentRisk = isNew ? 0 : (await EfMarketMakerRisk.ReadAsync(db, capital, wallet.AvailableAtoms, ct)).WorstLossAtoms;
        if (currentRisk > request.MaxLossAtoms) throw new DomainException("automatic_capital_limit");
        var delta = checked(request.CapitalAtoms - capital.FundedAtoms);
        var mintAtoms = checked(request.CompleteSets * MarketConstants.PayoutAtoms);
        if (wallets[treasuryId].AvailableAtoms < delta || checked(wallet.AvailableAtoms + delta) < mintAtoms)
            throw new DomainException("mm_capital_insufficient_funds");
        var collateralWallet = wallets[collateral.AccountId];
        var outcomeIds = outcomes.Select(x => x.Id).ToArray();
        await CheckCompleteSetBackingAsync(collateral, collateralWallet, outcomeIds, ct);
        now = clock.GetUtcNow();
        if (!market.AcceptsOrdersAt(now)) throw new DomainException("automatic_market_not_tradeable");
        if (isNew) { db.WalletAccounts.Add(wallet); db.MarketMakerCapitals.Add(capital); }
        Transfer(wallets[treasuryId], wallet, delta, LedgerJournalType.Adjustment, $"automatic:fund:v1:{request.OperationId}", now);
        if (mintAtoms > 0)
        {
            Transfer(wallet, collateralWallet, mintAtoms, LedgerJournalType.Split, $"automatic:split:v1:{request.OperationId}", now, LedgerBucket.Collateral);
            collateral.Split(request.CompleteSets);
            for (var i = 0; i < outcomeIds.Length; i++)
            {
                var id = outcomeIds[i];
                var p = await db.Positions.SingleOrDefaultAsync(x => x.AccountId == wallet.Id && x.OutcomeId == id, ct);
                if (p is null) { p = Position.Create(wallet.Id, id); db.Positions.Add(p); }
                if (p.ReservedQuantity != 0) throw new DomainException("mm_capital_reservations_remain");
                p.Acquire(request.CompleteSets, checked(request.CompleteSets * (i == 0 ? o.InitialYesPriceAtoms : 10000 - o.InitialYesPriceAtoms)));
                db.PositionMovements.Add(PositionMovement.Create(id, null, wallet.Id, PositionMovementType.Mint,
                    request.CompleteSets, $"automatic:split:v1:{request.OperationId}", now));
            }
        }
        if (config is null) { config = MarketMakerConfig.Create(marketId, wallet.Id, now); db.MarketMakerConfigs.Add(config); }
        config.Update(false, config.SpreadAtoms, config.Levels, config.LevelSpacingAtoms, config.QuoteSize,
            config.MaxCashBudgetAtoms, config.MaxInventoryPerOutcome, now);
        if (config.SystemAccountId != wallet.Id) config.BindRiskAccount(wallet.Id, now);
        var proposal = MarketMakerCapitalProposal.Create(request.OperationId, marketId, actorId, capital.Revision, bytes, now);
        proposal.Confirm(actorId, now); db.MarketMakerCapitalProposals.Add(proposal);
        capital.Approve(proposal.Id, request.CapitalAtoms, request.MaxLossAtoms, currentRisk);
        if (!await db.AutomaticMarketStates.AnyAsync(x => x.MarketId == marketId, ct))
        {
            var state = AutomaticMarketState.Create(marketId, outcomeIds[0], outcomeIds[1], o.LmsrB, o.InitialYesPriceAtoms, now);
            state.SetStatus(o.TradingMode == "Automatic" && o.AutomaticEnabled && o.AutoMmActivation ? "Active" : "Disabled", null, now);
            db.AutomaticMarketStates.Add(state);
        }
        db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.automatic-trading-funded", JsonSerializer.Serialize(new
        { actorId, marketId, request.OperationId, request.CapitalAtoms, request.MaxLossAtoms, request.CompleteSets, reason = request.Reason.Trim(), timestamp = now }), now));
        await db.SaveChangesAsync(ct);
        var result = await SnapshotAsync(actorId, ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return result;
    }

    private async Task CheckCompleteSetBackingAsync(MarketCollateral collateral, WalletAccount collateralWallet,
        Guid[] outcomeIds, CancellationToken ct)
    {
        if (collateralWallet.Kind != WalletAccountKind.MarketCollateral || collateralWallet.AvailableAtoms != collateral.LockedAtoms || collateralWallet.ReservedAtoms != 0 ||
            collateral.LockedAtoms != checked(collateral.OutstandingSets * MarketConstants.PayoutAtoms))
            throw new DomainException("Market collateral projection is inconsistent.");
        var supplies = await db.Positions.Where(x => outcomeIds.Contains(x.OutcomeId)).GroupBy(x => x.OutcomeId)
            .Select(x => new { Id = x.Key, Quantity = x.Sum(p => p.Quantity) }).ToDictionaryAsync(x => x.Id, x => x.Quantity, ct);
        if (outcomeIds.Any(x => supplies.GetValueOrDefault(x) != collateral.OutstandingSets))
            throw new DomainException("Market collateral projection is inconsistent.");
    }

    private async Task ValidateAllocationAsync(Guid marketId, Guid eventId, AutomaticResolvedPolicy policy,
        long capitalAtoms, long maxLossAtoms, CancellationToken ct)
    {
        var funding = await (from c in db.MarketMakerCapitals join m in db.Markets on c.MarketId equals m.Id
                             join e in db.Events on m.EventId equals e.Id
                             select new { c.MarketId, e.CategoryId, m.EventId, c.FundedAtoms, c.ReturnedAt, c.ReservedRiskAtoms, c.FinalLossAtoms }).ToArrayAsync(ct);
        var other = funding.Where(x => x.MarketId != marketId).ToArray();
        var globalCapital = other.Sum(x => x.ReturnedAt is null ? x.FundedAtoms : x.FinalLossAtoms);
        var categoryCapital = other.Where(x => x.CategoryId == policy.CategoryId).Sum(x => x.ReturnedAt is null ? x.FundedAtoms : x.FinalLossAtoms);
        var globalRisk = other.Sum(x => checked(x.ReservedRiskAtoms + x.FinalLossAtoms));
        var categoryRisk = other.Where(x => x.CategoryId == policy.CategoryId).Sum(x => checked(x.ReservedRiskAtoms + x.FinalLossAtoms));
        var eventRisk = other.Where(x => x.EventId == eventId).Sum(x => checked(x.ReservedRiskAtoms + x.FinalLossAtoms));
        if (capitalAtoms > policy.Options.CapitalAtoms || checked(globalCapital + capitalAtoms) > policy.GlobalOptions.CapitalAtoms ||
            checked(categoryCapital + capitalAtoms) > policy.CategoryOptions.CapitalAtoms ||
            checked(globalRisk + maxLossAtoms) > policy.GlobalOptions.GlobalRiskLimitAtoms ||
            checked(categoryRisk + maxLossAtoms) > policy.CategoryOptions.CategoryRiskLimitAtoms ||
            checked(eventRisk + maxLossAtoms) > policy.Options.EventRiskLimitAtoms)
            throw new DomainException("automatic_capital_limit");
    }

    private void Transfer(WalletAccount from, WalletAccount to, long atoms, LedgerJournalType type, string key,
        DateTimeOffset now, LedgerBucket target = LedgerBucket.Available)
    {
        if (atoms == 0) return;
        from.Debit(atoms, now); to.Credit(atoms, now);
        var journal = LedgerJournal.Create(type, key, key, now).Add(from.Id, LedgerBucket.Available, -atoms).Add(to.Id, target, atoms);
        journal.EnsureBalanced(); db.LedgerJournals.Add(journal);
    }
}
