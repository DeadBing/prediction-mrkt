using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Media;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

public static class MediaEndpoints
{
    private const long MaxRequestBytes = MediaFileValidator.MaxBytes + 64 * 1024;

    public static IEndpointRouteBuilder MapMediaEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/account/avatar", UploadAvatarAsync)
            .WithTags("Media")
            .Accepts<IFormFile>("multipart/form-data")
            .RequireAuthorization(AuthPolicies.User)
            .RequireAntiforgery()
            .RequireRateLimiting(AuthPolicies.MediaRateLimit)
            .WithMetadata(
                new RequestSizeLimitAttribute(MaxRequestBytes),
                new RequestFormLimitsAttribute { MultipartBodyLengthLimit = MaxRequestBytes });

        endpoints.MapPost("/api/admin/events/{id:guid}/image", UploadEventImageAsync)
            .WithTags("Admin", "Media")
            .Accepts<IFormFile>("multipart/form-data")
            .RequireAuthorization(AuthPolicies.Admin)
            .RequireAntiforgery()
            .RequireRateLimiting(AuthPolicies.MediaRateLimit)
            .WithMetadata(
                new RequestSizeLimitAttribute(MaxRequestBytes),
                new RequestFormLimitsAttribute { MultipartBodyLengthLimit = MaxRequestBytes });

        endpoints.MapPost("/api/whitelabels/drafts/{id:guid}/media/{asset}", UploadWhiteLabelDraftMediaAsync)
            .WithTags("Media", "White label")
            .Accepts<IFormFile>("multipart/form-data")
            .RequireAuthorization(AuthPolicies.User)
            .RequireAntiforgery()
            .RequireRateLimiting(AuthPolicies.MediaRateLimit)
            .WithMetadata(
                new RequestSizeLimitAttribute(MaxRequestBytes),
                new RequestFormLimitsAttribute { MultipartBodyLengthLimit = MaxRequestBytes });

        endpoints.MapGet("/api/media/{**objectName}", GetMediaAsync)
            .WithTags("Media");

        return endpoints;
    }

    private static async Task<IResult> UploadAvatarAsync(
        [FromForm(Name = "file")] IFormFile file,
        ClaimsPrincipal principal,
        PredictionMarketDbContext db,
        IMediaStorage mediaStorage,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var (upload, error) = await ReadImageAsync(file, cancellationToken);
        if (error is not null) return error;

        var userId = principal.GetUserId();
        var profile = await db.UserProfiles.SingleOrDefaultAsync(x => x.UserId == userId, cancellationToken);
        if (profile is null) return Results.NotFound();

        // Stable object keys make repeated uploads replacements instead of an unbounded object stream.
        // The query token invalidates the immutable browser cache after a replacement.
        var objectName = $"avatars/{userId:D}/{userId:N}.{upload!.Format.Extension}";
        var avatarUrl = $"/api/media/{objectName}?v={Guid.NewGuid():N}";
        await mediaStorage.PutAsync(objectName, upload.Content, upload.Format.ContentType, cancellationToken);
        profile.Update(profile.Bio, avatarUrl, profile.IsPublic, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { avatarUrl });
    }

    private static async Task<IResult> UploadEventImageAsync(
        Guid id,
        [FromForm(Name = "file")] IFormFile file,
        PredictionMarketDbContext db,
        IMediaStorage mediaStorage,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var predictionEvent = await db.Events.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (predictionEvent is null) return Results.NotFound();

        var (upload, error) = await ReadImageAsync(file, cancellationToken);
        if (error is not null) return error;

        var objectName = $"events/{id:D}/{id:N}.{upload!.Format.Extension}";
        var imageUrl = $"/api/media/{objectName}?v={Guid.NewGuid():N}";
        await mediaStorage.PutAsync(objectName, upload.Content, upload.Format.ContentType, cancellationToken);
        predictionEvent.Update(
            predictionEvent.Title,
            predictionEvent.Description,
            imageUrl,
            predictionEvent.StartsAt,
            clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { imageUrl });
    }

    /// <summary>
    /// Stores a brand asset only after a draft exists, tying the stable object name to that draft. This avoids a
    /// free-form upload bucket and means a participant cannot replace another participant's visual identity.
    /// </summary>
    internal static async Task<IResult> UploadWhiteLabelDraftMediaAsync(
        Guid id,
        string asset,
        [FromForm(Name = "file")] IFormFile file,
        ClaimsPrincipal principal,
        PredictionMarketDbContext db,
        IMediaStorage mediaStorage,
        CancellationToken cancellationToken)
    {
        if (!TryWhiteLabelAssetName(asset, out var assetName)) return Results.NotFound();

        var whiteLabel = await db.WhiteLabels.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (whiteLabel is null || !whiteLabel.IsEditableBy(principal.GetUserId())) return Results.NotFound();

        var (upload, error) = await ReadImageAsync(file, cancellationToken);
        if (error is not null) return error;

        var objectName = $"white-labels/{id:D}/{assetName}.{upload!.Format.Extension}";
        var mediaUrl = $"/api/media/{objectName}?v={Guid.NewGuid():N}";
        await mediaStorage.PutAsync(objectName, upload.Content, upload.Format.ContentType, cancellationToken);
        return Results.Ok(new { mediaUrl });
    }

    private static async Task<IResult> GetMediaAsync(
        string? objectName,
        HttpContext context,
        IMediaStorage mediaStorage,
        CancellationToken cancellationToken)
    {
        if (!MediaObjectNameValidator.TryValidate(objectName, out var format))
            return Results.NotFound();

        var blob = await mediaStorage.GetAsync(objectName!, cancellationToken);
        if (blob is null) return Results.NotFound();

        context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        if (TryNormalizeEtag(blob.ETag, out var etag)) context.Response.Headers.ETag = etag;
        return Results.File(blob.Content, format.ContentType, enableRangeProcessing: false);
    }

    private static async Task<(ValidatedUpload? Upload, IResult? Error)> ReadImageAsync(
        IFormFile file,
        CancellationToken cancellationToken)
    {
        if (file.Length == 0)
            return (null, Results.BadRequest(new { error = "empty_file" }));
        if (file.Length > MediaFileValidator.MaxBytes)
            return (null, Results.Problem(
                statusCode: StatusCodes.Status413PayloadTooLarge,
                title: "Image exceeds the 5 MiB limit."));

        await using var source = file.OpenReadStream();
        await using var destination = new MemoryStream((int)Math.Min(file.Length, MediaFileValidator.MaxBytes));
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken);
            if (read == 0) break;
            if (destination.Length + read > MediaFileValidator.MaxBytes)
                return (null, Results.Problem(
                    statusCode: StatusCodes.Status413PayloadTooLarge,
                    title: "Image exceeds the 5 MiB limit."));
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        var content = destination.ToArray();
        if (content.Length == 0)
            return (null, Results.BadRequest(new { error = "empty_file" }));
        if (!MediaFileValidator.TryDetect(content, out var format))
            return (null, Results.Problem(
                statusCode: StatusCodes.Status415UnsupportedMediaType,
                title: "Only JPEG, PNG, WebP and GIF images are supported."));

        return (new ValidatedUpload(content, format), null);
    }

    private static bool TryNormalizeEtag(string? source, out string etag)
    {
        var value = source?.Trim().Trim('"');
        if (string.IsNullOrEmpty(value) || value.Length > 128 ||
            value.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_')))
        {
            etag = string.Empty;
            return false;
        }

        etag = $"\"{value}\"";
        return true;
    }

    private static bool TryWhiteLabelAssetName(string? asset, out string assetName)
    {
        assetName = asset?.Trim().ToLowerInvariant() ?? string.Empty;
        return assetName is "logo" or "favicon";
    }

    private sealed record ValidatedUpload(byte[] Content, MediaFileFormat Format);
}
