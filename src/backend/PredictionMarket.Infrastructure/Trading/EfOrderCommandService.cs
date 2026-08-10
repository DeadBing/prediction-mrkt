using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Trading;

internal sealed class EfOrderCommandService(PredictionMarketDbContext db, OrderMatchingEngine matcher, TimeProvider clock) : IOrderCommandService
{
    internal const string MarketAdvisoryLockSql = "SELECT pg_advisory_xact_lock(hashtextextended(@market_id, 0))";
    internal const string CancelOrderLockSql =
        "SELECT * FROM orders WHERE \"Id\" = {0} AND \"AccountId\" = {1} FOR UPDATE";
    internal const string TradingUsersLockSql =
        "SELECT * FROM users WHERE \"Id\" = ANY (@user_ids) ORDER BY \"Id\" FOR UPDATE";

    public async Task<PlaceOrderResult> PlaceAsync(PlaceOrderCommand command, CancellationToken cancellationToken = default)
    {
        _ = MarketConstants.Notional(command.LimitPriceAtoms, command.Quantity);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await AcquireMarketAdvisoryLockAsync(command.MarketId, cancellationToken);

        var market = await db.Markets.FromSqlInterpolated($"SELECT * FROM markets WHERE \"Id\" = {command.MarketId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken) ?? throw new DomainException("Market was not found.");
        var now = clock.GetUtcNow();
        if (market.Status != MarketStatus.Open || now < market.OpensAt || now >= market.ClosesAt) throw new DomainException("Market is not open for trading.");
        if (!await db.Outcomes.AnyAsync(x => x.Id == command.OutcomeId && x.MarketId == command.MarketId, cancellationToken)) throw new DomainException("Outcome does not belong to the market.");

        var existing = await db.Orders.SingleOrDefaultAsync(x => x.AccountId == command.AccountId && x.ClientOrderId == command.ClientOrderId, cancellationToken);
        if (existing is not null)
        {
            var previousFills = await db.Fills.AsNoTracking().Where(x => x.TakerOrderId == existing.Id).OrderBy(x => x.CreatedAt).ToListAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return ToResult(existing, previousFills, false);
        }

        var crossing = db.Orders.Where(x => x.MarketId == command.MarketId && x.OutcomeId == command.OutcomeId && x.Side != command.Side &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled));
        crossing = command.Side == OrderSide.Buy
            ? crossing.Where(x => x.LimitPriceAtoms <= command.LimitPriceAtoms).OrderBy(x => x.LimitPriceAtoms).ThenBy(x => x.BookSequence)
            : crossing.Where(x => x.LimitPriceAtoms >= command.LimitPriceAtoms).OrderByDescending(x => x.LimitPriceAtoms).ThenBy(x => x.BookSequence);
        var makers = await crossing.ToListAsync(cancellationToken);

        var accountIds = makers.Select(x => x.AccountId).Append(command.AccountId).Distinct().Order().ToArray();
        var wallets = await LockWalletsAsync(accountIds, cancellationToken);
        if (!wallets.TryGetValue(command.AccountId, out var takerWallet)) throw new DomainException("Trading account was not found.");
        var userIds = wallets.Values.Where(x => x.OwnerUserId.HasValue).Select(x => x.OwnerUserId!.Value).Distinct().Order().ToArray();
        var users = await LockUsersAsync(userIds, cancellationToken);
        if (users.Count != userIds.Length) throw new DomainException("A trading user was not found.");
        if (users.Values.Any(x => x.IsBlocked)) throw new DomainException("A blocked user cannot participate in a fill.");

        var positions = await LockPositionsAsync(command.OutcomeId, accountIds, cancellationToken);
        var order = Order.Create(command.AccountId, command.MarketId, command.OutcomeId, command.Side, command.TimeInForce,
            command.Source, command.LimitPriceAtoms, command.Quantity, command.ClientOrderId, checked(market.BookVersion + 1), now);

        if (command.Side == OrderSide.Buy)
        {
            var reservation = MarketConstants.Notional(command.LimitPriceAtoms, command.Quantity);
            takerWallet.Reserve(reservation, now);
            AddJournal(LedgerJournalType.OrderReserve, order.Id, $"reserve:{order.Id}", now,
                (takerWallet.Id, LedgerBucket.Available, -reservation), (takerWallet.Id, LedgerBucket.Reserved, reservation));
        }
        else
        {
            if (!positions.TryGetValue(command.AccountId, out var sellerPosition)) throw new DomainException("No outcome position is available to sell.");
            sellerPosition.Reserve(command.Quantity);
        }

        db.Orders.Add(order);
        var match = matcher.Match(order, makers, now);

        foreach (var fill in match.Fills)
        {
            var buyerOrder = fill.BuyOrderId == order.Id ? order : makers.Single(x => x.Id == fill.BuyOrderId);
            var buyerWallet = wallets[fill.BuyerAccountId];
            var sellerWallet = wallets[fill.SellerAccountId];
            var reservedForFill = MarketConstants.Notional(buyerOrder.LimitPriceAtoms, fill.Quantity);
            buyerWallet.ConsumeReserved(reservedForFill, now);
            sellerWallet.Credit(fill.GrossAtoms, now);
            var improvement = reservedForFill - fill.GrossAtoms;
            if (improvement > 0) buyerWallet.Credit(improvement, now);

            var sellerPosition = positions[fill.SellerAccountId];
            sellerPosition.SettleSale(fill.Quantity, fill.GrossAtoms);
            if (!positions.TryGetValue(fill.BuyerAccountId, out var buyerPosition))
            {
                buyerPosition = Position.Create(fill.BuyerAccountId, command.OutcomeId);
                positions.Add(fill.BuyerAccountId, buyerPosition); db.Positions.Add(buyerPosition);
            }
            buyerPosition.Acquire(fill.Quantity, fill.GrossAtoms);
            db.Fills.Add(fill);
            db.PositionMovements.Add(PositionMovement.Create(command.OutcomeId, fill.SellerAccountId, fill.BuyerAccountId,
                PositionMovementType.Trade, fill.Quantity, $"fill:{fill.Id}", now));

            var entries = new List<(Guid, LedgerBucket, long)>
            {
                (buyerWallet.Id, LedgerBucket.Reserved, -reservedForFill),
                (sellerWallet.Id, LedgerBucket.Available, fill.GrossAtoms)
            };
            if (improvement > 0) entries.Add((buyerWallet.Id, LedgerBucket.Available, improvement));
            AddJournal(LedgerJournalType.Fill, fill.Id, $"fill:{fill.Id}", now, entries.ToArray());
        }

        if (!order.IsOpen)
        {
            ReleaseRemainder(order, takerWallet, positions, now);
        }

        market.IncrementBookVersion(now);
        if (match.Fills.Count > 0)
            db.OutboxMessages.Add(CreateTradesOutboxMessage(
                order.MarketId, market.BookVersion, order.BookSequence, match.Fills, now));
        db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.book-changed", order.MarketId,
            JsonSerializer.Serialize(new { order.MarketId, order.OutcomeId, market.BookVersion }), now));
        var affectedOrders = makers.Where(x => match.Fills.Any(fill => fill.MakerOrderId == x.Id)).Append(order);
        foreach (var affected in affectedOrders.DistinctBy(x => x.Id))
            if (wallets[affected.AccountId].OwnerUserId is Guid ownerUserId)
                db.OutboxMessages.Add(OutboxMessage.CreateUser("user.order-changed", ownerUserId,
                    JsonSerializer.Serialize(new { affected.Id, affected.MarketId, affected.OutcomeId, Status = affected.Status.ToString(), affected.FilledQuantity, affected.RemainingQuantity }), now));
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return ToResult(order, match.Fills, match.SelfTradePrevented);
    }

    internal static OutboxMessage CreateTradesOutboxMessage(
        Guid marketId,
        long bookVersion,
        long matchSequence,
        IReadOnlyList<Fill> fills,
        DateTimeOffset now) =>
        OutboxMessage.CreateMarket("market.trades", marketId,
            JsonSerializer.Serialize(new
            {
                MarketId = marketId,
                BookVersion = bookVersion,
                Fills = fills.Select((fill, executionIndex) => new
                {
                    fill.Id,
                    fill.OutcomeId,
                    fill.PriceAtoms,
                    fill.Quantity,
                    fill.GrossAtoms,
                    fill.CreatedAt,
                    MatchSequence = matchSequence,
                    ExecutionIndex = executionIndex
                })
            }), now);

    public async Task<CancelOrderResult?> CancelAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default)
    {
        var marketId = await db.Orders.AsNoTracking().Where(x => x.Id == orderId && x.AccountId == accountId)
            .Select(x => (Guid?)x.MarketId).SingleOrDefaultAsync(cancellationToken);
        if (!marketId.HasValue) return null;

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await AcquireMarketAdvisoryLockAsync(marketId.Value, cancellationToken);
        var market = await db.Markets.FromSqlInterpolated($"SELECT * FROM markets WHERE \"Id\" = {marketId.Value} FOR UPDATE")
            .SingleAsync(cancellationToken);
        // The order must be loaded only after the market serialization point. A pre-lock tracked snapshot can
        // retain stale FilledQuantity after a concurrent fill and release another order's aggregate hold.
        var order = await db.Orders.FromSqlRaw(CancelOrderLockSql, orderId, accountId)
            .SingleOrDefaultAsync(cancellationToken);
        if (order is null) return null;
        var now = clock.GetUtcNow();
        var remaining = CancelLockedOrder(order, now);
        if (!remaining.HasValue)
        {
            await tx.CommitAsync(cancellationToken);
            return new CancelOrderResult(order.Id, order.Status, 0, 0);
        }

        var wallets = await LockWalletsAsync([accountId], cancellationToken);
        var positions = await LockPositionsAsync(order.OutcomeId, [accountId], cancellationToken);
        var releasedAtoms = order.Side == OrderSide.Buy ? MarketConstants.Notional(order.LimitPriceAtoms, remaining.Value) : 0;
        ReleaseRemainder(order, wallets[accountId], positions, now);
        market.IncrementBookVersion(now);
        db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.book-changed", order.MarketId,
            JsonSerializer.Serialize(new { order.MarketId, order.OutcomeId, market.BookVersion }), now));
        if (wallets[accountId].OwnerUserId is Guid ownerUserId)
            db.OutboxMessages.Add(OutboxMessage.CreateUser("user.order-cancelled", ownerUserId,
                JsonSerializer.Serialize(new { order.Id, order.MarketId, order.OutcomeId, Status = order.Status.ToString() }), now));
        await db.SaveChangesAsync(cancellationToken); await tx.CommitAsync(cancellationToken);
        return new CancelOrderResult(order.Id, order.Status, releasedAtoms, order.Side == OrderSide.Sell ? remaining.Value : 0);
    }

    internal static long? CancelLockedOrder(Order order, DateTimeOffset now)
    {
        if (!order.IsOpen) return null;
        var remaining = order.RemainingQuantity;
        order.Cancel(now);
        return remaining;
    }

    private async Task AcquireMarketAdvisoryLockAsync(Guid marketId, CancellationToken cancellationToken)
    {
        if (!db.Database.IsNpgsql()) return;
        var transaction = db.Database.CurrentTransaction?.GetDbTransaction() as NpgsqlTransaction
            ?? throw new InvalidOperationException("A PostgreSQL transaction is required before taking a market lock.");
        await using var command = ((NpgsqlConnection)db.Database.GetDbConnection()).CreateCommand();
        command.Transaction = transaction;
        command.CommandText = MarketAdvisoryLockSql;
        command.Parameters.AddWithValue("market_id", marketId.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private void ReleaseRemainder(Order order, WalletAccount wallet, Dictionary<Guid, Position> positions, DateTimeOffset now)
    {
        if (order.RemainingQuantity <= 0) return;
        if (order.Side == OrderSide.Buy)
        {
            var amount = MarketConstants.Notional(order.LimitPriceAtoms, order.RemainingQuantity);
            wallet.Release(amount, now);
            AddJournal(LedgerJournalType.OrderRelease, order.Id, $"release:{order.Id}", now,
                (wallet.Id, LedgerBucket.Reserved, -amount), (wallet.Id, LedgerBucket.Available, amount));
        }
        else
        {
            positions[order.AccountId].Release(order.RemainingQuantity);
        }
    }

    private void AddJournal(LedgerJournalType type, Guid referenceId, string idempotencyKey, DateTimeOffset now, params (Guid AccountId, LedgerBucket Bucket, long Amount)[] entries)
    {
        var journal = LedgerJournal.Create(type, referenceId.ToString(), idempotencyKey, now);
        foreach (var entry in entries) journal.Add(entry.AccountId, entry.Bucket, entry.Amount);
        journal.EnsureBalanced(); db.LedgerJournals.Add(journal);
    }

    private async Task<Dictionary<Guid, WalletAccount>> LockWalletsAsync(Guid[] ids, CancellationToken cancellationToken)
    {
        var parameter = new NpgsqlParameter<Guid[]>("ids", ids);
        var rows = await db.WalletAccounts.FromSqlRaw("SELECT * FROM wallet_accounts WHERE \"Id\" = ANY (@ids) ORDER BY \"Id\" FOR UPDATE", parameter).ToListAsync(cancellationToken);
        return rows.ToDictionary(x => x.Id);
    }

    private async Task<Dictionary<Guid, Position>> LockPositionsAsync(Guid outcomeId, Guid[] accountIds, CancellationToken cancellationToken)
    {
        var outcome = new NpgsqlParameter<Guid>("outcome_id", outcomeId);
        var accounts = new NpgsqlParameter<Guid[]>("account_ids", accountIds);
        var rows = await db.Positions.FromSqlRaw("SELECT * FROM positions WHERE \"OutcomeId\" = @outcome_id AND \"AccountId\" = ANY (@account_ids) ORDER BY \"AccountId\" FOR UPDATE", outcome, accounts).ToListAsync(cancellationToken);
        return rows.ToDictionary(x => x.AccountId);
    }

    private async Task<Dictionary<Guid, PredictionMarket.Domain.Identity.User>> LockUsersAsync(
        Guid[] userIds,
        CancellationToken cancellationToken)
    {
        if (userIds.Length == 0) return [];
        List<PredictionMarket.Domain.Identity.User> rows;
        if (db.Database.IsNpgsql())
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

    private static PlaceOrderResult ToResult(Order order, IEnumerable<Fill> fills, bool selfTradePrevented) =>
        new(order.Id, order.Status, order.FilledQuantity, order.RemainingQuantity, selfTradePrevented,
            fills.Select(x => new FillResult(x.Id, x.PriceAtoms, x.Quantity, x.GrossAtoms)).ToArray());
}
