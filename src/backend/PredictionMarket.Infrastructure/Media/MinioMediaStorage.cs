using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Minio;
using Minio.DataModel.Args;
using Minio.Exceptions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Media;

namespace PredictionMarket.Infrastructure.Media;

internal sealed class MinioMediaStorage(IMinioClient client, IHttpClientFactory httpClients, Uri endpoint, string bucket,
    string privateBucket) : IMediaStorage, IPrivateDocumentStorage, IBrandMediaMaintenance
{
    internal const string AnonymousClientName = "minio-anonymous";

    public async Task PutAsync(
        string objectName,
        ReadOnlyMemory<byte> content,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        if (!MediaObjectNameValidator.TryValidate(objectName, out var expectedFormat))
            throw new ArgumentException("The media object name is invalid.", nameof(objectName));
        if (content.IsEmpty || content.Length > MediaFileValidator.MaxBytes)
            throw new ArgumentOutOfRangeException(nameof(content), $"Media must contain between 1 and {MediaFileValidator.MaxBytes} bytes.");
        if (!string.Equals(contentType, expectedFormat.ContentType, StringComparison.Ordinal))
            throw new ArgumentException("The content type does not match the media object extension.", nameof(contentType));

        await PutObjectAsync(bucket, objectName, content, contentType, cancellationToken);
    }

    public async Task VerifyArchiveAccessAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(privateBucket) || string.Equals(privateBucket, bucket, StringComparison.Ordinal))
            throw new InvalidOperationException("Media:PrivateBucket must name a separate KYC bucket.");

        var key = DocumentKey(Guid.NewGuid());
        var probe = RandomNumberGenerator.GetBytes(32);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        await PutObjectAsync(privateBucket, key, probe, "application/octet-stream", timeout.Token);
        try
        {
            var stored = await GetObjectAsync(privateBucket, key, timeout.Token);
            if (stored is null || !probe.AsSpan().SequenceEqual(stored.Content))
                throw new InvalidDataException("KYC storage probe failed authenticated read-back.");

            using var anonymous = httpClients.CreateClient(AnonymousClientName);
            using var response = await anonymous.GetAsync(new Uri(endpoint, $"{Uri.EscapeDataString(privateBucket)}/{key}"),
                HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode != HttpStatusCode.Forbidden)
                throw new InvalidDataException("KYC storage probe must return HTTP 403 to anonymous readers.");
        }
        finally
        {
            await client.RemoveObjectAsync(new RemoveObjectArgs().WithBucket(privateBucket).WithObject(key), timeout.Token);
        }
    }

    public Task PutDocumentAsync(Guid documentId, byte[] content, string contentType, CancellationToken ct)
    {
        if (documentId == Guid.Empty || content.Length is < 1 or > 5_000_000) throw new ArgumentException("Invalid private document.");
        return PutObjectAsync(privateBucket, DocumentKey(documentId), content, contentType, ct);
    }

    public Task<MediaBlob?> GetDocumentAsync(Guid documentId, CancellationToken ct) =>
        ReadDocumentAsync(privateBucket, documentId, ct);

    public Task<MediaBlob?> GetLegacyDocumentAsync(Guid documentId, CancellationToken ct) =>
        ReadDocumentAsync(bucket, documentId, ct);

    private static string DocumentKey(Guid documentId) => $"private/verification/{documentId:N}";

    private async Task<MediaBlob?> ReadDocumentAsync(string targetBucket, Guid documentId, CancellationToken ct)
    {
        try { return await GetObjectAsync(targetBucket, DocumentKey(documentId), ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is MinioException or HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
        {
            return null;
        }
    }

    public async IAsyncEnumerable<string> ListBrandAssetsAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var args = new ListObjectsArgs().WithBucket(bucket).WithPrefix("white-labels/").WithRecursive(true);
        await foreach (var item in client.ListObjectsEnumAsync(args, ct))
            if (!item.IsDir && MediaObjectNameValidator.TryValidate(item.Key, out _)) yield return item.Key;
    }

    public Task RemoveBrandAssetAsync(string objectName, CancellationToken ct)
    {
        if (!objectName.StartsWith("white-labels/", StringComparison.Ordinal) || !MediaObjectNameValidator.TryValidate(objectName, out _))
            throw new ArgumentException("Invalid brand asset.");
        return client.RemoveObjectAsync(new RemoveObjectArgs().WithBucket(bucket).WithObject(objectName), ct);
    }

    private async Task PutObjectAsync(string targetBucket, string objectName, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken)
    {
        await using var stream = new MemoryStream(content.ToArray(), writable: false);
        var arguments = new PutObjectArgs()
            .WithBucket(targetBucket)
            .WithObject(objectName)
            .WithStreamData(stream)
            .WithObjectSize(content.Length)
            .WithContentType(contentType);
        await client.PutObjectAsync(arguments, cancellationToken);
    }

    public async Task<MediaBlob?> GetAsync(string objectName, CancellationToken cancellationToken = default)
    {
        if (!MediaObjectNameValidator.TryValidate(objectName, out _))
            throw new ArgumentException("The media object name is invalid.", nameof(objectName));

        return await GetObjectAsync(bucket, objectName, cancellationToken);
    }

    private async Task<MediaBlob?> GetObjectAsync(string targetBucket, string objectName, CancellationToken cancellationToken)
    {
        try
        {
            var stat = await client.StatObjectAsync(
                new StatObjectArgs().WithBucket(targetBucket).WithObject(objectName),
                cancellationToken);
            if (stat.Size is <= 0 or > MediaFileValidator.MaxBytes)
                throw new InvalidDataException("The stored media object exceeds the allowed size.");

            await using var stream = new MemoryStream((int)stat.Size);
            var arguments = new GetObjectArgs()
                .WithBucket(targetBucket)
                .WithObject(objectName)
                .WithCallbackStream(source => CopyWithLimit(source, stream, cancellationToken));
            await client.GetObjectAsync(arguments, cancellationToken);
            if (stream.Length is <= 0 or > MediaFileValidator.MaxBytes)
                throw new InvalidDataException("The stored media object exceeds the allowed size.");

            return new MediaBlob(stream.ToArray(), stat.ContentType, stat.ETag);
        }
        catch (ObjectNotFoundException)
        {
            return null;
        }
        catch (BucketNotFoundException)
        {
            return null;
        }
    }

    private static void CopyWithLimit(Stream source, Stream destination, CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = source.Read(buffer, 0, buffer.Length);
            if (read == 0) return;
            if (destination.Length + read > MediaFileValidator.MaxBytes)
                throw new InvalidDataException("The stored media object exceeds the allowed size.");
            destination.Write(buffer, 0, read);
        }
    }
}
