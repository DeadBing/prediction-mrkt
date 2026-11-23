using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Minio;
using Minio.DataModel.Args;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Operations;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed partial class UserAdministrationTests
{
    [Fact]
    public async Task Private_object_storage_serves_archived_documents_only_to_the_owner_and_purges_only_brand_objects()
    {
        if (Environment.GetEnvironmentVariable("PREMAREX_TEST_MINIO") != "1") return;
        await using var host = await Host.CreateAsync(postgres: true);
        if (host is null) return;
        var owner = await host.SeedUserAsync();
        var stranger = await host.SeedUserAsync();
        var administrator = await host.SeedUserAsync(admin: true, superAdmin: true);
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var privateStore = scope.ServiceProvider.GetRequiredService<IPrivateDocumentStorage>();
        var publicStore = scope.ServiceProvider.GetRequiredService<IMediaStorage>();
        var maintenance = scope.ServiceProvider.GetRequiredService<IBrandMediaMaintenance>();
        var now = DateTimeOffset.UtcNow;
        byte[] content = [0x25,0x50,0x44,0x46,1,2,3];
        var doc = VerificationDocument.Submit(owner.Id, DocumentType.Passport, "T9001", "US", "scan.pdf",
            "application/pdf", content, now.AddYears(1), now);
        db.VerificationDocuments.Add(doc);
        await db.SaveChangesAsync();
        var legacy = VerificationDocument.Submit(owner.Id, DocumentType.Passport, "T9002", "US", "legacy.pdf",
            "application/pdf", content, now.AddYears(1), now);
        db.VerificationDocuments.Add(legacy);
        await db.SaveChangesAsync();
        var mediaConfig = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var minio = scope.ServiceProvider.GetRequiredService<IMinioClient>();
        await using var legacyContent = new MemoryStream(content);
        await minio.PutObjectAsync(new PutObjectArgs().WithBucket(mediaConfig["Media:Bucket"]!)
            .WithObject($"private/verification/{legacy.Id:N}").WithContentType("application/pdf")
            .WithStreamData(legacyContent).WithObjectSize(content.Length));
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content));
        await db.VerificationDocuments.Where(x => x.Id == legacy.Id).ExecuteUpdateAsync(x =>
            x.SetProperty(d => d.StoredSha256, digest).SetProperty(d => d.Content, Array.Empty<byte>()));
        const string priorSchema = "20261122174331_OutboxDispatchLeases";
        await db.Database.MigrateAsync(priorSchema);
        await db.Database.MigrateAsync();
        Assert.False((await db.VerificationDocuments.AsNoTracking().SingleAsync(x => x.Id == legacy.Id)).StoredInPrivateBucket);
        using var client = host.Client();
        await LoginAsync(client, owner.Email);
        using var admin = host.Client();
        await LoginAsync(admin, administrator.Email);
        var legacyUrl = $"/api/account/verification/{legacy.Id}/file";
        var adminLegacyUrl = $"/api/admin/clients/documents/{legacy.Id}/file";
        Assert.Equal(content, await client.GetByteArrayAsync(legacyUrl));
        Assert.Equal(content, await admin.GetByteArrayAsync(adminLegacyUrl));

        var name = $"white-labels/{Guid.NewGuid():D}/logo.png";
        await MediaRetentionService.ReserveBrandAssetAsync(db, name, default);
        await publicStore.PutAsync(name, new byte[] { 1, 2, 3 }, "image/png");
        await MediaRetentionService.ArchiveDocumentsAsync(db, privateStore, null, NullLogger.Instance, default);
        await MediaRetentionService.PurgeUnreferencedAsync(db, maintenance, now.AddDays(31), default);
        Assert.Null(await publicStore.GetAsync(name));
        Assert.NotNull(await privateStore.GetDocumentAsync(doc.Id, default));
        Assert.Null(await privateStore.GetLegacyDocumentAsync(doc.Id, default));
        Assert.Equal(content, (await privateStore.GetDocumentAsync(legacy.Id, default))!.Content);
        Assert.Equal(content, (await privateStore.GetLegacyDocumentAsync(legacy.Id, default))!.Content);
        Assert.Equal(content, await client.GetByteArrayAsync(legacyUrl));
        Assert.Equal(content, await admin.GetByteArrayAsync(adminLegacyUrl));
        var downgrade = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.MigrateAsync(priorSchema));
        Assert.Contains("KYC documents use the private bucket", downgrade.MessageText);
        var url = $"/api/account/verification/{doc.Id}/file";
        var download = await client.GetAsync(url);
        Assert.Equal(System.Net.HttpStatusCode.OK, download.StatusCode);
        Assert.True(download.Headers.CacheControl?.NoStore);
        Assert.Equal(content, await download.Content.ReadAsByteArrayAsync());
        using var other = host.Client();
        await LoginAsync(other, stranger.Email);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await other.GetAsync(url)).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await other.GetAsync($"/api/media/private/verification/{doc.Id:N}")).StatusCode);
    }

    [Fact]
    public async Task Thirty_days_without_any_brand_reference_retire_one_key_and_a_racing_reupload_gets_a_new_key()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        if (host is null) return;
        var brandId = await host.SeedWhiteLabelAsync("retention");
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var storage = new RecordingBrandMedia();
        const string name = "white-labels/00000000-0000-4000-8000-000000000001/logo.gif";
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(name, await MediaRetentionService.ReserveBrandAssetAsync(db, name, default));
        var brand = await db.WhiteLabels.SingleAsync(x => x.Id == brandId);
        brand.SetBranding(null, "/api/media/" + name, null, null, now);
        await db.SaveChangesAsync();
        await MediaRetentionService.PurgeUnreferencedAsync(db, storage, now.AddDays(90), default);
        Assert.Empty(storage.Removed);
        brand.SetBranding(null, null, null, null, now);
        await db.SaveChangesAsync();
        await MediaRetentionService.PurgeUnreferencedAsync(db, storage, now.AddDays(29), default);
        Assert.Empty(storage.Removed);
        await MediaRetentionService.PurgeUnreferencedAsync(db, storage, now.AddDays(31), default);
        await MediaRetentionService.PurgeUnreferencedAsync(db, storage, now.AddDays(32), default);
        Assert.Equal([name], storage.Removed);
        Assert.NotEqual(name, await MediaRetentionService.ReserveBrandAssetAsync(db, name, default));
        brand.SetBranding("/api/media/" + name, null, null, null, now);
        var conflict = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("ck_brand_asset_retired", Assert.IsType<Npgsql.PostgresException>(conflict.InnerException).ConstraintName);
    }

    [Fact]
    public async Task Private_documents_are_retained_until_storage_readback_matches_and_migration_can_be_retried()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        if (host is null) return;
        var user = await host.SeedUserAsync();
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var now = DateTimeOffset.UtcNow;
        byte[] original = [1,2,3];
        var doc = VerificationDocument.Submit(user.Id, Enum.GetValues<DocumentType>()[0], "A0123", "US", "scan.pdf",
            "application/pdf", original, now.AddYears(1), now);
        db.VerificationDocuments.Add(doc);
        await db.SaveChangesAsync();
        var storage = new RecordingDocuments { DenyProbe = true, Corrupt = true };
        await Assert.ThrowsAsync<InvalidDataException>(() => MediaRetentionService.ArchiveDocumentsAsync(db, storage, null, NullLogger.Instance, default));
        Assert.Empty(storage.Writes);
        storage.DenyProbe = false;
        await MediaRetentionService.ArchiveDocumentsAsync(db, storage, null, NullLogger.Instance, default);
        Assert.Equal(original, (await db.VerificationDocuments.AsNoTracking().SingleAsync()).Content);
        storage.Corrupt = false;
        await MediaRetentionService.ArchiveDocumentsAsync(db, storage, Guid.Empty, NullLogger.Instance, default);
        await MediaRetentionService.ArchiveDocumentsAsync(db, storage, null, NullLogger.Instance, default);
        var saved = await db.VerificationDocuments.AsNoTracking().SingleAsync();
        Assert.Empty(saved.Content);
        Assert.True(saved.StoredInPrivateBucket);
        Assert.Equal(2, storage.Writes.Count);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original)), saved.StoredSha256);
        Assert.Equal(original, (await storage.GetDocumentAsync(doc.Id, default))!.Content);
    }

    private sealed class RecordingBrandMedia : IBrandMediaMaintenance
    {
        public List<string> Removed { get; } = [];
        public IAsyncEnumerable<string> ListBrandAssetsAsync(CancellationToken ct) => AsyncEnumerable.Empty<string>();
        public Task RemoveBrandAssetAsync(string objectName, CancellationToken ct) { Removed.Add(objectName); return Task.CompletedTask; }
    }

    private sealed class RecordingDocuments : IPrivateDocumentStorage
    {
        public bool DenyProbe { get; set; }
        public bool Corrupt { get; set; }
        public List<Guid> Writes { get; } = [];
        private readonly Dictionary<Guid, MediaBlob> blobs = [];
        public Task VerifyArchiveAccessAsync(CancellationToken ct) => DenyProbe
            ? Task.FromException(new InvalidDataException("Anonymous probe was allowed."))
            : Task.CompletedTask;
        public Task PutDocumentAsync(Guid id, byte[] content, string contentType, CancellationToken ct)
        {
            Writes.Add(id);
            blobs[id] = new MediaBlob(content.ToArray(), contentType);
            return Task.CompletedTask;
        }
        public Task<MediaBlob?> GetDocumentAsync(Guid id, CancellationToken ct) =>
            Task.FromResult(Corrupt ? new MediaBlob([9], "application/pdf") : blobs.GetValueOrDefault(id));
        public Task<MediaBlob?> GetLegacyDocumentAsync(Guid id, CancellationToken ct) => Task.FromResult<MediaBlob?>(null);
    }
}
