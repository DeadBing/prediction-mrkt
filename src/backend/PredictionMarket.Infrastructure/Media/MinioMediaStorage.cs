using Minio;
using Minio.DataModel.Args;
using Minio.Exceptions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Media;

namespace PredictionMarket.Infrastructure.Media;

internal sealed class MinioMediaStorage(IMinioClient client, string bucket) : IMediaStorage
{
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

        await using var stream = new MemoryStream(content.ToArray(), writable: false);
        var arguments = new PutObjectArgs()
            .WithBucket(bucket)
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

        try
        {
            var stat = await client.StatObjectAsync(
                new StatObjectArgs().WithBucket(bucket).WithObject(objectName),
                cancellationToken);
            if (stat.Size is <= 0 or > MediaFileValidator.MaxBytes)
                throw new InvalidDataException("The stored media object exceeds the allowed size.");

            await using var stream = new MemoryStream((int)stat.Size);
            var arguments = new GetObjectArgs()
                .WithBucket(bucket)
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
