using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Administration;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;
using PredictionMarket.Infrastructure.Safety;

namespace PredictionMarket.Infrastructure.Resolution;

public static class DisputeWorkflowErrors
{
    public const string InvalidRequest = "invalid_dispute_request";
    public const string InvalidReason = "invalid_dispute_reason";
    public const string InvalidDecision = "invalid_dispute_decision";
    public const string MarketNotFound = "market_not_found";
    public const string MarketNotResolving = "market_not_resolving";
    public const string MarketCloseSnapshotUnavailable = "market_close_snapshot_unavailable";
    public const string ResolutionNotConfirmed = "resolution_not_confirmed";
    public const string ResolutionChanged = "resolution_changed";
    public const string ChallengeWindowClosed = "challenge_window_closed";
    public const string UserNotFound = "user_not_found";
    public const string UserBlocked = "user_blocked";
    public const string WalletNotFound = "wallet_not_found";
    public const string PositivePositionRequired = "positive_position_required";
    public const string ExposureOverflow = "dispute_exposure_overflow";
    public const string InsufficientBondBalance = "insufficient_bond_balance";
    public const string DisputeAlreadySubmitted = "dispute_already_submitted";
    public const string ClientRequestConflict = "client_request_conflict";
    public const string DisputeNotFound = "dispute_not_found";
    public const string DisputeAlreadyDecided = "dispute_already_decided";
    public const string AdminRequired = "admin_required";
    public const string AdminDecisionConflict = "admin_decision_conflict";
    public const string BondReserveInconsistent = "bond_reserve_inconsistent";
    public const string TreasuryConfigurationInvalid = "treasury_configuration_invalid";
}

public sealed class DisputeWorkflowException(string code, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string Code { get; } = code;
}

public sealed class EfDisputeWorkflowService(
    PredictionMarketDbContext db,
    TimeProvider clock) : IDisputeWorkflowService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<DisputeEligibilityResult> GetEligibilityAsync(
        Guid userId,
        Guid marketId,
        CancellationToken cancellationToken = default)
    {
        RequireId(userId);
        RequireId(marketId);

        var market = await db.Set<Market>().AsNoTracking()
            .Where(x => x.Id == marketId)
            .Select(x => new MarketSnapshot(x.Id, x.EventId, x.Template, x.Status, x.TradingEndedAt))
            .SingleOrDefaultAsync(cancellationToken);
        if (market is null)
            return Ineligible(marketId, DisputeWorkflowErrors.MarketNotFound);

        var groupCanBeDisputed = true;
        if (market.Template is MarketTemplate.EconomicRelease or MarketTemplate.FootballMatch)
        {
            try
            {
                var scopeMarketIds = await GroupedMarketTransactionLock.LoadScopeMarketIdsAsync(
                    db, marketId, cancellationToken);
                var expected = market.Template == MarketTemplate.FootballMatch
                    ? Enum.GetValues<FootballMatchWinner>().Length
                    : Enum.GetValues<EconomicReleaseVariant>().Length;
                var statuses = await db.Set<Market>().AsNoTracking().Where(x => scopeMarketIds.Contains(x.Id))
                    .Select(x => x.Status).ToArrayAsync(cancellationToken);
                groupCanBeDisputed = scopeMarketIds.Count == expected && statuses.Length == expected &&
                    statuses.All(status => IsDisputableGroupStatus(market.Template, status));
            }
            catch (DomainException)
            {
                groupCanBeDisputed = false;
            }
        }

        var resolution = await LoadActiveConfirmedResolutionAsync(marketId, false, cancellationToken);
        if (resolution is null)
            return Ineligible(marketId, DisputeWorkflowErrors.ResolutionNotConfirmed);

        var challengeEndsAt = resolution.ChallengeEndsAt;
        var user = await db.Set<User>().AsNoTracking()
            .Where(x => x.Id == userId)
            .Select(x => new UserSnapshot(x.IsBlocked))
            .SingleOrDefaultAsync(cancellationToken);
        var account = await db.Set<WalletAccount>().AsNoTracking()
            .Where(x => x.OwnerUserId == userId && x.Kind == WalletAccountKind.User)
            .Select(x => new AccountSnapshot(x.Id, x.AvailableAtoms))
            .SingleOrDefaultAsync(cancellationToken);
        var existingDisputeId = await db.Set<MarketDispute>().AsNoTracking()
            .Where(x => x.EventId == market.EventId && x.SubmittedByUserId == userId)
            .Select(x => (Guid?)x.Id)
            .SingleOrDefaultAsync(cancellationToken);

        var positions = account is null
            ? []
            : await LoadPositivePositionsAsync(account.Id, marketId, false, cancellationToken);
        var (eligibleQuantity, exposureAtoms) = CalculateEligibility(positions);
        var bondAtoms = exposureAtoms > 0 ? MarketDisputeBond.Calculate(exposureAtoms) : 0;
        var availableAtoms = account is null ? 0 : account.AvailableAtoms - await DeferredBondAtomsAsync(account.Id, cancellationToken);

        string? reason = null;
        if (market.Status != MarketStatus.Resolving || !groupCanBeDisputed)
            reason = DisputeWorkflowErrors.MarketNotResolving;
        else if (market.TradingEndedAt is null) reason = DisputeWorkflowErrors.MarketCloseSnapshotUnavailable;
        else if (clock.GetUtcNow() >= challengeEndsAt) reason = DisputeWorkflowErrors.ChallengeWindowClosed;
        else if (user is null) reason = DisputeWorkflowErrors.UserNotFound;
        else if (user.IsBlocked) reason = DisputeWorkflowErrors.UserBlocked;
        else if (account is null) reason = DisputeWorkflowErrors.WalletNotFound;
        else if (existingDisputeId.HasValue) reason = DisputeWorkflowErrors.DisputeAlreadySubmitted;
        else if (eligibleQuantity <= 0) reason = DisputeWorkflowErrors.PositivePositionRequired;
        else if (availableAtoms < bondAtoms) reason = DisputeWorkflowErrors.InsufficientBondBalance;

        return new DisputeEligibilityResult(
            marketId,
            resolution.Id,
            reason is null,
            reason,
            challengeEndsAt,
            eligibleQuantity,
            exposureAtoms,
            bondAtoms,
            availableAtoms,
            existingDisputeId);
    }

    public async Task<MarketDisputeResult> SubmitAsync(
        SubmitMarketDisputeCommand command,
        CancellationToken cancellationToken = default)
    {
        RequireId(command.UserId);
        RequireId(command.MarketId);
        RequireId(command.ResolutionId);
        RequireId(command.ClientRequestId);
        var normalizedReason = NormalizeReason(command.Reason, MarketDispute.MaximumReasonLength,
            DisputeWorkflowErrors.InvalidReason, "A meaningful dispute reason is required.");

        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        var operational = await PlatformSafetyGate.CanProvisionAsync(db, cancellationToken);
        var marketScope = await AcquireMarketScopeAsync(command.MarketId, cancellationToken);
        var market = marketScope?.TargetMarket
            ?? throw Error(DisputeWorkflowErrors.MarketNotFound, "Market was not found.");

        var replay = await db.Set<MarketDispute>().SingleOrDefaultAsync(
            x => x.SubmittedByUserId == command.UserId && x.ClientRequestId == command.ClientRequestId,
            cancellationToken);
        if (replay is not null)
        {
            if (replay.MarketId != command.MarketId || replay.ResolutionId != command.ResolutionId ||
                !string.Equals(replay.Reason, normalizedReason, StringComparison.Ordinal))
                throw Error(DisputeWorkflowErrors.ClientRequestConflict,
                    "Client request id is already used by a different dispute request.");
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return ToResult(replay);
        }

        if (marketScope.IsGroup &&
            marketScope.Markets.Any(sibling => !IsDisputableGroupStatus(market.Template, sibling.Status)))
            throw Error(DisputeWorkflowErrors.MarketNotResolving,
                market.Template == MarketTemplate.FootballMatch
                    ? "Each football-match sibling must be resolving or have a terminal payout to submit a dispute."
                    : "Every market in the economic-release group must remain resolving to submit a dispute.");

        if (market.Status != MarketStatus.Resolving)
            throw Error(DisputeWorkflowErrors.MarketNotResolving, "Only a resolving market can be disputed.");
        if (market.TradingEndedAt is null)
            throw Error(DisputeWorkflowErrors.MarketCloseSnapshotUnavailable,
                "The market close snapshot is unavailable.");

        var resolution = await LoadActiveConfirmedResolutionAsync(command.MarketId, true, cancellationToken)
            ?? throw Error(DisputeWorkflowErrors.ResolutionNotConfirmed,
                "The market does not have an active confirmed resolution.");
        if (resolution.Id != command.ResolutionId)
            throw Error(DisputeWorkflowErrors.ResolutionChanged,
                "The active confirmed resolution changed; refresh eligibility before submitting.");

        var now = clock.GetUtcNow();
        if (now >= resolution.ChallengeEndsAt)
            throw Error(DisputeWorkflowErrors.ChallengeWindowClosed,
                "The resolution challenge window is closed.");

        if (await db.Set<MarketDispute>().AnyAsync(
                x => x.EventId == market.EventId && x.SubmittedByUserId == command.UserId,
                cancellationToken))
            throw Error(DisputeWorkflowErrors.DisputeAlreadySubmitted,
                "This user has already submitted a dispute for the event.");

        var walletId = await db.Set<WalletAccount>().AsNoTracking()
            .Where(x => x.OwnerUserId == command.UserId && x.Kind == WalletAccountKind.User)
            .Select(x => (Guid?)x.Id)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw Error(DisputeWorkflowErrors.WalletNotFound, "User wallet was not found.");
        var wallets = await LockWalletsAsync([walletId], cancellationToken);
        var wallet = wallets.GetValueOrDefault(walletId)
            ?? throw Error(DisputeWorkflowErrors.WalletNotFound, "User wallet was not found.");
        var user = await LockUserAsync(command.UserId, cancellationToken)
            ?? throw Error(DisputeWorkflowErrors.UserNotFound, "User was not found.");
        if (user.IsBlocked)
            throw Error(DisputeWorkflowErrors.UserBlocked, "A blocked user cannot submit a dispute.");

        var positions = await LoadPositivePositionsAsync(wallet.Id, market.Id, true, cancellationToken);
        var (eligibleQuantity, exposureAtoms) = CalculateEligibility(positions);
        if (eligibleQuantity <= 0)
            throw Error(DisputeWorkflowErrors.PositivePositionRequired,
                "A positive position at market close is required to dispute a resolution.");
        var bondAtoms = MarketDisputeBond.Calculate(exposureAtoms);
        if (wallet.AvailableAtoms - await DeferredBondAtomsAsync(wallet.Id, cancellationToken) < bondAtoms)
            throw Error(DisputeWorkflowErrors.InsufficientBondBalance,
                "Available VUSD balance is insufficient for the dispute bond.");

        var snapshotJson = JsonSerializer.Serialize(new
        {
            snapshotVersion = 1,
            marketId = market.Id,
            eventId = market.EventId,
            resolutionId = resolution.Id,
            baselineResolutionId = resolution.BaselineResolutionId,
            tradingEndedAt = market.TradingEndedAt,
            capturedAt = now,
            eligibleQuantityAtClose = eligibleQuantity,
            exposureAtomsAtClose = exposureAtoms,
            bondAtoms,
            positions = positions.Select(x => new
            {
                outcomeId = x.OutcomeId,
                quantity = x.Quantity,
                reservedQuantity = x.ReservedQuantity,
                costBasisAtoms = x.CostBasisAtoms
            })
        }, JsonOptions);

        MarketDispute dispute;
        try
        {
            dispute = MarketDispute.Submit(
                market.EventId,
                market.Id,
                resolution.Id,
                command.UserId,
                wallet.Id,
                command.ClientRequestId,
                normalizedReason,
                eligibleQuantity,
                exposureAtoms,
                snapshotJson,
                now,
                resolution.ChallengeEndsAt);
            if (operational) ReserveBond(db, dispute, wallet, now);
            else dispute.DeferBond();
        }
        catch (DomainException exception)
        {
            throw Error(DisputeWorkflowErrors.InvalidRequest, exception.Message, exception);
        }

        db.Set<MarketDispute>().Add(dispute);
        AddSubmissionOutbox(dispute, now);
        NotifyDisputeSiblings(marketScope, dispute, now);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, "EventId_SubmittedByUserId"))
        {
            throw Error(DisputeWorkflowErrors.DisputeAlreadySubmitted,
                "This user has already submitted a dispute for the event.", exception);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, "SubmittedByUserId_ClientRequestId"))
        {
            throw Error(DisputeWorkflowErrors.ClientRequestConflict,
                "Client request id is already used by another dispute request.", exception);
        }

        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return ToResult(dispute);
    }

    public async Task<MarketDisputeResult> DecideAsync(
        DecideMarketDisputeCommand command,
        CancellationToken cancellationToken = default)
    {
        RequireId(command.DisputeId);
        RequireId(command.AdminUserId);
        if (command.Decision is not (DisputeDecisionKind.Accept or DisputeDecisionKind.Reject))
            throw Error(DisputeWorkflowErrors.InvalidDecision, "Dispute decision is invalid.");
        var normalizedReason = NormalizeReason(command.Reason, DisputeDecision.MaximumReasonLength,
            DisputeWorkflowErrors.InvalidReason, "A meaningful decision reason is required.");

        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        var operational = await PlatformSafetyGate.CanProvisionAsync(db, cancellationToken);
        var marketId = await db.Set<MarketDispute>().AsNoTracking()
            .Where(x => x.Id == command.DisputeId)
            .Select(x => (Guid?)x.MarketId)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw Error(DisputeWorkflowErrors.DisputeNotFound, "Dispute was not found.");
        var marketScope = await AcquireMarketScopeAsync(marketId, cancellationToken);
        _ = marketScope?.TargetMarket
            ?? throw Error(DisputeWorkflowErrors.MarketNotFound, "Market was not found.");
        var dispute = await LockDisputeAsync(command.DisputeId, cancellationToken)
            ?? throw Error(DisputeWorkflowErrors.DisputeNotFound, "Dispute was not found.");
        if (dispute.MarketId != marketId || dispute.EventId != marketScope.EventId)
            throw Error(DisputeWorkflowErrors.InvalidRequest,
                "The dispute no longer belongs to the locked market event.");

        var existingDecision = await db.Set<DisputeDecision>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.DisputeId == dispute.Id, cancellationToken);
        if (existingDecision is not null || dispute.Status != MarketDisputeStatus.PendingReview)
        {
            if (existingDecision?.Kind == command.Decision &&
                existingDecision.AdminUserId == command.AdminUserId &&
                string.Equals(existingDecision.Reason, normalizedReason, StringComparison.Ordinal))
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ToResult(dispute);
            }
            throw Error(DisputeWorkflowErrors.DisputeAlreadyDecided,
                "The dispute already has a final operator decision.");
        }

        if (!operational)
            throw Error("platform_safe_stop", "Dispute bond movement is deferred until platform recovery.");

        var treasuryIds = command.Decision == DisputeDecisionKind.Reject
            ? await db.Set<WalletAccount>().AsNoTracking()
                .Where(x => x.Kind == WalletAccountKind.Treasury)
                .OrderBy(x => x.Id)
                .Select(x => x.Id)
                .Take(2)
                .ToArrayAsync(cancellationToken)
            : [];
        if (command.Decision == DisputeDecisionKind.Reject && treasuryIds.Length != 1)
            throw Error(DisputeWorkflowErrors.TreasuryConfigurationInvalid,
                "Exactly one Treasury wallet must be configured before rejecting a dispute.");

        var walletIds = treasuryIds.Append(dispute.AccountId).Distinct().Order().ToArray();
        var wallets = await LockWalletsAsync(walletIds, cancellationToken);
        if (!wallets.TryGetValue(dispute.AccountId, out var userWallet))
            throw Error(DisputeWorkflowErrors.WalletNotFound, "Dispute wallet was not found.");
        if (userWallet.Kind != WalletAccountKind.User ||
            userWallet.OwnerUserId != dispute.SubmittedByUserId)
            throw Error(DisputeWorkflowErrors.BondReserveInconsistent,
                "The reserved dispute bond is linked to an invalid wallet.");
        // Administrators are admin_accounts since ADR 0004; the row lock keeps the position the actor's former users
        // row lock had, after the wallet locks.
        var admin = await AdminActors.LockAsync(db, command.AdminUserId, cancellationToken)
            ?? throw Error(DisputeWorkflowErrors.UserNotFound, "Administrator was not found.");
        if (admin.Status != PredictionMarket.Domain.Administration.AdminAccountStatus.Active)
            throw Error(DisputeWorkflowErrors.UserBlocked, "A blocked administrator cannot decide a dispute.");
        if (!AdminActors.IsActivePlatformAdmin(admin))
            throw Error(DisputeWorkflowErrors.AdminRequired, "An administrator is required to decide a dispute.");
        if (dispute.SubmittedByUserId == command.AdminUserId || await db.Users.AnyAsync(
                x => x.Id == dispute.SubmittedByUserId && x.NormalizedEmail == admin.NormalizedEmail, cancellationToken))
            throw Error(DisputeWorkflowErrors.AdminDecisionConflict,
                "An administrator cannot decide their own dispute.");

        if (dispute.BondStatus != DisputeBondStatus.Reserved || userWallet.ReservedAtoms < dispute.BondAtoms)
            throw Error(DisputeWorkflowErrors.BondReserveInconsistent,
                "The reserved dispute bond is inconsistent with the wallet ledger.");

        var now = clock.GetUtcNow();
        DisputeDecision decision;
        LedgerJournal journal;
        try
        {
            if (command.Decision == DisputeDecisionKind.Accept)
            {
                var baselineResolutionId = await LoadBaselineResolutionIdAsync(
                    dispute.MarketId, dispute.ResolutionId, cancellationToken);
                decision = dispute.Accept(command.AdminUserId, normalizedReason, now);
                userWallet.Release(dispute.BondAtoms, now);
                journal = CreateJournal(
                    LedgerJournalType.DisputeBondRelease,
                    dispute.Id,
                    "release",
                    now,
                    (userWallet.Id, LedgerBucket.Reserved, -dispute.BondAtoms),
                    (userWallet.Id, LedgerBucket.Available, dispute.BondAtoms));
                db.Set<ResolutionIncident>().Add(ResolutionIncident.OpenForAcceptedDispute(
                    dispute.MarketId,
                    baselineResolutionId,
                    dispute.Id,
                    command.AdminUserId,
                    normalizedReason,
                    now));
            }
            else
            {
                var treasury = wallets[treasuryIds[0]];
                decision = dispute.Reject(command.AdminUserId, normalizedReason, now);
                userWallet.ConsumeReserved(dispute.BondAtoms, now);
                treasury.Credit(dispute.BondAtoms, now);
                journal = CreateJournal(
                    LedgerJournalType.DisputeBondForfeit,
                    dispute.Id,
                    "forfeit",
                    now,
                    (userWallet.Id, LedgerBucket.Reserved, -dispute.BondAtoms),
                    (treasury.Id, LedgerBucket.Available, dispute.BondAtoms));
            }
        }
        catch (DomainException exception)
        {
            throw Error(DisputeWorkflowErrors.InvalidDecision, exception.Message, exception);
        }
        catch (OverflowException exception)
        {
            throw Error(DisputeWorkflowErrors.BondReserveInconsistent,
                "The dispute bond transfer exceeds the supported wallet range.", exception);
        }

        var anotherBlockingDispute = await db.Set<MarketDispute>().AsNoTracking().AnyAsync(
            x => x.Id != dispute.Id && marketScope.MarketIds.Contains(x.MarketId) &&
                 (x.Status == MarketDisputeStatus.PendingReview || x.Status == MarketDisputeStatus.Accepted),
            cancellationToken);
        db.Set<DisputeDecision>().Add(decision);
        db.Set<LedgerJournal>().Add(journal);
        AddDecisionOutbox(dispute, decision, command.AdminUserId,
            dispute.Status == MarketDisputeStatus.Accepted || anotherBlockingDispute, now);
        NotifyDisputeSiblings(marketScope, dispute, now);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return ToResult(dispute);
    }

    private static bool IsDisputableGroupStatus(MarketTemplate template, MarketStatus status) =>
        status == MarketStatus.Resolving || template == MarketTemplate.FootballMatch && status is (MarketStatus.Settled or MarketStatus.Cancelled);

    private async Task<GroupedMarketLockScope?> AcquireMarketScopeAsync(
        Guid marketId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await GroupedMarketTransactionLock.AcquireAndLoadAsync(
                db, marketId, cancellationToken);
        }
        catch (DomainException exception)
        {
            throw Error(DisputeWorkflowErrors.InvalidRequest, exception.Message, exception);
        }
    }

    private async Task<ResolutionWindow?> LoadActiveConfirmedResolutionAsync(
        Guid marketId,
        bool forUpdate,
        CancellationToken cancellationToken)
    {
        ResolutionCorrection? correction;
        if (forUpdate && db.Database.IsNpgsql())
        {
            var rows = await db.Set<ResolutionCorrection>().FromSqlInterpolated($"""
                SELECT * FROM resolution_corrections
                WHERE "MarketId" = {marketId} AND "Status" = 'Confirmed'
                ORDER BY "RevisionNumber" DESC, "ConfirmedAt" DESC, "Id" DESC
                LIMIT 1 FOR UPDATE
                """).AsNoTracking().ToListAsync(cancellationToken);
            correction = rows.SingleOrDefault();
        }
        else
        {
            correction = await db.Set<ResolutionCorrection>().AsNoTracking()
                .Where(x => x.MarketId == marketId && x.Status == ResolutionCorrectionStatus.Confirmed)
                .OrderByDescending(x => x.RevisionNumber)
                .ThenByDescending(x => x.ConfirmedAt)
                .ThenByDescending(x => x.Id)
                .FirstOrDefaultAsync(cancellationToken);
        }
        if (correction is not null) return ToWindow(correction);

        MarketResolution? resolution;
        if (forUpdate && db.Database.IsNpgsql())
        {
            var rows = await db.Set<MarketResolution>().FromSqlInterpolated($"""
                SELECT * FROM market_resolutions
                WHERE "MarketId" = {marketId} AND "Status" = 'Confirmed'
                ORDER BY "ConfirmedAt" DESC NULLS LAST, "ProposedAt" DESC, "Id" DESC
                LIMIT 1 FOR UPDATE
                """).AsNoTracking().ToListAsync(cancellationToken);
            resolution = rows.SingleOrDefault();
        }
        else
        {
            resolution = await db.Set<MarketResolution>().AsNoTracking()
                .Where(x => x.MarketId == marketId && x.Status == ResolutionStatus.Confirmed)
                .OrderByDescending(x => x.ConfirmedAt)
                .ThenByDescending(x => x.ProposedAt)
                .ThenByDescending(x => x.Id)
                .FirstOrDefaultAsync(cancellationToken);
        }
        return resolution is null ? null : ToWindow(resolution);
    }

    private async Task<Guid> LoadBaselineResolutionIdAsync(
        Guid marketId,
        Guid activeResolutionId,
        CancellationToken cancellationToken)
    {
        var correctionBaselineId = await db.Set<ResolutionCorrection>().AsNoTracking()
            .Where(x => x.Id == activeResolutionId && x.MarketId == marketId &&
                x.Status == ResolutionCorrectionStatus.Confirmed)
            .Select(x => (Guid?)x.BaselineResolutionId)
            .SingleOrDefaultAsync(cancellationToken);
        if (correctionBaselineId.HasValue) return correctionBaselineId.Value;

        var isConfirmedBaseline = await db.Set<MarketResolution>().AsNoTracking().AnyAsync(
            x => x.Id == activeResolutionId && x.MarketId == marketId &&
                 x.Status == ResolutionStatus.Confirmed,
            cancellationToken);
        if (isConfirmedBaseline) return activeResolutionId;
        throw Error(DisputeWorkflowErrors.ResolutionNotConfirmed,
            "The disputed resolution revision is no longer available.");
    }

    private async Task<List<PositionSnapshot>> LoadPositivePositionsAsync(
        Guid accountId,
        Guid marketId,
        bool forUpdate,
        CancellationToken cancellationToken)
    {
        var outcomeIds = await db.Set<Outcome>().AsNoTracking()
            .Where(x => x.MarketId == marketId)
            .OrderBy(x => x.SortOrder)
            .Select(x => x.Id)
            .Take(MarketConstants.MaxOutcomes)
            .ToArrayAsync(cancellationToken);
        if (outcomeIds.Length == 0) return [];

        List<Position> positions;
        if (forUpdate && db.Database.IsNpgsql())
        {
            var outcomes = new NpgsqlParameter<Guid[]>("outcome_ids", outcomeIds);
            var account = new NpgsqlParameter<Guid>("account_id", accountId);
            positions = await db.Set<Position>().FromSqlRaw("""
                SELECT * FROM positions
                WHERE "OutcomeId" = ANY (@outcome_ids) AND "AccountId" = @account_id AND "Quantity" > 0
                ORDER BY "OutcomeId" FOR UPDATE
                """, outcomes, account).AsNoTracking().ToListAsync(cancellationToken);
        }
        else
        {
            positions = await db.Set<Position>().AsNoTracking()
                .Where(x => x.AccountId == accountId && outcomeIds.Contains(x.OutcomeId) && x.Quantity > 0)
                .OrderBy(x => x.OutcomeId)
                .Take(MarketConstants.MaxOutcomes)
                .ToListAsync(cancellationToken);
        }
        return positions.Select(x => new PositionSnapshot(
            x.OutcomeId, x.Quantity, x.ReservedQuantity, x.CostBasisAtoms)).ToList();
    }

    private async Task<Dictionary<Guid, WalletAccount>> LockWalletsAsync(
        Guid[] walletIds,
        CancellationToken cancellationToken)
    {
        List<WalletAccount> wallets;
        if (db.Database.IsNpgsql())
        {
            var ids = new NpgsqlParameter<Guid[]>("ids", walletIds);
            wallets = await db.Set<WalletAccount>().FromSqlRaw(
                "SELECT * FROM wallet_accounts WHERE \"Id\" = ANY (@ids) ORDER BY \"Id\" FOR UPDATE", ids)
                .ToListAsync(cancellationToken);
        }
        else
        {
            wallets = await db.Set<WalletAccount>().Where(x => walletIds.Contains(x.Id))
                .OrderBy(x => x.Id).ToListAsync(cancellationToken);
        }
        return wallets.ToDictionary(x => x.Id);
    }

    private async Task<User?> LockUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (!db.Database.IsNpgsql())
            return await db.Set<User>().SingleOrDefaultAsync(x => x.Id == userId, cancellationToken);
        var rows = await db.Set<User>().FromSqlInterpolated(
            $"SELECT * FROM users WHERE \"Id\" = {userId} FOR UPDATE").ToListAsync(cancellationToken);
        return rows.SingleOrDefault();
    }

    private async Task<MarketDispute?> LockDisputeAsync(Guid disputeId, CancellationToken cancellationToken)
    {
        if (!db.Database.IsNpgsql())
            return await db.Set<MarketDispute>().SingleOrDefaultAsync(x => x.Id == disputeId, cancellationToken);
        var rows = await db.Set<MarketDispute>().FromSqlInterpolated(
            $"SELECT * FROM market_disputes WHERE \"Id\" = {disputeId} FOR UPDATE").ToListAsync(cancellationToken);
        return rows.SingleOrDefault();
    }

    private static (long EligibleQuantity, long ExposureAtoms) CalculateEligibility(
        IReadOnlyCollection<PositionSnapshot> positions)
    {
        if (positions.Count == 0) return (0, 0);
        try
        {
            return (checked(positions.Sum(x => x.Quantity)),
                checked(positions.Max(x => x.Quantity) * MarketConstants.PayoutAtoms));
        }
        catch (OverflowException exception)
        {
            throw Error(DisputeWorkflowErrors.ExposureOverflow,
                "Dispute exposure exceeds the supported range.", exception);
        }
    }

    private Task<long> DeferredBondAtomsAsync(Guid accountId, CancellationToken ct) =>
        db.Set<MarketDispute>().Where(x => x.AccountId == accountId && x.BondStatus == DisputeBondStatus.AwaitingDeposit)
            .SumAsync(x => x.BondAtoms, ct);

    // Called under the exclusive safety gate, before trading is re-enabled.
    internal static async Task ReserveDeferredBondsAsync(PredictionMarketDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var disputes = await db.Set<MarketDispute>().Where(x => x.BondStatus == DisputeBondStatus.AwaitingDeposit)
            .OrderBy(x => x.AccountId).ThenBy(x => x.Id).ToListAsync(ct);
        if (disputes.Count == 0) return;
        var ids = disputes.Select(x => x.AccountId).Distinct().ToArray();
        var wallets = db.Database.IsNpgsql()
            ? await db.WalletAccounts.FromSqlInterpolated($"""SELECT * FROM wallet_accounts WHERE "Id" = ANY({ids}) ORDER BY "Id" FOR UPDATE""").ToDictionaryAsync(x => x.Id, ct)
            : await db.WalletAccounts.Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        foreach (var dispute in disputes)
        {
            ReserveBond(db, dispute, wallets[dispute.AccountId], now);
            dispute.ConfirmDeferredBond();
            db.OutboxMessages.Add(OutboxMessage.CreateUser("user.dispute-bond-reserved", dispute.SubmittedByUserId,
                JsonSerializer.Serialize(new { disputeId = dispute.Id, dispute.BondAtoms }, JsonOptions), now));
        }
    }

    private static void ReserveBond(PredictionMarketDbContext db, MarketDispute dispute, WalletAccount wallet, DateTimeOffset now)
    {
        wallet.Reserve(dispute.BondAtoms, now);
        db.LedgerJournals.Add(CreateJournal(LedgerJournalType.DisputeBondReserve, dispute.Id, "reserve", now,
            (wallet.Id, LedgerBucket.Available, -dispute.BondAtoms), (wallet.Id, LedgerBucket.Reserved, dispute.BondAtoms)));
    }

    private static LedgerJournal CreateJournal(
        LedgerJournalType type,
        Guid disputeId,
        string operation,
        DateTimeOffset now,
        params (Guid AccountId, LedgerBucket Bucket, long Amount)[] entries)
    {
        var reference = $"dispute:{disputeId}:bond-{operation}";
        var journal = LedgerJournal.Create(type, reference, reference, now);
        foreach (var entry in entries) journal.Add(entry.AccountId, entry.Bucket, entry.Amount);
        journal.EnsureBalanced();
        return journal;
    }

    private void NotifyDisputeSiblings(GroupedMarketLockScope scope, MarketDispute dispute, DateTimeOffset now)
    {
        foreach (var siblingId in scope.MarketIds.Where(id => id != dispute.MarketId))
            db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.group-dispute-changed", siblingId,
                JsonSerializer.Serialize(new { marketId = siblingId, disputedMarketId = dispute.MarketId }, JsonOptions), now));
    }

    private void AddSubmissionOutbox(MarketDispute dispute, DateTimeOffset now)
    {
        db.Set<OutboxMessage>().Add(OutboxMessage.CreateMarket(
            "market.dispute-state-changed",
            dispute.MarketId,
            JsonSerializer.Serialize(new
            {
                marketId = dispute.MarketId,
                resolutionId = dispute.ResolutionId,
                status = dispute.Status.ToString(),
                settlementBlocked = true,
                challengeEndsAt = dispute.ChallengeEndsAt
            }, JsonOptions),
            now));
        db.Set<OutboxMessage>().Add(OutboxMessage.CreateUser(
            "user.dispute-submitted",
            dispute.SubmittedByUserId,
            JsonSerializer.Serialize(new
            {
                disputeId = dispute.Id,
                marketId = dispute.MarketId,
                resolutionId = dispute.ResolutionId,
                status = dispute.Status.ToString(),
                bondAtoms = dispute.BondAtoms,
                bondStatus = dispute.BondStatus.ToString(),
                reason = dispute.Reason,
                challengeEndsAt = dispute.ChallengeEndsAt
            }, JsonOptions),
            now));
        db.Set<OutboxMessage>().Add(OutboxMessage.CreateSystem(
            "admin.dispute-submitted",
            JsonSerializer.Serialize(new
            {
                disputeId = dispute.Id,
                marketId = dispute.MarketId,
                eventId = dispute.EventId,
                resolutionId = dispute.ResolutionId,
                submittedByUserId = dispute.SubmittedByUserId,
                accountId = dispute.AccountId,
                bondAtoms = dispute.BondAtoms,
                reason = dispute.Reason,
                eligibilitySnapshotJson = dispute.EligibilitySnapshotJson,
                submittedAt = dispute.SubmittedAt
            }, JsonOptions),
            now));
    }

    private void AddDecisionOutbox(
        MarketDispute dispute,
        DisputeDecision decision,
        Guid adminUserId,
        bool settlementBlocked,
        DateTimeOffset now)
    {
        db.Set<OutboxMessage>().Add(OutboxMessage.CreateMarket(
            "market.dispute-state-changed",
            dispute.MarketId,
            JsonSerializer.Serialize(new
            {
                marketId = dispute.MarketId,
                resolutionId = dispute.ResolutionId,
                status = dispute.Status.ToString(),
                settlementBlocked
            }, JsonOptions),
            now));
        db.Set<OutboxMessage>().Add(OutboxMessage.CreateUser(
            "user.dispute-decided",
            dispute.SubmittedByUserId,
            JsonSerializer.Serialize(new
            {
                disputeId = dispute.Id,
                marketId = dispute.MarketId,
                decision = decision.Kind.ToString(),
                status = dispute.Status.ToString(),
                bondAtoms = dispute.BondAtoms,
                bondStatus = dispute.BondStatus.ToString(),
                decisionReason = decision.Reason,
                decidedAt = decision.CreatedAt
            }, JsonOptions),
            now));
        db.Set<OutboxMessage>().Add(OutboxMessage.CreateSystem(
            "admin.dispute-decided",
            JsonSerializer.Serialize(new
            {
                disputeId = dispute.Id,
                marketId = dispute.MarketId,
                resolutionId = dispute.ResolutionId,
                submittedByUserId = dispute.SubmittedByUserId,
                adminUserId,
                decision = decision.Kind.ToString(),
                decisionReason = decision.Reason,
                bondAtoms = dispute.BondAtoms,
                bondStatus = dispute.BondStatus.ToString(),
                decidedAt = decision.CreatedAt
            }, JsonOptions),
            now));
    }

    private static MarketDisputeResult ToResult(MarketDispute dispute) => new(
        dispute.Id,
        dispute.EventId,
        dispute.MarketId,
        dispute.ResolutionId,
        dispute.Status,
        dispute.BondAtoms,
        dispute.BondStatus,
        dispute.SubmittedAt,
        dispute.ChallengeEndsAt,
        dispute.ResolvedByResolutionId,
        dispute.ResolvedAt);

    private static ResolutionWindow ToWindow(MarketResolution resolution) => new(
        resolution.Id,
        resolution.Id,
        resolution.GetSettlementEligibleAt());

    private static ResolutionWindow ToWindow(ResolutionCorrection correction) => new(
        correction.Id,
        correction.BaselineResolutionId,
        correction.GetSettlementEligibleAt());

    private static DisputeEligibilityResult Ineligible(Guid marketId, string reason) =>
        new(marketId, null, false, reason, null, 0, 0, 0, 0, null);

    private static string NormalizeReason(string? value, int maximumLength, string code, string message)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length is < 5 || normalized.Length > maximumLength ||
            normalized.Count(char.IsLetterOrDigit) < 3)
            throw Error(code, message);
        return normalized;
    }

    private static void RequireId(Guid value)
    {
        if (value == Guid.Empty)
            throw Error(DisputeWorkflowErrors.InvalidRequest, "Required identifier is missing.");
    }

    private static bool IsUniqueViolation(DbUpdateException exception, string constraintFragment) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: { } constraintName
        } && constraintName.Contains(constraintFragment, StringComparison.OrdinalIgnoreCase);

    private static DisputeWorkflowException Error(string code, string message, Exception? inner = null) =>
        new(code, message, inner);

    private sealed record MarketSnapshot(
        Guid Id,
        Guid EventId,
        MarketTemplate Template,
        MarketStatus Status,
        DateTimeOffset? TradingEndedAt);

    private sealed record UserSnapshot(bool IsBlocked);
    private sealed record AccountSnapshot(Guid Id, long AvailableAtoms);
    private sealed record PositionSnapshot(
        Guid OutcomeId,
        long Quantity,
        long ReservedQuantity,
        long CostBasisAtoms);
    private sealed record ResolutionWindow(
        Guid Id,
        Guid BaselineResolutionId,
        DateTimeOffset ChallengeEndsAt);
}
