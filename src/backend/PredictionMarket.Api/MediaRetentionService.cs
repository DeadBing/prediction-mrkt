using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Infrastructure.Media;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

internal sealed class MediaRetentionService(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider clock, ILogger<MediaRetentionService> logger) : BackgroundService
{
    private static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    // A key claimed for deletion remains retired. A re-upload gets its own key even if a delayed delete is retried.
    internal static async Task<string> ReserveBrandAssetAsync(PredictionMarketDbContext db, string name, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return name;
        while (true)
        {
            var count = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO brand_media_assets ("ObjectName","UnreferencedSince") VALUES ({name},now())
                ON CONFLICT ("ObjectName") DO UPDATE SET "UnreferencedSince" =
                    CASE WHEN brand_media_assets."UnreferencedSince" IS NOT NULL THEN now() END
                WHERE brand_media_assets."PurgeStartedAt" IS NULL
                """, ct);
            if (count == 1) return name;
            name = $"white-labels/{Guid.NewGuid():D}/{Path.GetFileName(name)}";
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var inventoryAt = DateTimeOffset.MinValue;
        Guid? archiveCursor = null;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
                if (!db.Database.IsNpgsql()) continue;
                var now = clock.GetUtcNow();
                if (configuration.GetValue("Media:ArchiveDocuments", false))
                {
                    var documents = scope.ServiceProvider.GetRequiredService<IPrivateDocumentStorage>();
                    try { archiveCursor = await ArchiveDocumentsAsync(db, documents, archiveCursor, logger, stoppingToken); }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    { logger.LogWarning(ex, "Private document archiving will retry"); }
                }
                var media = scope.ServiceProvider.GetRequiredService<IBrandMediaMaintenance>();
                if (now >= inventoryAt)
                {
                    try
                    {
                        await InventoryBrandAssetsAsync(db, media, now, stoppingToken);
                        inventoryAt = now.AddDays(1);
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    { logger.LogWarning(ex, "Brand image inventory will retry"); }
                }
                await PurgeUnreferencedAsync(db, media, now, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning(ex, "Media retention will retry"); }
        }
    }

    internal static async Task<Guid?> ArchiveDocumentsAsync(PredictionMarketDbContext db, IPrivateDocumentStorage store,
        Guid? afterId, ILogger logger, CancellationToken ct)
    {
        const int batchSize = 20;
        var pending = db.VerificationDocuments.Where(d => !d.StoredInPrivateBucket && (d.StoredSha256 != null || d.Content.Length > 0));
        if (afterId is Guid cursor) pending = pending.Where(d => d.Id.CompareTo(cursor) > 0);
        var ids = await pending.OrderBy(d => d.Id).Select(d => d.Id).Take(batchSize).ToArrayAsync(ct);
        if (ids.Length == 0) return null;

        await store.VerifyArchiveAccessAsync(ct);
        foreach (var id in ids)
        {
            try { await ArchiveDocumentAsync(db, store, id, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            { logger.LogWarning(ex, "Private document copy will retry"); }
        }
        return ids.Length == batchSize ? ids[^1] : null;
    }

    private static async Task ArchiveDocumentAsync(PredictionMarketDbContext db, IPrivateDocumentStorage store, Guid id, CancellationToken ct)
    {
        var doc = await db.VerificationDocuments.Where(d => d.Id == id && !d.StoredInPrivateBucket)
            .Select(d => new { d.Content, d.ContentType, d.StoredSha256 }).SingleOrDefaultAsync(ct);
        if (doc is null) return;

        var content = doc.StoredSha256 is null ? doc.Content : (await store.GetLegacyDocumentAsync(id, ct))?.Content;
        if (content is not { Length: > 0 })
            throw new InvalidDataException("The original private document is unavailable.");
        var digest = Convert.ToHexString(SHA256.HashData(content));
        if (doc.StoredSha256 is not null && !string.Equals(doc.StoredSha256, digest, StringComparison.Ordinal))
            throw new InvalidDataException("The original private document did not match its SHA-256 digest.");

        await store.PutDocumentAsync(id, content, doc.ContentType, ct);
        var stored = await store.GetDocumentAsync(id, ct);
        if (stored is null || !string.Equals(digest, Convert.ToHexString(SHA256.HashData(stored.Content)), StringComparison.Ordinal))
            throw new InvalidDataException("Private document read-back did not match its SHA-256 digest.");
        await db.VerificationDocuments.Where(d => d.Id == id && !d.StoredInPrivateBucket && d.StoredSha256 == doc.StoredSha256)
            .ExecuteUpdateAsync(update => update.SetProperty(d => d.StoredSha256, digest)
                .SetProperty(d => d.StoredInPrivateBucket, true).SetProperty(d => d.Content, Array.Empty<byte>()), ct);
    }

    private static async Task InventoryBrandAssetsAsync(PredictionMarketDbContext db, IBrandMediaMaintenance media, DateTimeOffset now, CancellationToken ct)
    {
        var batch = new List<string>(250);
        async Task SaveBatchAsync()
        {
            var keys = batch.ToArray();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO brand_media_assets ("ObjectName","UnreferencedSince") SELECT unnest({keys}), {now}
                ON CONFLICT DO NOTHING
                """, ct);
            batch.Clear();
        }
        await foreach (var name in media.ListBrandAssetsAsync(ct))
        {
            batch.Add(name);
            if (batch.Count == 250) await SaveBatchAsync();
        }
        if (batch.Count > 0) await SaveBatchAsync();
    }

    internal static async Task PurgeUnreferencedAsync(PredictionMarketDbContext db, IBrandMediaMaintenance media, DateTimeOffset now, CancellationToken ct)
    {
        var cutoff = now - Retention;
        string[] names;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            names = await db.Database.SqlQuery<string>($"""
                WITH candidates AS (
                    SELECT a."ObjectName" FROM brand_media_assets a WHERE a."PurgedAt" IS NULL AND a."UnreferencedSince" <= {cutoff}
                    AND NOT EXISTS (SELECT 1 FROM whitelabels w WHERE a."ObjectName" = ANY(ARRAY[
                        premarex_brand_object(w."LogoUrl"),premarex_brand_object(w."LogoDarkUrl"),premarex_brand_object(w."FaviconUrl")]))
                    ORDER BY a."UnreferencedSince",a."ObjectName" LIMIT 100 FOR UPDATE OF a SKIP LOCKED), claimed AS (
                UPDATE brand_media_assets a SET "PurgeStartedAt"=coalesce("PurgeStartedAt",{now})
                FROM candidates c WHERE a."ObjectName"=c."ObjectName" RETURNING a."ObjectName") SELECT "ObjectName" AS "Value" FROM claimed
                """).ToArrayAsync(ct);
            await tx.CommitAsync(ct);
        }
        foreach (var name in names)
        {
            await media.RemoveBrandAssetAsync(name, ct);
            await db.Set<BrandMediaAsset>().Where(a => a.ObjectName == name && a.PurgedAt == null)
                .ExecuteUpdateAsync(update => update.SetProperty(a => a.PurgedAt, now), ct);
        }
    }
}
