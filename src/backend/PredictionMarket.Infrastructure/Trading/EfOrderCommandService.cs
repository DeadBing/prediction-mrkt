using PredictionMarket.Domain.Branding;
using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Markets;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Safety;

namespace PredictionMarket.Infrastructure.Trading;

internal sealed partial class EfOrderCommandService(
    PredictionMarketDbContext db,
    OrderMatchingEngine matcher,
    TimeProvider clock,
    IConfiguration configuration) : IOrderCommandService, IOrderPreviewService
{
    private static readonly JsonSerializerOptions PublicEventJsonOptions = new(JsonSerializerDefaults.Web);
    internal const string CloseOrderLockSql =
        "SELECT * FROM orders WHERE \"Id\" = {0} AND \"AccountId\" = {1} FOR UPDATE";
    // Hold eligibility stable through commit while permitting foreign keys to reference these users.
    internal const string TradingUsersLockSql =
        "SELECT * FROM users WHERE \"Id\" = ANY (@user_ids) ORDER BY \"Id\" FOR SHARE";

    public Task<PlaceOrderResult> PlaceAsync(PlaceOrderCommand command, CancellationToken cancellationToken = default) =>
        ExecuteAsync(command, preview: false, cancellationToken);

    public async Task<PlaceOrderResult> PreviewAsync(PlaceOrderCommand command, CancellationToken ct = default)
    {
        // Private change tracking lets both paths use identical reservation, matching and fee calculations.
        var options = (DbContextOptions<PredictionMarketDbContext>)db.GetService<IDbContextOptions>();
        await using var snapshot = new PredictionMarketDbContext(options);
        return await new EfOrderCommandService(snapshot, matcher, clock, configuration)
            .ExecuteAsync(command with { ClientOrderId = Guid.NewGuid() }, preview: true, ct);
    }

    private async Task<PlaceOrderResult> ExecuteAsync(PlaceOrderCommand command, bool preview, CancellationToken cancellationToken)
    {
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(preview ? IsolationLevel.RepeatableRead : IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        if (preview)
        {
            if (db.Database.IsNpgsql()) await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", cancellationToken);
        }
        else
        {
            await PlatformSafetyGate.AcquireSharedAsync(db, cancellationToken);
            await MarketTransactionLock.AcquireAsync(db, command.MarketId, cancellationToken);
            var existing = await db.Orders.AsNoTracking().SingleOrDefaultAsync(x => x.AccountId == command.AccountId &&
                x.ClientOrderId == command.ClientOrderId, cancellationToken);
            if (existing is not null)
            {
                ValidateIdempotentReplay(existing, command);
                var receipt = await ReadPlacementReceiptAsync(existing, cancellationToken);
                if (tx is not null) await tx.CommitAsync(cancellationToken);
                return receipt;
            }
        }
        await PlatformSafetyGate.EnsureOperationalAsync(db, cancellationToken);
        var market = (preview ? await db.Markets.SingleOrDefaultAsync(x => x.Id == command.MarketId, cancellationToken)
            : await MarketTransactionLock.LoadMarketAsync(db, command.MarketId, cancellationToken))
            ?? throw new DomainException("Market was not found.");

        if (command.Side == OrderSide.Buy)
        {
            var labelId = await (from wallet in db.WalletAccounts join user in db.Users on wallet.OwnerUserId equals (Guid?)user.Id
                                 where wallet.Id == command.AccountId select (Guid?)user.WhiteLabelId).SingleOrDefaultAsync(cancellationToken);
            if (labelId is Guid label && await MarketCatalogVisibility.HiddenEventIds(db, label).ContainsAsync(market.EventId, cancellationToken))
                throw new DomainException("market_not_available");
        }

        var automaticPolicy = await AutomaticMarketPolicy.LoadAsync(db, market, cancellationToken);
        var automatic = automaticPolicy.Options.TradingMode == "Automatic";
        var classic = automaticPolicy.IncludesClassicQuotes;
        if (!classic && command.Source == OrderSource.MarketMaker) throw new DomainException("automatic_classic_quotes_disabled");
        var feeProfile = await EfTradingFeeService.ProfileAsync(db, market.Id, cancellationToken);
        var legacyFeeProfile = feeProfile.Model == TradingFeeModel.ExecutedNotional
            ? await EfTradingFeeService.LegacyProfileAsync(db, market.Id, cancellationToken) : feeProfile;
        if (command.ExpectedFeeProfileId.HasValue != command.ExpectedFeeProfileRevision.HasValue ||
            (command.ExpectedFeeProfileRevision.HasValue && (command.ExpectedFeeProfileId != feeProfile.Id ||
                command.ExpectedFeeProfileRevision != feeProfile.Revision)))
            throw new DomainException("trading_fee_profile_changed");
        if (!db.Database.IsRelational())
        {
            if (!await db.TradingFeeProfiles.AnyAsync(x => x.Id == feeProfile.Id, cancellationToken)) db.TradingFeeProfiles.Add(feeProfile);
            if (!await db.WalletAccounts.AnyAsync(x => x.Id == WalletAccount.TradingFeeRevenueId, cancellationToken))
                db.WalletAccounts.Add(WalletAccount.CreateTradingFeeRevenue());
        }

        var marketMakerEnabled = MarketMakerRuntimeOptions.Read(configuration).Enabled;
        if (command.Source == OrderSource.MarketMaker && !marketMakerEnabled)
            throw new DomainException("System market-maker orders are disabled for the launch runtime.");
        if (command.Source == OrderSource.MarketMaker && !await db.MarketMakerConfigs.AsNoTracking().AnyAsync(
                config => config.MarketId == command.MarketId && config.SystemAccountId == command.AccountId &&
                    config.Enabled && !config.KillSwitch, cancellationToken))
            throw new DomainException("System market-maker configuration is disabled or stopped for this market.");

        if (classic) _ = MarketConstants.ValidateOrderNotional(command.LimitPriceAtoms, command.Quantity, command.Source);
        else
        {
            var notional = MarketConstants.Notional(command.LimitPriceAtoms, command.Quantity);
            if (notional < automaticPolicy.Options.MinimumOrderAtoms || notional > automaticPolicy.Options.MaximumOrderAtoms ||
                command.LimitPriceAtoms % automaticPolicy.Options.PriceTickAtoms != 0)
                throw new DomainException("automatic_order_limits_invalid");
        }
        var now = clock.GetUtcNow();
        if (market.Status != MarketStatus.Open || !market.AcceptsOrdersAt(now)) throw new DomainException("Market is not open for trading.");
        Guid[] previewExcluded = [];
        if (!marketMakerEnabled && command.Source != OrderSource.MarketMaker &&
            !await db.SystemTradingSettings.AsNoTracking().AnyAsync(x => x.Id == SystemTradingSettings.SingletonId &&
                x.Mode == SystemTradingSettings.ExchangeWithMm, cancellationToken))
        {
            var approvedStaleOrders = await db.Orders.AsNoTracking().Where(x => x.MarketId == command.MarketId &&
                    x.Source == OrderSource.MarketMaker && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled) &&
                    db.MarketMakerCapitals.Any(c => c.MarketId == x.MarketId && c.AccountId == x.AccountId && c.ReturnedAt == null))
                .Select(x => new { x.Id, x.AccountId }).ToArrayAsync(cancellationToken);
            if (preview) previewExcluded = approvedStaleOrders.Select(x => x.Id).ToArray();
            else if (approvedStaleOrders.Length > 0)
            {
                await MarketMakingControlReadModel.AcquireExecutionLockAsync(db, cancellationToken);
                await LockMarketOrderWalletsAsync(db, command.MarketId, command.AccountId, cancellationToken);
                foreach (var stale in approvedStaleOrders) await CancelAsync(stale.AccountId, stale.Id, cancellationToken);
                market = (await MarketTransactionLock.LoadMarketAsync(db, command.MarketId, cancellationToken))!;
            }
        }
        if (!marketMakerEnabled || await db.Orders.AnyAsync(x => x.MarketId == command.MarketId &&
            x.Source == OrderSource.MarketMaker && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled) &&
            !db.MarketMakerCapitals.Any(capital => capital.MarketId == x.MarketId && capital.AccountId == x.AccountId && capital.ReturnedAt == null), cancellationToken))
        {
            var staleMarketMakerOrders = await db.Orders.CountAsync(x => x.MarketId == command.MarketId && !previewExcluded.Contains(x.Id) &&
                x.Source == OrderSource.MarketMaker &&
                (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled), cancellationToken);
            if (staleMarketMakerOrders > 0)
            {
                if (preview) throw new DomainException(marketMakerEnabled ? "mm_capital_approval_required" :
                    "Trading was suspended because an active system market-maker order was detected while the runtime is disabled.");
                market.Suspend(now);
                var incidentPayload = JsonSerializer.Serialize(new
                {
                    marketId = market.Id,
                    status = market.Status.ToString(),
                    incident = marketMakerEnabled ? "unapproved-market-maker-order-detected-on-command" : "stale-market-maker-order-detected-on-command",
                    marketMakerOrders = staleMarketMakerOrders,
                    detectedAt = now
                }, PublicEventJsonOptions);
                db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.lifecycle-changed", market.Id,
                    RealtimePayloadJson.Serialize(new { MarketId = market.Id, Status = market.Status.ToString() }), now));
                db.OutboxMessages.Add(OutboxMessage.CreateSystem("system.critical-incident", incidentPayload, now));
                await db.SaveChangesAsync(cancellationToken);
                if (tx is not null) await tx.CommitAsync(cancellationToken);
                throw new DomainException(marketMakerEnabled ? "mm_capital_approval_required" :
                    "Trading was suspended because an active system market-maker order was detected while the runtime is disabled.");
            }
        }
        // Stale-quote cancellation clears tracking. Attach a new immutable fee profile only
        // after cleanup, before acquiring balances and rechecking the execution boundary.
        await EfTradingFeeService.EnsurePersistedAsync(db, feeProfile, cancellationToken);
        var outcomeIds = await db.Outcomes.AsNoTracking().Where(x => x.MarketId == command.MarketId)
            .OrderBy(x => x.SortOrder).Select(x => x.Id).ToArrayAsync(cancellationToken);
        if (!outcomeIds.Contains(command.OutcomeId)) throw new DomainException("Outcome does not belong to the market.");

        var crossing = db.Orders.Where(x => x.MarketId == command.MarketId && x.OutcomeId == command.OutcomeId && x.Side != command.Side &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled));
        if (previewExcluded.Length > 0) crossing = crossing.Where(x => !previewExcluded.Contains(x.Id));
        if (!classic) crossing = crossing.Where(x => x.Source != OrderSource.MarketMaker && automaticPolicy.IncludesParticipantOrders);
        crossing = command.Side == OrderSide.Buy
            ? crossing.Where(x => x.LimitPriceAtoms <= command.LimitPriceAtoms).OrderBy(x => x.LimitPriceAtoms).ThenBy(x => x.BookSequence)
            : crossing.Where(x => x.LimitPriceAtoms >= command.LimitPriceAtoms).OrderByDescending(x => x.LimitPriceAtoms).ThenBy(x => x.BookSequence);
        var directMakers = await crossing.ToListAsync(cancellationToken);
        var supportsParticipantMint = automaticPolicy.IncludesParticipantOrders && command.Side == OrderSide.Buy && command.Source != OrderSource.MarketMaker &&
            MarketConstants.SupportsParticipantMint(market.Template, outcomeIds.Length);
        var complementaryMakers = supportsParticipantMint
            ? await db.Orders.Where(x => x.MarketId == command.MarketId && x.OutcomeId != command.OutcomeId &&
                    x.Side == OrderSide.Buy && x.Source != OrderSource.MarketMaker &&
                    (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled) &&
                    x.LimitPriceAtoms >= MarketConstants.PayoutAtoms - command.LimitPriceAtoms)
                .OrderByDescending(x => x.LimitPriceAtoms).ThenBy(x => x.BookSequence).ThenBy(x => x.Id)
                .ToListAsync(cancellationToken)
            : [];
        var makers = directMakers.Concat(complementaryMakers).DistinctBy(x => x.Id).ToArray();
        var hasMarketMaker = automatic || command.Source == OrderSource.MarketMaker || directMakers.Any(x => x.Source == OrderSource.MarketMaker);
        if (hasMarketMaker && !preview) await MarketMakingControlReadModel.AcquireExecutionLockAsync(db, cancellationToken);
        var automaticCapital = automatic ? await db.MarketMakerCapitals.AsNoTracking().SingleOrDefaultAsync(
            x => x.MarketId == market.Id && x.ReturnedAt == null, cancellationToken) : null;

        MarketCollateral? collateral = null;
        if (supportsParticipantMint)
            collateral = (preview ? await db.MarketCollaterals.SingleOrDefaultAsync(c => c.MarketId == command.MarketId, cancellationToken)
                : await LockCollateralAsync(command.MarketId, cancellationToken))
                ?? throw new DomainException("Binary market collateral was not found.");
        // A resting order reserves only its owner's funds. Include the shared revenue wallet in
        // the original lock order only if a possible execution can credit it (including saved maker fees).
        var mayChargeFees = makers.Any(m => feeProfile.TakerFeeRate > 0 || m.EffectiveFees(legacyFeeProfile).MakerRate > 0) ||
            automaticCapital is not null && (feeProfile.TakerFeeRate > 0 || feeProfile.MakerFeeRate > 0);
        var accountIds = makers.Select(x => x.AccountId).Append(command.AccountId)
            .Concat(automaticCapital is null ? [] : [automaticCapital.AccountId])
            .Concat(collateral is null ? [] : [collateral.AccountId])
            .Concat(mayChargeFees ? [WalletAccount.TradingFeeRevenueId] : Array.Empty<Guid>()).Distinct().Order().ToArray();
        var wallets = await LockWalletsAsync(db, accountIds, cancellationToken, lockRows: !preview);
        // Concurrent reuse on another market shares only the account lock. Its first committed order wins.
        var duplicate = await db.Orders.AsNoTracking().SingleOrDefaultAsync(
            x => x.AccountId == command.AccountId && x.ClientOrderId == command.ClientOrderId, cancellationToken);
        if (duplicate is not null) ValidateIdempotentReplay(duplicate, command);
        var feeWallet = wallets.GetValueOrDefault(WalletAccount.TradingFeeRevenueId);
        if (mayChargeFees && feeWallet is null)
            throw new DomainException("Trading fee revenue account was not found; apply the database migration.");
        if (!wallets.TryGetValue(command.AccountId, out var takerWallet)) throw new DomainException("Trading account was not found.");
        var userIds = wallets.Values.Where(x => x.OwnerUserId.HasValue).Select(x => x.OwnerUserId!.Value).Distinct().Order().ToArray();
        var users = await LockUsersAsync(userIds, cancellationToken, lockRows: !preview);
        if (users.Count != userIds.Length) throw new DomainException("A trading user was not found.");
        var labelIds = users.Values.Select(user => user.WhiteLabelId).Where(id => id != WhiteLabel.PlatformId).Distinct().Order().ToArray();
        if (!preview && db.Database.IsNpgsql())
        {
            if (labelIds.Length > 0)
                await db.WhiteLabels.FromSqlInterpolated($"""SELECT * FROM whitelabels WHERE "Id" = ANY({labelIds}) ORDER BY "Id" FOR SHARE""")
                    .AsNoTracking().ToListAsync(cancellationToken);
            var loginIds = users.Values.Select(user => user.AccountId).Distinct().Order().ToArray();
            await db.Accounts.FromSqlInterpolated($"""SELECT * FROM accounts WHERE "Id" = ANY({loginIds}) ORDER BY "Id" FOR SHARE""")
                .AsNoTracking().ToListAsync(cancellationToken);
        }
        var eligibleUsers = await TradingEligibility.TradableUsers(db).Where(user => userIds.Contains(user.Id))
            .Select(user => user.Id).ToHashSetAsync(cancellationToken);
        if (takerWallet.OwnerUserId is Guid takerUserId && !eligibleUsers.Contains(takerUserId))
            throw new DomainException("A blocked user cannot place an order.");
        var eligibleDirectMakers = directMakers.Where(x =>
            wallets[x.AccountId].OwnerUserId is not Guid ownerUserId || eligibleUsers.Contains(ownerUserId)).ToArray();
        var eligibleComplementaryMakers = takerWallet.Kind == WalletAccountKind.User
            ? complementaryMakers.Where(x => wallets[x.AccountId].Kind == WalletAccountKind.User &&
                wallets[x.AccountId].OwnerUserId is Guid ownerUserId && eligibleUsers.Contains(ownerUserId)).ToArray()
            : [];

        var positions = await LockPositionsAsync(outcomeIds, accountIds, cancellationToken, lockRows: !preview);
        if (takerWallet.Kind == WalletAccountKind.MarketMakerRisk && command.Source != OrderSource.MarketMaker)
            throw new DomainException("mm_capital_account_mismatch");
        if (command.Source == OrderSource.MarketMaker)
        {
            var capital = await AutomaticMarketPolicy.ClassicApprovedCapital(db).AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == command.MarketId &&
                x.AccountId == command.AccountId && x.ReturnedAt == null, cancellationToken);
            if (capital is null || takerWallet.Kind != WalletAccountKind.MarketMakerRisk)
                throw new DomainException("mm_capital_approval_required");
            var pilotLimit = MarketMakerRuntimeOptions.Read(configuration).MaxPilotLossAtoms;
            var used = await AutomaticMarketPolicy.ClassicApprovedCapital(db).SumAsync(x => (long?)(x.ReservedRiskAtoms + x.FinalLossAtoms), cancellationToken) ?? 0;
            if (pilotLimit <= 0 || used > pilotLimit) throw new DomainException("mm_capital_pilot_limit_exceeded");
            var risk = await EfMarketMakerRisk.ReadAsync(db, capital, checked(takerWallet.AvailableAtoms + takerWallet.ReservedAtoms), cancellationToken);
            var requestedRisk = new MarketMakerRiskOrder(command.OutcomeId, command.Side, command.LimitPriceAtoms, command.Quantity,
                Math.Max(feeProfile.MakerFeeRate, feeProfile.TakerFeeRate));
            if (MarketMakerRiskCalculator.AllowedQuantity(risk, Math.Max(risk.WorstLossAtoms, capital.MaxLossAtoms), requestedRisk) < command.Quantity)
                throw new DomainException("mm_capital_risk_limit");
        }
        var policyObservedAt = clock.GetUtcNow();
        var executionPolicy = hasMarketMaker && !automatic
            ? await MarketMakingExecutionPolicy.LoadAsync(db, market, command, makers, policyObservedAt, cancellationToken) : null;
        while (hasMarketMaker && !automatic && MarketMakingControlReadModel.DayStart(policyObservedAt) != MarketMakingControlReadModel.DayStart(clock.GetUtcNow()))
        {
            policyObservedAt = clock.GetUtcNow();
            executionPolicy = await MarketMakingExecutionPolicy.LoadAsync(db, market, command, makers, policyObservedAt, cancellationToken);
        }
        if (command.Source == OrderSource.MarketMaker && executionPolicy is { Enabled: false })
            throw new DomainException(executionPolicy.Error ?? "mm_exchange_only");
        // A wallet shared with another market can keep this command waiting beyond the betting cutoff.
        now = clock.GetUtcNow();
        if (!market.AcceptsOrdersAt(now)) throw new DomainException("Market is not open for trading.");
        if (command.Source == OrderSource.MarketMaker || directMakers.Any(x => x.Source == OrderSource.MarketMaker))
        {
            var runtime = MarketMakerRuntimeOptions.Read(configuration);
            var mmConfig = await db.MarketMakerConfigs.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == market.Id, cancellationToken);
            var mmState = await db.MarketMakerStates.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == market.Id, cancellationToken);
            var fairValue = await MarketMakerQuoteSafety.ReadAsync(db, market.Id, cancellationToken);
            // Wallet/user locks can wait past either deadline. Check immediately before reservation and matching.
            now = clock.GetUtcNow();
            var quoteError = !runtime.Enabled || mmConfig is not { Enabled: true, KillSwitch: false } ||
                !MarketMakerQuoteSafety.HasFreshHeartbeat(mmState?.LastRefreshAt, now, runtime.RefreshSeconds)
                    ? "mm_quote_lease_expired" : null;
            try { MarketMakerQuoteSafety.ValidateFairValue(market, outcomeIds, fairValue, now); }
            catch (DomainException exception) { quoteError ??= exception.Message; }
            if (command.Source == OrderSource.MarketMaker && quoteError is not null) throw new DomainException(quoteError);
            eligibleDirectMakers = eligibleDirectMakers.Where(x => x.Source != OrderSource.MarketMaker ||
                (quoteError is null && x.AccountId == mmConfig!.SystemAccountId &&
                 MarketMakerQuoteSafety.HasFreshHeartbeat(x.CreatedAt, now, runtime.RefreshSeconds))).ToArray();
            if (!market.AcceptsOrdersAt(now)) throw new DomainException("Market is not open for trading.");
        }
        var order = Order.Create(command.AccountId, command.MarketId, command.OutcomeId, command.Side, command.TimeInForce,
            command.Source, command.LimitPriceAtoms, command.Quantity, command.ClientOrderId, checked(market.BookVersion + 1), now);
        if (feeProfile.Model == TradingFeeModel.ExecutedNotional) order.SnapshotFees(feeProfile);

        if (command.Side == OrderSide.Buy)
        {
            var reservation = checked(MarketConstants.Notional(command.LimitPriceAtoms, command.Quantity) +
                TradingFeeCalculator.MaximumPerContract(order, legacyFeeProfile) * command.Quantity);
            order.SetReservedAtoms(reservation);
            takerWallet.Reserve(reservation, now);
            AddJournal(LedgerJournalType.OrderReserve, order.Id, $"reserve:{order.Id}", now,
                (takerWallet.Id, LedgerBucket.Available, -reservation), (takerWallet.Id, LedgerBucket.Reserved, reservation));
        }

        else
        {
            if (!positions.TryGetValue((command.AccountId, command.OutcomeId), out var sellerPosition)) throw new DomainException("No outcome position is available to sell.");
            sellerPosition.Reserve(command.Quantity);
        }

        var affordableMakers = new HashSet<Guid>();
        var adjustedMakers = new HashSet<Guid>();
        var plannedAvailable = wallets.ToDictionary(x => x.Key, x => x.Value.AvailableAtoms);
        foreach (var maker in eligibleDirectMakers.Concat(eligibleComplementaryMakers).DistinctBy(x => x.Id))
        {
            var held = maker.ReservedAtoms ?? (maker.Side == OrderSide.Buy ? MarketConstants.Notional(maker.LimitPriceAtoms, maker.RemainingQuantity) : 0);
            if (automatic)
            {
                var required = maker.Side == OrderSide.Buy ? checked((maker.LimitPriceAtoms +
                    TradingFeeCalculator.MaximumPerContract(maker, legacyFeeProfile, makerOnly: true)) * maker.RemainingQuantity) : 0;
                var difference = required - held;
                if (maker.Side != OrderSide.Buy || difference <= plannedAvailable[maker.AccountId])
                { affordableMakers.Add(maker.Id); plannedAvailable[maker.AccountId] -= difference; }
                else if (maker.AccountId == order.AccountId) affordableMakers.Add(maker.Id);
                continue;
            }
            if (maker.Side != OrderSide.Buy || ReconcileBuyReservation(maker, wallets[maker.AccountId], legacyFeeProfile, now))
                affordableMakers.Add(maker.Id);
            else if (maker.AccountId == order.AccountId)
            {
                // An unaffordable own order must still trigger the matching engine's self-trade prevention.
                maker.SetReservedAtoms(held); affordableMakers.Add(maker.Id);
            }
            if (maker.Side == OrderSide.Buy && maker.ReservedAtoms != held) adjustedMakers.Add(maker.Id);
        }
        eligibleDirectMakers = eligibleDirectMakers.Where(x => affordableMakers.Contains(x.Id)).ToArray();
        eligibleComplementaryMakers = eligibleComplementaryMakers.Where(x => affordableMakers.Contains(x.Id)).ToArray();
        var reservationPerContract = eligibleDirectMakers.Concat(eligibleComplementaryMakers).Append(order)
            .Where(x => x.Side == OrderSide.Buy).DistinctBy(x => x.Id)
            .ToDictionary(x => x.Id, x => automatic && x.Id != order.Id ? checked(x.LimitPriceAtoms +
                TradingFeeCalculator.MaximumPerContract(x, legacyFeeProfile, makerOnly: true)) : x.ReservedAtoms!.Value / x.RemainingQuantity);
        db.Orders.Add(order);
        AutomaticMatchResult? automaticMatch = null;
        if (automatic)
        {
            automaticMatch = await MatchAutomaticAsync(market, order, eligibleDirectMakers, eligibleComplementaryMakers,
                supportsParticipantMint, automaticPolicy, automaticCapital, wallets, positions, reservationPerContract, feeProfile,
                selected =>
                {
                    foreach (var maker in makers.Where(x => x.Side == OrderSide.Buy && selected.Contains(x.Id)))
                    {
                        var held = maker.ReservedAtoms;
                        if (!ReconcileBuyReservation(maker, wallets[maker.AccountId], legacyFeeProfile, now))
                            throw new DomainException("automatic_maker_reservation_changed");
                        if (maker.ReservedAtoms != held) adjustedMakers.Add(maker.Id);
                    }
                }, now, cancellationToken);
            makers = makers.Concat(automaticMatch.Makers).ToArray();
            now = automaticMatch.ExecutedAt;
        }
        var match = automaticMatch?.Match ?? (supportsParticipantMint
            ? matcher.MatchBinaryBuy(order, eligibleDirectMakers, eligibleComplementaryMakers, now,
                executionPolicy is null ? null : (maker, price, quantity) => executionPolicy.Allow(maker, price, quantity, order.Id))
            : matcher.Match(order, eligibleDirectMakers, now,
                executionPolicy is null ? null : (maker, price, quantity) => executionPolicy.Allow(maker, price, quantity, order.Id)));

        if (preview)
        {
            foreach (var fill in match.Fills)
                fill.ApplyFees(legacyFeeProfile, makers.Single(m => m.Id == fill.MakerOrderId), order);
            return ToResult(order, match.Fills, match.SelfTradePrevented);
        }
        foreach (var fill in match.TradeFills)
        {
            fill.ApplyFees(legacyFeeProfile, makers.Single(x => x.Id == fill.MakerOrderId), order);
            var buyerOrder = fill.BuyOrderId == order.Id ? order : makers.Single(x => x.Id == fill.BuyOrderId);
            var buyerWallet = wallets[fill.BuyerAccountId];
            var sellerAccountId = fill.SellerAccountId ?? throw new DomainException("Trade fill is missing its seller.");
            var sellerWallet = wallets[sellerAccountId];
            var reservedForFill = checked(reservationPerContract[buyerOrder.Id] * fill.Quantity);
            buyerOrder.SetReservedAtoms(buyerOrder.ReservedAtoms!.Value - reservedForFill);
            buyerWallet.ConsumeReserved(reservedForFill, now);
            sellerWallet.Credit(fill.GrossAtoms, now);
            var improvement = reservedForFill - fill.GrossAtoms - fill.BuyerFeeAtoms;
            if (improvement > 0) buyerWallet.Credit(improvement, now);
            if (fill.SellerFeeAtoms > 0) sellerWallet.Debit(fill.SellerFeeAtoms, now);
            RecordFees(fill, buyerWallet, sellerWallet, feeWallet, now);

            var sellerPosition = positions[(sellerAccountId, fill.OutcomeId)];
            var releasedBasis = sellerPosition.SettleSale(fill.Quantity, fill.GrossAtoms - fill.SellerFeeAtoms);
            var buyerPosition = GetOrCreatePosition(positions, fill.BuyerAccountId, fill.OutcomeId);
            buyerPosition.Acquire(fill.Quantity, checked(fill.GrossAtoms + fill.BuyerFeeAtoms));
            db.Fills.Add(fill);
            db.PositionMovements.Add(PositionMovement.Create(fill.OutcomeId, sellerAccountId, fill.BuyerAccountId,
                PositionMovementType.Trade, fill.Quantity, $"fill:{fill.Id}", now, fill.GrossAtoms - fill.SellerFeeAtoms - releasedBasis));

            var entries = new List<(Guid, LedgerBucket, long)>
            {
                (buyerWallet.Id, LedgerBucket.Reserved, -(reservedForFill - fill.BuyerFeeAtoms)),
                (sellerWallet.Id, LedgerBucket.Available, fill.GrossAtoms)
            };
            if (improvement > 0) entries.Add((buyerWallet.Id, LedgerBucket.Available, improvement));
            AddJournal(LedgerJournalType.Fill, fill.Id, $"fill:{fill.Id}", now, entries.ToArray());
        }

        foreach (var execution in match.CompleteSetExecutions)
            ApplyCompleteSetExecution(execution, collateral!, wallets, positions, reservationPerContract, legacyFeeProfile, feeWallet, now);
        if (order.IsOpen && classic)
        {
            foreach (var resting in eligibleDirectMakers.Where(m => m.IsOpen && m.AccountId != order.AccountId))
            {
                if (order.Source == OrderSource.MarketMaker) { order.Cancel(now); break; }
                if (resting.Source != OrderSource.MarketMaker) continue;
                // A clipped company quote cannot remain crossed with the participant's permitted GTC remainder.
                resting.Cancel(now);
                ReleaseRemainder(resting, wallets[resting.AccountId], positions, now);
                adjustedMakers.Add(resting.Id);
            }
        }
        if (order.IsOpen && !classic && !automaticPolicy.Options.P2pEnabled && await db.Orders.AsNoTracking().AnyAsync(x =>
            x.MarketId == order.MarketId && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled) &&
            (x.OutcomeId == order.OutcomeId && x.Side != order.Side &&
                (order.Side == OrderSide.Buy ? x.LimitPriceAtoms <= order.LimitPriceAtoms : x.LimitPriceAtoms >= order.LimitPriceAtoms) ||
             x.OutcomeId != order.OutcomeId && outcomeIds.Length == 2 && order.Side == OrderSide.Buy &&
                 x.Side == OrderSide.Buy && x.LimitPriceAtoms >= MarketConstants.PayoutAtoms - order.LimitPriceAtoms), cancellationToken))
            order.Cancel(now);
        if (automaticMatch is not null) RecordAutomaticExecutions(order, automaticMatch, now);
        order.RecordPlacementStatus();

        if (!order.IsOpen)
        {
            ReleaseRemainder(order, takerWallet, positions, now);
        }
        else if (order.Side == OrderSide.Buy)
            ReconcileBuyReservation(order, takerWallet, legacyFeeProfile, now);

        market.IncrementBookVersion(now);
        if (match.Fills.Count > 0)
            db.OutboxMessages.Add(CreateTradesOutboxMessage(
                order.MarketId, market.BookVersion, order.BookSequence, match.Fills, now));
        db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.book-changed", order.MarketId,
            JsonSerializer.Serialize(new
            {
                order.MarketId,
                order.OutcomeId,
                OutcomeIds = match.Fills.Select(x => x.OutcomeId).Append(order.OutcomeId).Distinct().ToArray(),
                market.BookVersion
            }, PublicEventJsonOptions), now));
        var affectedOrders = makers.Where(x => adjustedMakers.Contains(x.Id) || match.Fills.Any(fill => fill.MakerOrderId == x.Id)).Append(order);
        foreach (var affected in affectedOrders.DistinctBy(x => x.Id))
            if (wallets[affected.AccountId].OwnerUserId is Guid ownerUserId)
                db.OutboxMessages.Add(OutboxMessage.CreateUser("user.order-changed", ownerUserId,
                    JsonSerializer.Serialize(new { affected.Id, affected.MarketId, affected.OutcomeId, Status = affected.Status.ToString(), affected.FilledQuantity, affected.RemainingQuantity }, PublicEventJsonOptions), now));
        await db.SaveChangesAsync(cancellationToken);
        if (hasMarketMaker && !automatic) await MarketMakingControlReadModel.EnforceAutomaticStopsAsync(db, now, cancellationToken);
        if (automatic || hasMarketMaker && match.Fills.Count > 0)
            await AutomaticLossLimits.RecordRealizedAsync(db, market, now, cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return ToResult(order, match.Fills, match.SelfTradePrevented);
    }

    internal static OutboxMessage CreateTradesOutboxMessage(
        Guid marketId,
        long bookVersion,
        long matchSequence,
        IReadOnlyList<Fill> fills,
        DateTimeOffset now)
    {
        if (fills.Any(fill => fill.MatchSequence != matchSequence))
            throw new DomainException("Trade event contains fills from different match sequences.");
        return OutboxMessage.CreateMarket("market.trades", marketId,
            JsonSerializer.Serialize(new
            {
                MarketId = marketId,
                BookVersion = bookVersion,
                Fills = fills.OrderBy(fill => fill.ExecutionIndex).Select(fill => new
                {
                    fill.Id,
                    fill.OutcomeId,
                    Kind = fill.Kind.ToString(),
                    fill.ExecutionGroupId,
                    fill.PriceAtoms,
                    fill.Quantity,
                    fill.GrossAtoms,
                    fill.CreatedAt,
                    fill.MatchSequence,
                    fill.ExecutionIndex
                })
            }, PublicEventJsonOptions), now);
    }

    public Task<CancelOrderResult?> CancelAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
        CloseAsync(accountId, orderId, OrderStatus.Cancelled, cancellationToken);

    public Task<CancelOrderResult?> ExpireAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
        CloseAsync(accountId, orderId, OrderStatus.Expired, cancellationToken);

    private async Task<CancelOrderResult?> CloseAsync(
        Guid accountId,
        Guid orderId,
        OrderStatus terminalStatus,
        CancellationToken cancellationToken)
    {
        // Close commands are independently committed and are reused in lifecycle loops. Never let EF
        // identity resolution carry wallet/market snapshots across those transaction boundaries.
        db.ChangeTracker.Clear();
        try
        {
            return await CloseTrackedAsync(accountId, orderId, terminalStatus, cancellationToken);
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    private async Task<CancelOrderResult?> CloseTrackedAsync(
        Guid accountId,
        Guid orderId,
        OrderStatus terminalStatus,
        CancellationToken cancellationToken)
    {
        var marketId = await db.Orders.AsNoTracking().Where(x => x.Id == orderId && x.AccountId == accountId)
            .Select(x => (Guid?)x.MarketId).SingleOrDefaultAsync(cancellationToken);
        if (!marketId.HasValue) return null;

        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        await MarketTransactionLock.AcquireAsync(db, marketId.Value, cancellationToken);
        var market = await MarketTransactionLock.LoadMarketAsync(db, marketId.Value, cancellationToken)
            ?? throw new DomainException("Market was not found.");
        // The order must be loaded only after the market serialization point. A pre-lock tracked snapshot can
        // retain stale FilledQuantity after a concurrent fill and release another order's aggregate hold.
        var order = db.Database.IsNpgsql()
            ? await db.Orders.FromSqlRaw(CloseOrderLockSql, orderId, accountId).SingleOrDefaultAsync(cancellationToken)
            : await db.Orders.SingleOrDefaultAsync(x => x.Id == orderId && x.AccountId == accountId, cancellationToken);
        if (order is null) return null;
        var now = clock.GetUtcNow();
        var remaining = CloseLockedOrder(order, terminalStatus, now);
        if (!remaining.HasValue)
        {
            if (tx is not null) await tx.CommitAsync(cancellationToken);
            return new CancelOrderResult(order.Id, order.Status, 0, 0);
        }

        var wallets = await LockWalletsAsync(db, [accountId], cancellationToken);
        var positions = await LockPositionsAsync([order.OutcomeId], [accountId], cancellationToken);
        var releasedAtoms = order.Side == OrderSide.Buy ? order.ReservedAtoms ?? MarketConstants.Notional(order.LimitPriceAtoms, remaining.Value) : 0;
        ReleaseRemainder(order, wallets[accountId], positions, now);
        market.IncrementBookVersion(now);
        db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.book-changed", order.MarketId,
            JsonSerializer.Serialize(new { order.MarketId, order.OutcomeId, market.BookVersion }, PublicEventJsonOptions), now));
        if (wallets[accountId].OwnerUserId is Guid ownerUserId)
            db.OutboxMessages.Add(OutboxMessage.CreateUser(
                terminalStatus == OrderStatus.Expired ? "user.order-expired" : "user.order-cancelled", ownerUserId,
                JsonSerializer.Serialize(new { order.Id, order.MarketId, order.OutcomeId, Status = order.Status.ToString() }, PublicEventJsonOptions), now));
        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return new CancelOrderResult(order.Id, order.Status, releasedAtoms, order.Side == OrderSide.Sell ? remaining.Value : 0);
    }

    internal static long? CancelLockedOrder(Order order, DateTimeOffset now)
        => CloseLockedOrder(order, OrderStatus.Cancelled, now);

    internal static long? ExpireLockedOrder(Order order, DateTimeOffset now)
        => CloseLockedOrder(order, OrderStatus.Expired, now);

    private static long? CloseLockedOrder(Order order, OrderStatus terminalStatus, DateTimeOffset now)
    {
        if (!order.IsOpen) return null;
        var remaining = order.RemainingQuantity;
        if (terminalStatus == OrderStatus.Expired) order.Expire(now); else order.Cancel(now);
        return remaining;
    }

    private void ReleaseRemainder(Order order, WalletAccount wallet, Dictionary<(Guid AccountId, Guid OutcomeId), Position> positions, DateTimeOffset now)
    {
        if (order.RemainingQuantity <= 0) return;
        if (order.Side == OrderSide.Buy)
        {
            var amount = order.ReservedAtoms ?? MarketConstants.Notional(order.LimitPriceAtoms, order.RemainingQuantity);
            order.SetReservedAtoms(0);
            wallet.Release(amount, now);
            AddJournal(LedgerJournalType.OrderRelease, order.Id, $"release:{order.Id}", now,
                (wallet.Id, LedgerBucket.Reserved, -amount), (wallet.Id, LedgerBucket.Available, amount));
        }
        else
        {
            positions[(order.AccountId, order.OutcomeId)].Release(order.RemainingQuantity);
        }
    }

    private void ApplyCompleteSetExecution(
        CompleteSetExecution execution,
        MarketCollateral collateral,
        IReadOnlyDictionary<Guid, WalletAccount> wallets,
        Dictionary<(Guid AccountId, Guid OutcomeId), Position> positions,
        IReadOnlyDictionary<Guid, long> reservationPerContract,
        TradingFeeProfile feeProfile,
        WalletAccount? feeWallet,
        DateTimeOffset now)
    {
        var makerFill = execution.MakerFill;
        var takerFill = execution.TakerFill;
        makerFill.ApplyFees(feeProfile, execution.MakerOrder, execution.TakerOrder);
        takerFill.ApplyFees(feeProfile, execution.MakerOrder, execution.TakerOrder);
        if (makerFill.Kind != FillKind.CompleteSetMint || takerFill.Kind != FillKind.CompleteSetMint ||
            makerFill.ExecutionGroupId != takerFill.ExecutionGroupId || makerFill.Quantity != takerFill.Quantity)
            throw new DomainException("Complete-set execution legs are inconsistent.");

        var quantity = execution.Quantity;
        var collateralAtoms = checked(MarketConstants.PayoutAtoms * quantity);
        if (checked(makerFill.GrossAtoms + takerFill.GrossAtoms) != collateralAtoms)
            throw new DomainException("Complete-set execution must be collateralized at exactly one VUSD per set.");

        var makerWallet = wallets[execution.MakerOrder.AccountId];
        var takerWallet = wallets[execution.TakerOrder.AccountId];
        var collateralWallet = wallets[collateral.AccountId];
        var makerReserved = checked(reservationPerContract[execution.MakerOrder.Id] * quantity);
        var takerReserved = checked(reservationPerContract[execution.TakerOrder.Id] * quantity);
        execution.MakerOrder.SetReservedAtoms(execution.MakerOrder.ReservedAtoms!.Value - makerReserved);
        execution.TakerOrder.SetReservedAtoms(execution.TakerOrder.ReservedAtoms!.Value - takerReserved);
        var makerImprovement = makerReserved - makerFill.GrossAtoms - makerFill.BuyerFeeAtoms;
        var takerImprovement = takerReserved - takerFill.GrossAtoms - takerFill.BuyerFeeAtoms;
        if (makerImprovement < 0 || takerImprovement < 0)
            throw new DomainException("Complete-set price improvement is invalid.");

        makerWallet.ConsumeReserved(makerReserved, now);
        takerWallet.ConsumeReserved(takerReserved, now);
        if (makerImprovement > 0) makerWallet.Credit(makerImprovement, now);
        if (takerImprovement > 0) takerWallet.Credit(takerImprovement, now);
        RecordFees(makerFill, makerWallet, null, feeWallet, now);
        RecordFees(takerFill, takerWallet, null, feeWallet, now);
        collateralWallet.Credit(collateralAtoms, now);
        collateral.Split(quantity);

        GetOrCreatePosition(positions, makerFill.BuyerAccountId, makerFill.OutcomeId)
            .Acquire(quantity, checked(makerFill.GrossAtoms + makerFill.BuyerFeeAtoms));
        GetOrCreatePosition(positions, takerFill.BuyerAccountId, takerFill.OutcomeId)
            .Acquire(quantity, checked(takerFill.GrossAtoms + takerFill.BuyerFeeAtoms));
        var movementReference = $"complete-set:{makerFill.ExecutionGroupId:N}";
        db.PositionMovements.Add(PositionMovement.Create(makerFill.OutcomeId, null, makerFill.BuyerAccountId,
            PositionMovementType.Mint, quantity, movementReference, now));
        db.PositionMovements.Add(PositionMovement.Create(takerFill.OutcomeId, null, takerFill.BuyerAccountId,
            PositionMovementType.Mint, quantity, movementReference, now));
        db.Fills.AddRange(makerFill, takerFill);

        var makerEntries = new List<(Guid, LedgerBucket, long)> {
            (makerWallet.Id, LedgerBucket.Reserved, -(makerReserved - makerFill.BuyerFeeAtoms)),
            (collateralWallet.Id, LedgerBucket.Collateral, makerFill.GrossAtoms) };
        if (makerImprovement > 0) makerEntries.Add((makerWallet.Id, LedgerBucket.Available, makerImprovement));
        AddJournal(LedgerJournalType.Fill, makerFill.Id, $"fill:{makerFill.Id}", now, makerEntries.ToArray());
        var takerEntries = new List<(Guid AccountId, LedgerBucket Bucket, long Amount)>
        {
            (takerWallet.Id, LedgerBucket.Reserved, -(takerReserved - takerFill.BuyerFeeAtoms)),
            (collateralWallet.Id, LedgerBucket.Collateral, takerFill.GrossAtoms)
        };
        if (takerImprovement > 0)
            takerEntries.Add((takerWallet.Id, LedgerBucket.Available, takerImprovement));
        AddJournal(LedgerJournalType.Fill, takerFill.Id, $"fill:{takerFill.Id}", now, takerEntries.ToArray());
    }

    private bool ReconcileBuyReservation(Order order, WalletAccount wallet, TradingFeeProfile legacyFallback, DateTimeOffset now)
    {
        var policy = order.EffectiveFees(legacyFallback);
        var held = order.ReservedAtoms ?? MarketConstants.Notional(order.LimitPriceAtoms, order.RemainingQuantity);
        var required = checked(MarketConstants.Notional(order.LimitPriceAtoms, order.RemainingQuantity) +
            TradingFeeCalculator.MaximumPerContract(order, legacyFallback, makerOnly: true) * order.RemainingQuantity);
        var difference = required - held;
        if (difference > wallet.AvailableAtoms) return false;
        if (difference > 0) wallet.Reserve(difference, now);
        if (difference < 0) wallet.Release(-difference, now);
        order.SetReservedAtoms(required);
        if (difference != 0)
            AddJournal(difference > 0 ? LedgerJournalType.OrderReserve : LedgerJournalType.OrderRelease, order.Id,
                $"fee-hold:{order.Id}:{policy.ProfileId}:{order.FilledQuantity}", now,
                (wallet.Id, LedgerBucket.Available, -difference), (wallet.Id, LedgerBucket.Reserved, difference));
        return true;
    }

    private void RecordFees(Fill fill, WalletAccount buyerWallet, WalletAccount? sellerWallet, WalletAccount? feeWallet, DateTimeOffset now)
    {
        var total = checked(fill.BuyerFeeAtoms + fill.SellerFeeAtoms);
        if (total == 0) return;
        if (feeWallet is null) throw new DomainException("Trading fee revenue account is required for a fee-bearing execution.");
        feeWallet.Credit(total, now);
        var entries = new List<(Guid, LedgerBucket, long)> { (feeWallet.Id, LedgerBucket.Available, total) };
        if (fill.BuyerFeeAtoms > 0) entries.Add((buyerWallet.Id, LedgerBucket.Reserved, -fill.BuyerFeeAtoms));
        if (fill.SellerFeeAtoms > 0) entries.Add((sellerWallet!.Id, LedgerBucket.Available, -fill.SellerFeeAtoms));
        AddJournal(LedgerJournalType.TradingFee, fill.Id, $"fee:{fill.Id}", now, entries.ToArray());
    }

    private Position GetOrCreatePosition(
        Dictionary<(Guid AccountId, Guid OutcomeId), Position> positions,
        Guid accountId,
        Guid outcomeId)
    {
        if (positions.TryGetValue((accountId, outcomeId), out var position)) return position;
        position = Position.Create(accountId, outcomeId);
        positions.Add((accountId, outcomeId), position);
        db.Positions.Add(position);
        return position;
    }

    private static void ValidateIdempotentReplay(Order existing, PlaceOrderCommand command)
    {
        if (existing.MarketId != command.MarketId || existing.OutcomeId != command.OutcomeId ||
            existing.Side != command.Side || existing.TimeInForce != command.TimeInForce || existing.Source != command.Source ||
            existing.LimitPriceAtoms != command.LimitPriceAtoms || existing.Quantity != command.Quantity)
            throw new DomainException("Client order id is already used by a different order request.");
    }

    private Task<MarketCollateral?> LockCollateralAsync(Guid marketId, CancellationToken cancellationToken) => db.Database.IsNpgsql()
        ? db.MarketCollaterals.FromSqlInterpolated($"SELECT * FROM market_collateral WHERE \"MarketId\" = {marketId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken)
        : db.MarketCollaterals.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);

    private void AddJournal(LedgerJournalType type, Guid referenceId, string idempotencyKey, DateTimeOffset now, params (Guid AccountId, LedgerBucket Bucket, long Amount)[] entries)
    {
        var journal = LedgerJournal.Create(type, referenceId.ToString(), idempotencyKey, now);
        foreach (var entry in entries) journal.Add(entry.AccountId, entry.Bucket, entry.Amount);
        journal.EnsureBalanced(); db.LedgerJournals.Add(journal);
    }

    // The caller owns the market advisory lock. A multi-order operation must take the union once,
    // before its first cancel/placement, in the same order as a single trade on another market.
    internal static async Task LockMarketOrderWalletsAsync(PredictionMarketDbContext db, Guid marketId, Guid? accountId, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return;
        var ids = await db.Orders.AsNoTracking().Where(o => o.MarketId == marketId &&
                (o.Status == OrderStatus.Open || o.Status == OrderStatus.PartiallyFilled))
            .Select(o => o.AccountId).Distinct().ToListAsync(ct);
        var collateral = await db.MarketCollaterals.AsNoTracking().Where(c => c.MarketId == marketId)
            .Select(c => (Guid?)c.AccountId).SingleOrDefaultAsync(ct);
        if (collateral.HasValue) ids.Add(collateral.Value);
        if (accountId.HasValue) ids.Add(accountId.Value);
        ids.Add(WalletAccount.TradingFeeRevenueId);
        await LockWalletsAsync(db, ids.Distinct().ToArray(), ct);
    }

    internal static async Task<Dictionary<Guid, WalletAccount>> LockWalletsAsync(PredictionMarketDbContext db, Guid[] ids, CancellationToken cancellationToken, bool lockRows = true)
    {
        List<WalletAccount> rows;
        if (lockRows && db.Database.IsNpgsql())
        {
            var parameter = new NpgsqlParameter<Guid[]>("ids", ids);
            rows = await db.WalletAccounts.FromSqlRaw("SELECT * FROM wallet_accounts WHERE \"Id\" = ANY (@ids) ORDER BY \"Id\" FOR UPDATE", parameter)
                .ToListAsync(cancellationToken);
        }
        else
        {
            rows = await db.WalletAccounts.Where(x => ids.Contains(x.Id)).OrderBy(x => x.Id).ToListAsync(cancellationToken);
        }
        return rows.Concat(db.WalletAccounts.Local.Where(x => ids.Contains(x.Id))).DistinctBy(x => x.Id).ToDictionary(x => x.Id);
    }

    private async Task<Dictionary<(Guid AccountId, Guid OutcomeId), Position>> LockPositionsAsync(
        Guid[] outcomeIds,
        Guid[] accountIds,
        CancellationToken cancellationToken, bool lockRows = true)
    {
        List<Position> rows;
        if (lockRows && db.Database.IsNpgsql())
        {
            var outcomes = new NpgsqlParameter<Guid[]>("outcome_ids", outcomeIds);
            var accounts = new NpgsqlParameter<Guid[]>("account_ids", accountIds);
            rows = await db.Positions.FromSqlRaw("SELECT * FROM positions WHERE \"OutcomeId\" = ANY (@outcome_ids) AND \"AccountId\" = ANY (@account_ids) ORDER BY \"OutcomeId\", \"AccountId\" FOR UPDATE", outcomes, accounts)
                .ToListAsync(cancellationToken);
        }
        else
        {
            rows = await db.Positions.Where(x => outcomeIds.Contains(x.OutcomeId) && accountIds.Contains(x.AccountId))
                .OrderBy(x => x.OutcomeId).ThenBy(x => x.AccountId).ToListAsync(cancellationToken);
        }
        return rows.ToDictionary(x => (x.AccountId, x.OutcomeId));
    }

    private async Task<Dictionary<Guid, PredictionMarket.Domain.Identity.User>> LockUsersAsync(
        Guid[] userIds,
        CancellationToken cancellationToken, bool lockRows = true)
    {
        if (userIds.Length == 0) return [];
        List<PredictionMarket.Domain.Identity.User> rows;
        if (lockRows && db.Database.IsNpgsql())
        {
            var parameter = new NpgsqlParameter<Guid[]>("user_ids", userIds);
            rows = await db.Users.FromSqlRaw(TradingUsersLockSql, parameter).ToListAsync(cancellationToken);
        }
        else
        {
            rows = await db.Users.Where(x => userIds.Contains(x.Id)).OrderBy(x => x.Id).ToListAsync(cancellationToken);
        }
        return rows.ToDictionary(x => x.Id);
    }

    private async Task<PlaceOrderResult> ReadPlacementReceiptAsync(Order order, CancellationToken ct)
    {
        var fills = await db.Fills.AsNoTracking().Where(x => x.TakerOrderId == order.Id &&
            (x.BuyOrderId == order.Id || x.SellOrderId == order.Id)).ToListAsync(ct);
        var executions = ToFillResults(order, fills);
        var filled = executions.Sum(x => x.Quantity);
        var status = order.PlacementStatus ?? await LegacyPlacementStatusAsync(order, filled, ct);
        return new(order.Id, status, filled, order.Quantity - filled, order.SelfTradePrevented, executions);
    }

    private async Task<OrderStatus> LegacyPlacementStatusAsync(Order order, long filled, CancellationToken ct)
    {
        if (filled == order.Quantity) return OrderStatus.Filled;
        if (order.SelfTradePrevented || order.TimeInForce != OrderTimeInForce.GoodTillCancelled) return OrderStatus.Cancelled;
        var resting = filled > 0 ? OrderStatus.PartiallyFilled : OrderStatus.Open;
        if (order.Status != OrderStatus.Cancelled || order.FilledQuantity > filled) return resting;

        // Legacy GTCs could also be cancelled in the placing transaction. The first private order
        // event carries its committed status, even if a later cancellation shared the same timestamp.
        var messages = db.OutboxMessages.AsNoTracking().Where(x => x.Type == "user.order-changed" &&
            db.WalletAccounts.Any(w => w.Id == order.AccountId && w.OwnerUserId == x.UserId));
        if (db.Database.IsNpgsql())
        {
            var camelId = JsonSerializer.Serialize(new { id = order.Id });
            var pascalId = JsonSerializer.Serialize(new { order.Id });
            messages = messages.Where(x => EF.Functions.JsonContains(x.PayloadJson, camelId) || EF.Functions.JsonContains(x.PayloadJson, pascalId));
        }
        await foreach (var payload in messages.OrderBy(x => x.Sequence).Select(x => x.PayloadJson).AsAsyncEnumerable().WithCancellation(ct))
        {
            using var json = JsonDocument.Parse(payload);
            var root = json.RootElement;
            if ((root.TryGetProperty("id", out var id) || root.TryGetProperty("Id", out id)) && id.GetGuid() == order.Id &&
                (root.TryGetProperty("status", out var status) || root.TryGetProperty("Status", out status)))
                return Enum.Parse<OrderStatus>(status.GetString()!);
        }
        // Classic system quotes have no private user event. They can cancel their own remainder
        // only at creation. User orders written by the API always have the private event above.
        return order.ClosedAt == order.CreatedAt ? OrderStatus.Cancelled : resting;
    }

    private static PlaceOrderResult ToResult(Order order, IEnumerable<Fill> fills, bool selfTradePrevented) =>
        new(order.Id, order.Status, order.FilledQuantity, order.RemainingQuantity, selfTradePrevented, ToFillResults(order, fills));

    private static FillResult[] ToFillResults(Order order, IEnumerable<Fill> fills) =>
            fills.Where(fill => fill.Kind == FillKind.CompleteSetMint
                    ? fill.BuyOrderId == order.Id
                    : fill.BuyOrderId == order.Id || fill.SellOrderId == order.Id)
                .OrderBy(fill => fill.CreatedAt).ThenBy(fill => fill.MatchSequence).ThenBy(fill => fill.ExecutionIndex)
                .Select(x => new FillResult(x.Id, x.PriceAtoms, x.Quantity, x.GrossAtoms,
                    x.BuyOrderId == order.Id ? x.BuyerFeeAtoms : x.SellerFeeAtoms,
                    (x.BuyOrderId == order.Id ? x.BuyerAppliedFeeRate : x.SellerAppliedFeeRate)
                        ?? (order.Id == x.MakerOrderId ? x.MakerFeeRate : x.TakerFeeRate),
                    (x.BuyOrderId == order.Id ? x.BuyerFeeProfileId : x.SellerFeeProfileId) ?? x.FeeProfileId,
                    (x.BuyOrderId == order.Id ? x.BuyerFeeProfileRevision : x.SellerFeeProfileRevision) ?? x.FeeProfileRevision,
                    x.MakerFeeRate, x.TakerFeeRate)).ToArray();
}

public static class MarketTransactionLock
{
    public const string AdvisorySql = "SELECT pg_advisory_xact_lock(hashtextextended(@market_id, 0))";

    public static async Task AcquireAsync(
        PredictionMarketDbContext db,
        Guid marketId,
        CancellationToken cancellationToken)
    {
        if (!db.Database.IsNpgsql()) return;
        var transaction = db.Database.CurrentTransaction?.GetDbTransaction() as NpgsqlTransaction
            ?? throw new InvalidOperationException("A PostgreSQL transaction is required before taking a market lock.");
        await using var command = ((NpgsqlConnection)db.Database.GetDbConnection()).CreateCommand();
        command.Transaction = transaction;
        command.CommandText = AdvisorySql;
        command.Parameters.AddWithValue("market_id", marketId.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public static Task<Market?> LoadMarketAsync(
        PredictionMarketDbContext db,
        Guid marketId,
        CancellationToken cancellationToken) => db.Database.IsNpgsql()
        ? db.Markets.FromSqlInterpolated($"SELECT * FROM markets WHERE \"Id\" = {marketId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
        : db.Markets.SingleOrDefaultAsync(x => x.Id == marketId, cancellationToken);
}
