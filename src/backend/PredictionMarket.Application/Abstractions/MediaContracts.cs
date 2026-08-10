namespace PredictionMarket.Application.Abstractions;

public sealed record MediaBlob(byte[] Content, string ContentType, string? ETag = null);

public interface IMediaStorage
{
    Task PutAsync(string objectName, ReadOnlyMemory<byte> content, string contentType,
        CancellationToken cancellationToken = default);

    Task<MediaBlob?> GetAsync(string objectName, CancellationToken cancellationToken = default);
}
