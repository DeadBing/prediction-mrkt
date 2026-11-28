using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Api;

public static partial class AdminEndpoints
{
    private static Guid ManualProposalId(Guid marketId, Guid actor, Guid requestId) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"premarex:manual-resolution:v1:{marketId:D}:{actor:D}:{requestId:D}")).AsSpan(0, 16));

    private static object RejectionReceipt(RejectedManualResolution row) =>
        new { row.Id, row.MarketId, row.Revision, row.RejectedByAdminId, row.RejectedAt, row.Reason };

    private static async Task<IResult> GetRejectedManualResolutionsAsync(Guid id, int? beforeRevision,
        PredictionMarketDbContext db, CancellationToken ct)
    {
        var rows = await db.Set<RejectedManualResolution>().AsNoTracking()
            .Where(x => x.MarketId == id && (!beforeRevision.HasValue || x.Revision < beforeRevision))
            .OrderByDescending(x => x.Revision).Take(100).ToListAsync(ct);
        return Results.Ok(rows.Select(x => new
        {
            x.Id, x.MarketId, x.Revision, x.RejectedByAdminId, x.RejectedAt, x.Reason, x.Method,
            x.WinningOutcomeId, x.ProposedByAdminId, x.ProposedAt, x.PayoutsJson,
            EvidenceJson = FootballEvidenceRedaction.Json(x.EvidenceJson), SourceUrl = FootballEvidenceRedaction.Text(x.SourceUrl)
        }));
    }

    private static async Task<IResult> MissingProposalAsync(Guid id, PredictionMarketDbContext db, CancellationToken ct) =>
        await db.Set<RejectedManualResolution>().AsNoTracking().AnyAsync(x => x.Id == id, ct)
            ? Results.Conflict(new { error = "resolution_proposal_changed" }) : Results.NotFound();

    private static async Task<bool> HasManualConfirmationReceiptAsync(Guid id, Guid actor, PredictionMarketDbContext db, CancellationToken ct)
    {
        var entries = db.OutboxMessages.AsNoTracking().Where(x => x.Type == "admin.resolution-confirmed");
        if (db.Database.IsNpgsql())
        {
            var match = JsonSerializer.Serialize(new { ResolutionId = id, ActorUserId = actor });
            return await entries.AnyAsync(x => EF.Functions.JsonContains(x.PayloadJson, match), ct);
        }
        foreach (var entry in await entries.Select(x => x.PayloadJson).ToListAsync(ct))
        {
            using var doc = JsonDocument.Parse(entry);
            if (doc.RootElement.TryGetProperty("ResolutionId", out var resolution) && resolution.TryGetGuid(out var savedId) && savedId == id &&
                doc.RootElement.TryGetProperty("ActorUserId", out var user) && user.TryGetGuid(out var savedActor) && savedActor == actor) return true;
        }
        return false;
    }

    internal static async Task<IResult> RejectManualResolutionAsync(Guid id, string? inputReason, Guid actor,
        PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!AdminActionAudit.TryNormalizeReason(inputReason, out var reason))
            return Results.BadRequest(new { error = "admin_reason_required" });
        var rejected = db.Set<RejectedManualResolution>();
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        var marketId = await db.MarketResolutions.AsNoTracking().Where(x => x.Id == id).Select(x => (Guid?)x.MarketId).SingleOrDefaultAsync(ct)
            ?? await rejected.AsNoTracking().Where(x => x.Id == id).Select(x => (Guid?)x.MarketId).SingleOrDefaultAsync(ct);
        if (marketId is null) return Results.NotFound();
        await MarketTransactionLock.AcquireAsync(db, marketId.Value, ct);
        var receipt = await rejected.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (receipt is not null)
            return receipt.RejectedByAdminId == actor && receipt.Reason == reason ? Results.Ok(RejectionReceipt(receipt))
                : Results.Conflict(new { error = "resolution_proposal_changed" });

        var market = await MarketTransactionLock.LoadMarketAsync(db, marketId.Value, ct);
        var proposal = await db.MarketResolutions.Include(x => x.Payouts).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (market?.Status != MarketStatus.Closed || proposal?.Status != ResolutionStatus.Proposed ||
            proposal.Method is not (ResolutionMethod.Manual or ResolutionMethod.Void))
            return Results.Conflict(new { error = "resolution_proposal_changed" });
        var previous = await rejected.Where(x => x.MarketId == marketId).MaxAsync(x => (int?)x.Revision, ct) ?? 0;
        var now = clock.GetUtcNow();
        var archive = RejectedManualResolution.Archive(proposal, checked(previous + 1), actor, reason, now);
        rejected.Add(archive);
        // Older readers expect exactly one active baseline. Keep the exact unsigned record and its payout
        // rows in immutable history while atomically removing them from the active projection.
        db.ResolutionPayouts.RemoveRange(proposal.Payouts);
        db.MarketResolutions.Remove(proposal);
        db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.resolution-rejected", JsonSerializer.Serialize(new
        {
            actorId = actor, entityType = "market-resolution", entityId = id, action = "reject", before = "Proposed",
            after = "Rejected", reason, marketId, revision = archive.Revision, timestamp = now
        }), now));
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Results.Ok(RejectionReceipt(archive));
    }
}
