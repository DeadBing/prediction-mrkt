namespace PredictionMarket.Application.Abstractions;

public sealed record MediaBlob(byte[] Content, string ContentType, string? ETag = null);

public interface IMediaStorage
{
    Task PutAsync(string objectName, ReadOnlyMemory<byte> content, string contentType,
        CancellationToken cancellationToken = default);

    Task<MediaBlob?> GetAsync(string objectName, CancellationToken cancellationToken = default);
}

public interface IPrivateDocumentStorage
{
    Task VerifyArchiveAccessAsync(CancellationToken ct);
    Task PutDocumentAsync(Guid documentId, byte[] content, string contentType, CancellationToken ct);
    Task<MediaBlob?> GetDocumentAsync(Guid documentId, CancellationToken ct);
    Task<MediaBlob?> GetLegacyDocumentAsync(Guid documentId, CancellationToken ct);
}

public interface IBrandMediaMaintenance
{
    IAsyncEnumerable<string> ListBrandAssetsAsync(CancellationToken ct);
    Task RemoveBrandAssetAsync(string objectName, CancellationToken ct);
}
