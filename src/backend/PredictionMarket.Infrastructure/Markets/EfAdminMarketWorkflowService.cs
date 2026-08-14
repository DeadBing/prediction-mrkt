using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using PredictionMarket.Application;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Markets;

public sealed class EfAdminMarketWorkflowService(
    PredictionMarketDbContext db,
    IOrderCommandService commands) : IAdminMarketWorkflowService
{
    public async Task<AdminWorkflowFailure?> GuardLifecycleAsync(
        Guid marketId,
        string action,
        CancellationToken cancellationToken = default)
    {
        var actionKey = action.Trim().ToLowerInvariant();
        if (actionKey is not ("schedule" or "open" or "suspend" or "resume" or "close")) return null;
        if (await db.EconomicReleaseMarkets.AsNoTracking()
                .AnyAsync(link => link.MarketId == marketId, cancellationToken))
        {
            return new AdminWorkflowFailure(409, "economic_release_group_lifecycle_required",
                "Рынками экономического релиза можно управлять только целой группой из трёх вариантов.");
        }

        if (await IsNaturalMarketAsync(marketId, cancellationToken))
        {
            return new AdminWorkflowFailure(409, "natural_market_lifecycle_automation_only",
                "Жизненным циклом природного рынка управляет только автоматика; наблюдение идёт до конца периода.");
        }

        return null;
    }

    public async Task<AdminWorkflowResult<AdminMarketHaltResult>> HaltAsync(
        Guid marketId,
        string action,
        Guid actorId,
        string reason,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var actionKey = action.Trim().ToLowerInvariant();
        if (actionKey is not ("suspend" or "resume"))
            return Fail<AdminMarketHaltResult>(400, "unknown_lifecycle_action");

        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
            var market = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken);
            if (market is null) return await CommitAsync(transaction, NotFound<AdminMarketHaltResult>(), cancellationToken);
            var lifecycleGuard = await GuardLinkedMarketAsync(market.Id, cancellationToken);
            if (lifecycleGuard is not null)
                return await CommitAsync(transaction, AdminWorkflowResult<AdminMarketHaltResult>.Fail(lifecycleGuard), cancellationToken);

            var beforeStatus = market.Status;
            var changed = true;
            if (actionKey == "suspend")
            {
                if (market.Status == MarketStatus.Suspended) changed = false;
                else if (market.Status != MarketStatus.Open)
                    return await CommitAsync(transaction, Fail<AdminMarketHaltResult>(409, "market_cannot_suspend"), cancellationToken);
                else market.Suspend(now);
            }
            else
            {
                if (market.Status == MarketStatus.Open) changed = false;
                else if (market.Status != MarketStatus.Suspended || now >= market.ClosesAt)
                    return await CommitAsync(transaction, Fail<AdminMarketHaltResult>(409, "market_cannot_resume"), cancellationToken);
                else market.Resume(now);
            }

            if (changed)
                db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.lifecycle-changed", market.Id,
                    RealtimePayloadJson.Serialize(new { MarketId = market.Id, Status = market.Status.ToString(), Action = actionKey }), now));
            db.OutboxMessages.Add(AdminActionAudit.MarketLifecycle(actorId, market.Id, actionKey, beforeStatus, market.Status, reason, now));
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return AdminWorkflowResult<AdminMarketHaltResult>.Ok(new AdminMarketHaltResult(market.Id, market.Status));
        }
        catch
        {
            if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    public async Task<AdminWorkflowResult<AdminMarketCloseResult>> CloseAsync(
        Guid marketId,
        Guid actorId,
        string reason,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        db.ChangeTracker.Clear();
        await using var transition = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        var market = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
            ?? throw new DomainException("Market was not found.");
        var linkedGuard = await GuardLinkedMarketAsync(market.Id, cancellationToken);
        if (linkedGuard is not null)
        {
            if (transition is not null) await transition.CommitAsync(cancellationToken);
            return AdminWorkflowResult<AdminMarketCloseResult>.Fail(linkedGuard);
        }

        var beforeStatus = market.Status;
        if ((market.Status is MarketStatus.Open or MarketStatus.Suspended or MarketStatus.Closing) &&
            market.ExpectedResolutionAt is { } expectedResolutionAt && now < expectedResolutionAt)
        {
            if (transition is not null) await transition.CommitAsync(cancellationToken);
            return AdminWorkflowResult<AdminMarketCloseResult>.Ok(
                new AdminMarketCloseResult(marketId, market.Status, false, 0, expectedResolutionAt));
        }
        if (market.Status is MarketStatus.Closed or MarketStatus.Resolving or MarketStatus.Settling or MarketStatus.Settled or MarketStatus.Cancelled)
        {
            db.OutboxMessages.Add(AdminActionAudit.MarketLifecycle(
                actorId, marketId, "close", beforeStatus, market.Status, reason, now));
            await db.SaveChangesAsync(cancellationToken);
            if (transition is not null) await transition.CommitAsync(cancellationToken);
            return AdminWorkflowResult<AdminMarketCloseResult>.Ok(
                new AdminMarketCloseResult(marketId, market.Status, false, 0, null));
        }
        if (market.Status is MarketStatus.Open or MarketStatus.Suspended) market.BeginClosing(now);
        else if (market.Status != MarketStatus.Closing) throw new DomainException("Market is not tradeable.");

        await db.SaveChangesAsync(cancellationToken);
        var openOrders = await db.Orders.AsNoTracking()
            .Where(x => x.MarketId == marketId && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled))
            .OrderBy(x => x.BookSequence).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.AccountId })
            .ToListAsync(cancellationToken);
        if (transition is not null) await transition.CommitAsync(cancellationToken);

        foreach (var order in openOrders) await commands.ExpireAsync(order.AccountId, order.Id, cancellationToken);

        db.ChangeTracker.Clear();
        await using var completion = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        market = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
            ?? throw new DomainException("Market was not found.");
        if (await db.Orders.AsNoTracking().AnyAsync(x => x.MarketId == marketId &&
                (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled), cancellationToken))
            throw new DomainException("Open orders remain after market-close expiration.");

        var changed = false;
        if (market.Status == MarketStatus.Closing)
        {
            market.CompleteClosing(now);
            changed = true;
            db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.lifecycle-changed", market.Id,
                RealtimePayloadJson.Serialize(new
                {
                    MarketId = market.Id,
                    Status = market.Status.ToString(),
                    Action = "close",
                    ExpiredOrders = openOrders.Count
                }), now));
        }
        else if (market.Status is not (MarketStatus.Closed or MarketStatus.Resolving or MarketStatus.Settling or MarketStatus.Settled or MarketStatus.Cancelled))
        {
            throw new DomainException("Market is not closing.");
        }

        db.OutboxMessages.Add(AdminActionAudit.MarketLifecycle(
            actorId, marketId, "close", beforeStatus, market.Status, reason, now));
        await db.SaveChangesAsync(cancellationToken);
        if (completion is not null) await completion.CommitAsync(cancellationToken);
        return AdminWorkflowResult<AdminMarketCloseResult>.Ok(
            new AdminMarketCloseResult(marketId, market.Status, changed, openOrders.Count, null));
    }

    public async Task<AdminWorkflowResult<AdminResolutionPreviewResult>> PreviewResolutionAsync(
        ProposeManualResolutionCommand command,
        CancellationToken cancellationToken = default)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            await MarketTransactionLock.AcquireAsync(db, command.MarketId, cancellationToken);
            var market = await MarketTransactionLock.LoadMarketAsync(db, command.MarketId, cancellationToken);
            if (market is null)
                return await CommitAsync(transaction, NotFound<AdminResolutionPreviewResult>(), cancellationToken);
            await db.Entry(market).Collection(x => x.Outcomes).LoadAsync(cancellationToken);
            if (market.Status != MarketStatus.Closed)
                return await CommitAsync(transaction, Fail<AdminResolutionPreviewResult>(409, "market_must_be_closed"), cancellationToken);
            if (ExpectedResolutionIsPending(market, command.Now, out var expectedResolutionAt))
                return await CommitAsync(transaction, AdminWorkflowResult<AdminResolutionPreviewResult>.Fail(
                    new AdminWorkflowFailure(409, "resolution_not_due", ExpectedResolutionAt: expectedResolutionAt)), cancellationToken);
            // An economic release resolves its three variant markets in one transaction so exactly one pays out.
            // Resolving a single variant by hand would settle it while its siblings stay closed.
            if (await db.EconomicReleaseMarkets.AnyAsync(x => x.MarketId == command.MarketId, cancellationToken))
                return await CommitAsync(transaction, AdminWorkflowResult<AdminResolutionPreviewResult>.Fail(
                    new AdminWorkflowFailure(409, "economic_release_group_resolution_required",
                        "Рынок экономического релиза разрешается только целой группой из трёх вариантов.")), cancellationToken);
            if (await IsNaturalMarketAsync(command.MarketId, cancellationToken))
                return await CommitAsync(transaction, AdminWorkflowResult<AdminResolutionPreviewResult>.Fail(
                    new AdminWorkflowFailure(409, "natural_market_resolution_automation_only",
                        "Природный рынок разрешается только автоматикой по подтверждённым данным источника.")), cancellationToken);
            if (await db.MarketResolutions.AnyAsync(x => x.MarketId == command.MarketId, cancellationToken))
                return await CommitAsync(transaction, Fail<AdminResolutionPreviewResult>(409, "resolution_already_exists"), cancellationToken);
            if (!command.Void && (command.WinningOutcomeId is null || market.Outcomes.All(x => x.Id != command.WinningOutcomeId)))
                return await CommitAsync(transaction, Fail<AdminResolutionPreviewResult>(400, "invalid_winner"), cancellationToken);

            var resolution = MarketResolution.Propose(command.MarketId, command.Void ? ResolutionMethod.Void : ResolutionMethod.Manual,
                command.Void ? null : command.WinningOutcomeId, command.ProposingAdminId, command.EvidenceJson, command.SourceUrl, command.Now);
            if (command.Void)
            {
                var sorted = market.Outcomes.OrderBy(x => x.SortOrder).ToArray();
                var each = MarketConstants.PayoutAtoms / sorted.Length;
                var remainder = MarketConstants.PayoutAtoms % sorted.Length;
                for (var index = 0; index < sorted.Length; index++)
                    resolution.AddPayout(sorted[index].Id, each + (index < remainder ? 1 : 0));
            }
            else
            {
                foreach (var outcome in market.Outcomes)
                    resolution.AddPayout(outcome.Id, outcome.Id == command.WinningOutcomeId ? MarketConstants.PayoutAtoms : 0);
            }

            db.MarketResolutions.Add(resolution);
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return AdminWorkflowResult<AdminResolutionPreviewResult>.Ok(ToPreview(resolution));
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            return Fail<AdminResolutionPreviewResult>(409, "resolution_already_exists");
        }
        catch
        {
            if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    public async Task<AdminWorkflowResult<AdminResolutionConfirmResult>> ConfirmResolutionAsync(
        Guid resolutionId,
        Guid confirmingAdminId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        db.ChangeTracker.Clear();
        var marketId = await db.MarketResolutions.AsNoTracking()
            .Where(x => x.Id == resolutionId)
            .Select(x => (Guid?)x.MarketId)
            .SingleOrDefaultAsync(cancellationToken);
        if (!marketId.HasValue) return NotFound<AdminResolutionConfirmResult>();

        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            await MarketTransactionLock.AcquireAsync(db, marketId.Value, cancellationToken);
            var market = await MarketTransactionLock.LoadMarketAsync(db, marketId.Value, cancellationToken)
                ?? throw new DomainException("Market was not found.");
            var resolution = await LoadResolutionForUpdateAsync(resolutionId, cancellationToken);
            if (resolution is null)
                return await CommitAsync(transaction, NotFound<AdminResolutionConfirmResult>(), cancellationToken);
            await db.Entry(resolution).Collection(x => x.Payouts).LoadAsync(cancellationToken);
            if (resolution.Status == ResolutionStatus.Confirmed)
            {
                if (market.Status == MarketStatus.Closed) market.BeginResolving(now);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return AdminWorkflowResult<AdminResolutionConfirmResult>.Ok(
                    new AdminResolutionConfirmResult(resolution.Id, resolution.Status, market.Status));
            }

            if (resolution.ProposedByUserId == confirmingAdminId)
                return await CommitAsync(transaction, AdminWorkflowResult<AdminResolutionConfirmResult>.Fail(
                    new AdminWorkflowFailure(409, "second_admin_required",
                        "Автор предварительного решения не может подтвердить его самостоятельно.")), cancellationToken);
            if (ExpectedResolutionIsPending(market, now, out var expectedResolutionAt))
                return await CommitAsync(transaction, AdminWorkflowResult<AdminResolutionConfirmResult>.Fail(
                    new AdminWorkflowFailure(409, "resolution_not_due", ExpectedResolutionAt: expectedResolutionAt)), cancellationToken);
            // Guarded here too: a proposal that predates this rule must not be confirmable into a half-resolved group.
            if (await db.EconomicReleaseMarkets.AnyAsync(x => x.MarketId == market.Id, cancellationToken))
                return await CommitAsync(transaction, AdminWorkflowResult<AdminResolutionConfirmResult>.Fail(
                    new AdminWorkflowFailure(409, "economic_release_group_resolution_required",
                        "Рынок экономического релиза разрешается только целой группой из трёх вариантов.")), cancellationToken);
            if (await IsNaturalMarketAsync(market.Id, cancellationToken))
                return await CommitAsync(transaction, AdminWorkflowResult<AdminResolutionConfirmResult>.Fail(
                    new AdminWorkflowFailure(409, "natural_market_resolution_automation_only",
                        "Природный рынок разрешается только автоматикой по подтверждённым данным источника.")), cancellationToken);

            if (resolution.Status != ResolutionStatus.Proposed)
                return await CommitAsync(transaction, Fail<AdminResolutionConfirmResult>(409, "resolution_not_proposed"), cancellationToken);

            resolution.Confirm(now);
            market.BeginResolving(now);
            db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.resolution-confirmed", market.Id,
                RealtimePayloadJson.Serialize(new { MarketId = market.Id, ResolutionId = resolution.Id, ConfirmedByUserId = confirmingAdminId }), now));
            db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.resolution-confirmed",
                JsonSerializer.Serialize(new { MarketId = market.Id, ResolutionId = resolution.Id, ActorUserId = confirmingAdminId, ProposedByUserId = resolution.ProposedByUserId }), now));
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return AdminWorkflowResult<AdminResolutionConfirmResult>.Ok(
                new AdminResolutionConfirmResult(resolution.Id, resolution.Status, market.Status));
        }
        catch
        {
            if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    /// <summary>
    /// Recheck containment under the market lock. The HTTP adapter also rejects these markets before the command,
    /// but halt/close must not mutate if a concurrent link appears or the unlocked pre-check is skipped.
    /// </summary>
    private async Task<AdminWorkflowFailure?> GuardLinkedMarketAsync(Guid marketId, CancellationToken cancellationToken)
    {
        if (await db.EconomicReleaseMarkets.AnyAsync(x => x.MarketId == marketId, cancellationToken))
            return new AdminWorkflowFailure(409, "economic_release_group_lifecycle_required",
                "Рынками экономического релиза можно управлять только целой группой из трёх вариантов.");
        if (await IsNaturalMarketAsync(marketId, cancellationToken))
            return new AdminWorkflowFailure(409, "natural_market_lifecycle_automation_only",
                "Жизненным циклом природного рынка управляет только автоматика; наблюдение идёт до конца периода.");
        return null;
    }

    private async Task<bool> IsNaturalMarketAsync(Guid marketId, CancellationToken cancellationToken) =>
        await db.NaturalEarthquakeMarkets.AsNoTracking().AnyAsync(link => link.MarketId == marketId, cancellationToken) ||
        await db.NaturalWeatherMarkets.AsNoTracking().AnyAsync(link => link.MarketId == marketId, cancellationToken);

    private Task<MarketResolution?> LoadResolutionForUpdateAsync(Guid resolutionId, CancellationToken cancellationToken) =>
        db.Database.IsNpgsql()
            ? db.MarketResolutions.FromSqlInterpolated($"SELECT * FROM market_resolutions WHERE \"Id\" = {resolutionId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken)
            : db.MarketResolutions.SingleOrDefaultAsync(x => x.Id == resolutionId, cancellationToken);

    private static bool ExpectedResolutionIsPending(Market market, DateTimeOffset now, out DateTimeOffset? expectedResolutionAt)
    {
        expectedResolutionAt = market.ExpectedResolutionAt;
        return expectedResolutionAt.HasValue && now < expectedResolutionAt.Value;
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException postgres && postgres.SqlState == PostgresErrorCodes.UniqueViolation;

    private static AdminResolutionPreviewResult ToPreview(MarketResolution resolution) =>
        new(resolution.Id, resolution.Status, resolution.Payouts
            .Select(payout => new AdminResolutionPayoutResult(payout.Id, payout.ResolutionId, payout.OutcomeId, payout.PayoutAtoms))
            .ToArray());

    private static AdminWorkflowResult<T> Fail<T>(int statusCode, string error) =>
        AdminWorkflowResult<T>.Fail(new AdminWorkflowFailure(statusCode, error));

    private static AdminWorkflowResult<T> NotFound<T>() =>
        AdminWorkflowResult<T>.Fail(new AdminWorkflowFailure(404, "not_found"));

    private static async Task<AdminWorkflowResult<T>> CommitAsync<T>(
        IDbContextTransaction? transaction,
        AdminWorkflowResult<T> result,
        CancellationToken cancellationToken)
    {
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
