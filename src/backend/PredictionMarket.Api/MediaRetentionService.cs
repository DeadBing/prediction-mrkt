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
                    try { await ArchiveDocumentsAsync(db, documents, stoppingToken); }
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

    internal static async Task ArchiveDocumentsAsync(PredictionMarketDbContext db, IPrivateDocumentStorage store, CancellationToken ct)
    {
        var ids = await db.VerificationDocuments.Where(d => d.StoredSha256 == null && d.Content.Length > 0)
            .OrderBy(d => d.UploadedAt).ThenBy(d => d.Id).Select(d => d.Id).Take(20).ToArrayAsync(ct);
        foreach (var id in ids)
        {
            var doc = await db.VerificationDocuments.Where(d => d.Id == id && d.StoredSha256 == null)
                .Select(d => new { d.Content, d.ContentType }).SingleOrDefaultAsync(ct);
            if (doc is null) continue;
            var digest = Convert.ToHexString(SHA256.HashData(doc.Content));
            await store.PutDocumentAsync(id, doc.Content, doc.ContentType, ct);
            var stored = await store.GetDocumentAsync(id, ct);
            if (stored is null || !doc.Content.AsSpan().SequenceEqual(stored.Content))
                throw new InvalidDataException("Private document read-back failed. The database copy is retained.");
            await db.VerificationDocuments.Where(d => d.Id == id && d.StoredSha256 == null)
                .ExecuteUpdateAsync(update => update.SetProperty(d => d.StoredSha256, digest).SetProperty(d => d.Content, Array.Empty<byte>()), ct);
        }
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
