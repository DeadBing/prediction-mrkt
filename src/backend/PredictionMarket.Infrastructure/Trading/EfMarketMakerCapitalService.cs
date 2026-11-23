using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Administration;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Safety;

namespace PredictionMarket.Infrastructure.Trading;

internal sealed class EfMarketMakerCapitalService(PredictionMarketDbContext db, IOrderCommandService orders,
    IConfiguration configuration, TimeProvider clock) : IMarketMakerCapitalService
{
    public async Task<MarketMakerCapitalSnapshot> GetAsync(Guid marketId, CancellationToken cancellationToken = default)
    {
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken) : null;
        var capital = await db.MarketMakerCapitals.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
        MarketMakerCapitalView? view = null;
        if (capital is not null)
        {
            var wallet = await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.Id == capital.AccountId, cancellationToken);
            var risk = await EfMarketMakerRisk.ReadAsync(db, capital, checked(wallet.AvailableAtoms + wallet.ReservedAtoms), cancellationToken);
            var evidence = await MarketMakerQuoteSafety.ReadWithEvidenceAsync(db, marketId, cancellationToken);
            view = new(capital.AccountId, capital.FundedAtoms, capital.MaxLossAtoms, capital.ReservedRiskAtoms, capital.Revision,
                capital.ApprovedProposalId, wallet.AvailableAtoms, wallet.ReservedAtoms, capital.ReturnedAtoms, capital.FinalLossAtoms, capital.ReturnedAt, risk,
                evidence.FairValue, evidence.Valuation is null ? null : EfMarketMakerValuationService.View(evidence.Valuation));
        }
        var pending = await db.MarketMakerCapitalProposals.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == marketId &&
            x.ConfirmedAt == null && x.CancelledAt == null, cancellationToken);
        var used = await UsedRiskAsync(cancellationToken);
        var runtime = MarketMakerRuntimeOptions.Read(configuration);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return new(view, pending is null ? null : View(pending), runtime.MaxPilotLossAtoms, used, runtime.Enabled);
    }

    public async Task<MarketMakerCapitalProposalView> ProposeAsync(Guid marketId, Guid adminId, MarketMakerCapitalRequest request,
        CancellationToken cancellationToken = default)
    {
        Validate(request);
        request = request with { Reason = request.Reason.Trim() };
        var json = JsonSerializer.Serialize(request);
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await PlatformSafetyGate.AcquireSharedAsync(db, cancellationToken);
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        db.ChangeTracker.Clear();
        await EnsureAdminsAsync([adminId], cancellationToken);
        var existing = await db.MarketMakerCapitalProposals.SingleOrDefaultAsync(x => x.Id == request.Id, cancellationToken);
        if (existing is not null)
        {
            if (existing.MarketId != marketId || existing.ProposedBy != adminId || existing.RequestJson != json)
                throw new DomainException("mm_capital_proposal_conflict");
            return View(existing);
        }
        var market = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
            ?? throw new DomainException("Market was not found.");
        if (market.Status is MarketStatus.Settled or MarketStatus.Cancelled) throw new DomainException("mm_capital_market_closed");
        var capital = await db.MarketMakerCapitals.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
        if (capital?.ReturnedAt is not null || request.CapitalAtoms < (capital?.FundedAtoms ?? 0))
            throw new DomainException("mm_capital_cannot_withdraw");
        var now = clock.GetUtcNow();
        if (request.AutomaticModel is not null || request.ValuationId is not null)
            await EfMarketMakerValuationService.ValidateApprovalAsync(db, marketId, request, now, cancellationToken);
        if (request.FairValue is not null)
            MarketMakerQuoteSafety.ValidateFairValue(market,
                await db.Outcomes.Where(x => x.MarketId == marketId).Select(x => x.Id).ToArrayAsync(cancellationToken), request.FairValue, now);
        var pending = await db.MarketMakerCapitalProposals.SingleOrDefaultAsync(x => x.MarketId == marketId &&
            x.ConfirmedAt == null && x.CancelledAt == null, cancellationToken);
        if (request.ReplacesProposalId is { } replacesId)
        {
            // Re-read under the existing market lock: a concurrent confirmation must never turn
            // an evidence refresh into a second request to mint the same additional complete sets.
            if (pending?.Id != replacesId || pending.ExpectedRevision != (capital?.Revision ?? 0))
                throw new DomainException("mm_capital_proposal_stale");
            var previous = View(pending).Request;
            var comparable = request with { Id = previous.Id, FairValue = previous.FairValue,
                ValuationId = previous.ValuationId, ReplacesProposalId = previous.ReplacesProposalId };
            if (previous.AutomaticModel is null || comparable != previous)
                throw new DomainException("mm_capital_invalid_proposal");
        }
        pending?.Cancel(now);
        await db.SaveChangesAsync(cancellationToken);
        var proposal = MarketMakerCapitalProposal.Create(request.Id, marketId, adminId, capital?.Revision ?? 0, json, now);
        db.MarketMakerCapitalProposals.Add(proposal);
        Audit("proposed", proposal.Id, marketId, adminId, request.Reason, proposal.ExpectedRevision.ToString(), "pending",
            new { request, proposal.ExpectedRevision, replacesProposalId = pending?.Id }, now);
        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return View(proposal);
    }

    public async Task<MarketMakerCapitalProposalView> ConfirmAsync(Guid marketId, Guid proposalId, Guid adminId,
        CancellationToken cancellationToken = default)
    {
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, cancellationToken);
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        db.ChangeTracker.Clear();
        var proposal = await db.MarketMakerCapitalProposals.SingleOrDefaultAsync(x => x.Id == proposalId && x.MarketId == marketId, cancellationToken)
            ?? throw new DomainException("mm_capital_proposal_not_found");
        if (proposal.ConfirmedAt.HasValue)
        {
            await EnsureAdminsAsync([adminId], cancellationToken);
            if (proposal.ConfirmedBy != adminId) throw new DomainException("mm_capital_proposal_conflict");
            return View(proposal);
        }
        if (proposal.CancelledAt.HasValue) throw new DomainException("mm_capital_proposal_stale");
        var runtime = MarketMakerRuntimeOptions.Read(configuration);
        if (!runtime.Enabled || runtime.MaxPilotLossAtoms <= 0) throw new DomainException("mm_capital_pilot_disabled");
        var request = View(proposal).Request;
        Validate(request);
        var market = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
            ?? throw new DomainException("Market was not found.");
        var config = await db.MarketMakerConfigs.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken)
            ?? throw new DomainException("mm_capital_provisioning_required");
        var capital = await db.MarketMakerCapitals.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
        if ((capital?.Revision ?? 0) != proposal.ExpectedRevision || capital?.ReturnedAt is not null)
            throw new DomainException("mm_capital_proposal_stale");
        await MarketMakingControlReadModel.AcquireExecutionLockAsync(db, cancellationToken);
        var central = await db.SystemTradingSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1, cancellationToken);
        if (central?.RiskProfileId is { } profileId)
        {
            var profile = await db.RiskProfiles.AsNoTracking().SingleAsync(x => x.Id == profileId, cancellationToken);
            var outstanding = await db.MarketMakerCapitals.Where(x => x.ReturnedAt == null)
                .SumAsync(x => (long?)(x.FundedAtoms - x.ReturnedAtoms), cancellationToken) ?? 0;
            if (checked(outstanding - (capital?.FundedAtoms ?? 0) + request.CapitalAtoms) > profile.CapitalAtoms)
                throw new DomainException("mm_capital_limit_exceeded");
            var categoryId = await db.Events.Where(x => x.Id == market.EventId).Select(x => x.CategoryId).SingleAsync(cancellationToken);
            var categoryProfile = await (from category in db.MarketMakingCategorySettings.AsNoTracking()
                                         join riskProfile in db.RiskProfiles on category.RiskProfileId equals riskProfile.Id
                                         where category.CategoryId == categoryId select riskProfile).SingleOrDefaultAsync(cancellationToken);
            var categoryLimit = MarketMakingControlReadModel.Effective(MarketMakingControlReadModel.Limits(profile),
                MarketMakingControlReadModel.Overrides(categoryProfile)).CapitalAtoms;
            var categoryOutstanding = await (from allocated in db.MarketMakerCapitals.AsNoTracking()
                                             join allocatedMarket in db.Markets on allocated.MarketId equals allocatedMarket.Id
                                             join occurrence in db.Events on allocatedMarket.EventId equals occurrence.Id
                                             where allocated.ReturnedAt == null && occurrence.CategoryId == categoryId
                                             select (long?)(allocated.FundedAtoms - allocated.ReturnedAtoms)).SumAsync(cancellationToken) ?? 0;
            if (checked(categoryOutstanding - (capital?.FundedAtoms ?? 0) + request.CapitalAtoms) > categoryLimit)
                throw new DomainException("mm_category_capital_limit_exceeded");
        }
        var collateral = db.Database.IsNpgsql()
            ? await db.MarketCollaterals.FromSqlInterpolated($"SELECT * FROM market_collateral WHERE \"MarketId\" = {marketId} FOR UPDATE").SingleAsync(cancellationToken)
            : await db.MarketCollaterals.SingleAsync(x => x.MarketId == marketId, cancellationToken);
        var treasuryId = await db.WalletAccounts.Where(x => x.Kind == WalletAccountKind.Treasury).Select(x => x.Id).SingleAsync(cancellationToken);
        var walletIds = new[] { treasuryId, collateral.AccountId, config.SystemAccountId, capital?.AccountId ?? config.SystemAccountId };
        var wallets = await LockWalletsAsync(walletIds, cancellationToken);
        await EnsureAdminsAsync([proposal.ProposedBy, adminId], cancellationToken);
        if (!market.AcceptsOrdersAt(clock.GetUtcNow())) throw new DomainException("mm_capital_market_closed");

        // Prelock every wallet before cancellation, which joins this transaction and keeps lock ordering.
        var activeOrders = await db.Orders.AsNoTracking().Where(x => x.MarketId == marketId && x.Source == OrderSource.MarketMaker &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)).Select(x => new { x.Id, x.AccountId }).ToArrayAsync(cancellationToken);
        if (activeOrders.Any(x => !wallets.ContainsKey(x.AccountId))) throw new DomainException("mm_capital_account_mismatch");
        foreach (var order in activeOrders) await orders.CancelAsync(order.AccountId, order.Id, cancellationToken);
        // Order cancellation clears EF tracking. Locks remain owned by this transaction, but none
        // of the earlier entity instances may be used for balances or saved mutations afterwards.
        if (activeOrders.Length > 0)
        {
            db.ChangeTracker.Clear();
            market = (await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken))!;
            proposal = await db.MarketMakerCapitalProposals.SingleAsync(x => x.Id == proposalId, cancellationToken);
            config = await db.MarketMakerConfigs.SingleAsync(x => x.MarketId == marketId, cancellationToken);
            capital = await db.MarketMakerCapitals.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
            collateral = await db.MarketCollaterals.SingleAsync(x => x.MarketId == marketId, cancellationToken);
            wallets = await LockWalletsAsync(walletIds, cancellationToken);
        }
        var now = clock.GetUtcNow();
        var newWallet = capital is null ? WalletAccount.CreateSystem(WalletAccountKind.MarketMakerRisk, $"MM risk {marketId}", now) : null;
        var wallet = newWallet ?? wallets[capital!.AccountId];
        if (newWallet is not null)
        {
            if (wallets[config.SystemAccountId].Kind != WalletAccountKind.SystemMarketMaker)
                throw new DomainException("mm_capital_account_mismatch");
            db.WalletAccounts.Add(newWallet);
            capital = MarketMakerCapital.Create(marketId, wallet.Id);
        }
        else if (wallet.Kind != WalletAccountKind.MarketMakerRisk || config.SystemAccountId != wallet.Id)
            throw new DomainException("mm_capital_account_mismatch");
        if (wallet.ReservedAtoms != 0) throw new DomainException("mm_capital_reservations_remain");
        var previousFunded = capital!.FundedAtoms;
        if (request.CapitalAtoms < previousFunded) throw new DomainException("mm_capital_cannot_withdraw");
        var currentRisk = newWallet is null
            ? (await EfMarketMakerRisk.ReadAsync(db, capital, wallet.AvailableAtoms, cancellationToken)).WorstLossAtoms : 0;
        var reserved = Math.Max(request.MaxLossAtoms, currentRisk);
        await AutomaticMarketPolicy.EnsureClassicFundingWithinSharedLimitsAsync(db, market, request.CapitalAtoms, reserved, cancellationToken);
        var used = await UsedRiskAsync(cancellationToken);
        var priorClassic = await AutomaticMarketPolicy.ClassicApprovedCapital(db).Where(c => c.MarketId == marketId)
            .Select(c => (long?)c.ReservedRiskAtoms).SingleOrDefaultAsync(cancellationToken) ?? 0;
        if (checked(used - priorClassic + reserved) > runtime.MaxPilotLossAtoms)
            throw new DomainException("mm_capital_pilot_limit_exceeded");
        var delta = checked(request.CapitalAtoms - previousFunded);
        var mintAtoms = checked(request.CompleteSets * MarketConstants.PayoutAtoms);
        var mintFairValue = request.FairValue ?? await MarketMakerQuoteSafety.ReadAsync(db, marketId, cancellationToken);
        if (request.AutomaticModel is not null || request.ValuationId is not null)
            await EfMarketMakerValuationService.ValidateApprovalAsync(db, marketId, request, clock.GetUtcNow(), cancellationToken);
        if (mintAtoms > 0)
            MarketMakerQuoteSafety.ValidateFairValue(market,
                await db.Outcomes.Where(x => x.MarketId == marketId).Select(x => x.Id).ToArrayAsync(cancellationToken), mintFairValue, clock.GetUtcNow());
        if (wallets[treasuryId].AvailableAtoms < delta || checked(wallet.AvailableAtoms + delta) < mintAtoms)
            throw new DomainException("mm_capital_insufficient_funds");
        if (!market.AcceptsOrdersAt(clock.GetUtcNow())) throw new DomainException("mm_capital_market_closed");
        now = clock.GetUtcNow();
        if (request.FairValue is not null)
            MarketMakerQuoteSafety.ValidateFairValue(market,
                await db.Outcomes.Where(x => x.MarketId == marketId).Select(x => x.Id).ToArrayAsync(cancellationToken), request.FairValue, now);
        Transfer(wallets[treasuryId], wallet, delta, LedgerJournalType.Adjustment, $"mm-capital:fund:{proposal.Id}", now);
        if (mintAtoms > 0)
        {
            var collateralWallet = wallets[collateral.AccountId];
            if (collateralWallet.Kind != WalletAccountKind.MarketCollateral || collateralWallet.AvailableAtoms != collateral.LockedAtoms || collateralWallet.ReservedAtoms != 0)
                throw new DomainException("Market collateral projection is inconsistent.");
            Transfer(wallet, collateralWallet, mintAtoms, LedgerJournalType.Split, $"mm-capital:split:{proposal.Id}", now, LedgerBucket.Collateral);
            var outcomeIds = await db.Outcomes.Where(x => x.MarketId == marketId).OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync(cancellationToken);
            var supplies = await db.Positions.Where(x => outcomeIds.Contains(x.OutcomeId)).GroupBy(x => x.OutcomeId)
                .Select(x => new { OutcomeId = x.Key, Quantity = x.Sum(p => p.Quantity) }).ToDictionaryAsync(x => x.OutcomeId, x => x.Quantity, cancellationToken);
            if (outcomeIds.Length < 2 || outcomeIds.Any(x => supplies.GetValueOrDefault(x) != collateral.OutstandingSets))
                throw new DomainException("Market collateral projection is inconsistent.");
            collateral.Split(request.CompleteSets);
            foreach (var outcomeId in outcomeIds)
            {
                var position = await db.Positions.SingleOrDefaultAsync(x => x.AccountId == wallet.Id && x.OutcomeId == outcomeId, cancellationToken);
                if (position is null) { position = Position.Create(wallet.Id, outcomeId); db.Positions.Add(position); }
                if (position.ReservedQuantity != 0) throw new DomainException("mm_capital_reservations_remain");
                position.Acquire(request.CompleteSets, checked(request.CompleteSets * mintFairValue!.ProbabilitiesBps[outcomeId]));
                db.PositionMovements.Add(PositionMovement.Create(outcomeId, null, wallet.Id, PositionMovementType.Mint,
                    request.CompleteSets, $"mm-capital:split:{proposal.Id}", now));
            }
        }
        config.Update(false, request.SpreadAtoms, request.Levels, request.LevelSpacingAtoms, request.QuoteSize,
            request.MaxCashBudgetAtoms, request.MaxInventoryPerOutcome, now);
        if (newWallet is not null) config.BindRiskAccount(wallet.Id, now);
        capital.Approve(proposal.Id, request.CapitalAtoms, request.MaxLossAtoms, currentRisk);
        if (newWallet is not null) db.MarketMakerCapitals.Add(capital);
        proposal.Confirm(adminId, now);
        Audit("confirmed", proposal.Id, marketId, adminId, request.Reason, "pending", "confirmed",
            new { request, capital.AccountId, capital.Revision, reserved }, now);
        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return View(proposal);
    }

    public async Task ReturnSettledAsync(int maxMarkets, CancellationToken cancellationToken = default)
    {
        // A void resolution finishes as Cancelled rather than Settled, but pays the risk wallet in the same way.
        // AbandonUnopened is also Cancelled; the exposure checks below keep any market with remaining positions,
        // reservations or orders from being swept.
        var ids = await db.MarketMakerCapitals.AsNoTracking().Where(x =>
            db.Markets.Any(m => m.Id == x.MarketId && (m.Status == MarketStatus.Settled || m.Status == MarketStatus.Cancelled)) &&
            (x.ReturnedAt == null || db.WalletAccounts.Any(w => w.Id == x.AccountId && w.AvailableAtoms > 0)))
            .OrderBy(x => x.MarketId).Select(x => x.MarketId).Take(Math.Clamp(maxMarkets, 1, 100)).ToArrayAsync(cancellationToken);
        DomainException? deferred = null;
        foreach (var marketId in ids)
        {
            // One market that cannot be swept yet must not hold back the returns of every later market in the batch.
            try { await ReturnMarketAsync(marketId, cancellationToken); }
            catch (DomainException exception) { deferred ??= exception; }
            finally { db.ChangeTracker.Clear(); }
        }
        if (deferred is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(deferred).Throw();
    }

    private async Task ReturnMarketAsync(Guid marketId, CancellationToken cancellationToken)
    {
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, cancellationToken);
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        db.ChangeTracker.Clear();
        var market = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken);
        if (market?.Status is not (MarketStatus.Settled or MarketStatus.Cancelled)) return;
        await MarketMakingControlReadModel.AcquireExecutionLockAsync(db, cancellationToken);
        var capital = await db.MarketMakerCapitals.SingleAsync(x => x.MarketId == marketId, cancellationToken);
        var treasuryId = await db.WalletAccounts.Where(x => x.Kind == WalletAccountKind.Treasury).Select(x => x.Id).SingleAsync(cancellationToken);
        var wallets = await LockWalletsAsync([treasuryId, capital.AccountId], cancellationToken);
        var wallet = wallets[capital.AccountId];
        if (wallet.ReservedAtoms != 0 || await db.Positions.AnyAsync(x => x.AccountId == wallet.Id && (x.Quantity != 0 || x.ReservedQuantity != 0), cancellationToken) ||
            await db.Orders.AnyAsync(x => x.AccountId == wallet.Id && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled), cancellationToken))
            throw new DomainException("mm_capital_reservations_remain");
        var amount = wallet.AvailableAtoms;
        if (capital.ReturnedAt.HasValue && amount == 0) return;
        var now = clock.GetUtcNow();
        Transfer(wallet, wallets[treasuryId], amount, LedgerJournalType.Adjustment,
            $"mm-capital:return:{marketId}:{capital.ReturnedAtoms}:{amount}", now);
        capital.RecordReturn(amount, now);
        var config = await db.MarketMakerConfigs.SingleAsync(x => x.MarketId == marketId, cancellationToken);
        config.Update(false, config.SpreadAtoms, config.Levels, config.LevelSpacingAtoms, config.QuoteSize,
            config.MaxCashBudgetAtoms, config.MaxInventoryPerOutcome, now);
        db.OutboxMessages.Add(OutboxMessage.CreateSystem("system.mm-capital-returned",
            JsonSerializer.Serialize(new { marketId, amount, capital.ReturnedAtoms, capital.FinalLossAtoms }), now));
        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
    }

    private async Task<long> UsedRiskAsync(CancellationToken ct) =>
        await AutomaticMarketPolicy.ClassicApprovedCapital(db).SumAsync(x => (long?)(x.ReservedRiskAtoms + x.FinalLossAtoms), ct) ?? 0;

    private async Task<Dictionary<Guid, WalletAccount>> LockWalletsAsync(IEnumerable<Guid> accountIds, CancellationToken ct)
    {
        var wallets = new Dictionary<Guid, WalletAccount>();
        foreach (var id in accountIds.Distinct().Order())
            wallets[id] = db.Database.IsNpgsql()
                ? await db.WalletAccounts.FromSqlInterpolated($"SELECT * FROM wallet_accounts WHERE \"Id\" = {id} FOR UPDATE").SingleAsync(ct)
                : await db.WalletAccounts.SingleAsync(x => x.Id == id, ct);
        return wallets;
    }

    private async Task EnsureAdminsAsync(IEnumerable<Guid> adminIds, CancellationToken ct)
    {
        foreach (var id in adminIds.Distinct().Order())
        {
            var admin = await AdminActors.LockAsync(db, id, ct);
            if (!AdminActors.IsActiveSuperAdmin(admin)) throw new DomainException("mm_super_admin_required");
        }
    }

    private void Transfer(WalletAccount from, WalletAccount to, long amount, LedgerJournalType type, string key,
        DateTimeOffset now, LedgerBucket target = LedgerBucket.Available)
    {
        if (amount == 0) return;
        from.Debit(amount, now); to.Credit(amount, now);
        var journal = LedgerJournal.Create(type, key, key, now).Add(from.Id, LedgerBucket.Available, -amount).Add(to.Id, target, amount);
        journal.EnsureBalanced(); db.LedgerJournals.Add(journal);
    }

    private void Audit(string action, Guid proposalId, Guid marketId, Guid actorId, string reason, string before, string after,
        object payload, DateTimeOffset now) => db.OutboxMessages.Add(OutboxMessage.CreateSystem($"admin.mm-capital-{action}",
            JsonSerializer.Serialize(new { actorId, entityType = "market", entityId = marketId, action = $"mm-capital-{action}",
                reason, before, after, timestamp = now, proposalId, data = payload }), now));
    private static MarketMakerCapitalProposalView View(MarketMakerCapitalProposal proposal) => new(proposal.Id, proposal.ProposedBy,
        proposal.ConfirmedBy, proposal.ExpectedRevision, proposal.CreatedAt, proposal.ConfirmedAt, proposal.CancelledAt,
        JsonSerializer.Deserialize<MarketMakerCapitalRequest>(proposal.RequestJson)!);
    private static void Validate(MarketMakerCapitalRequest request)
    {
        if (request.Id == Guid.Empty || request.CapitalAtoms <= 0 || request.MaxLossAtoms < 0 || request.MaxLossAtoms > request.CapitalAtoms ||
            request.CompleteSets is < 0 or > 10_000 || string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length is < 5 or > 1000)
            throw new DomainException("mm_capital_invalid_proposal");
        var config = MarketMakerConfig.Create(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UnixEpoch);
        config.Update(false, request.SpreadAtoms, request.Levels, request.LevelSpacingAtoms, request.QuoteSize,
            request.MaxCashBudgetAtoms, request.MaxInventoryPerOutcome, DateTimeOffset.UnixEpoch);
        _ = MarketConstants.ValidateOrderNotional(MarketConstants.MaxContractPriceAtoms, request.QuoteSize, OrderSource.MarketMaker);
    }
}
