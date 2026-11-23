using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Media;
using PredictionMarket.Domain.Common;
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
            .RequirePermission(PredictionMarket.Domain.Administration.AdminPermissions.PlatformMarkets)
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

        endpoints.MapPost("/api/admin/whitelabels/{id:guid}/media/{asset}", (Guid id, string asset, [FromForm(Name = "file")] IFormFile file,
            ClaimsPrincipal principal, PredictionMarketDbContext db, IMediaStorage storage, TimeProvider clock, CancellationToken ct) =>
            UploadWhiteLabelAdminMediaAsync(id, asset, file, db, storage, ct, principal.GetUserId(), clock))
            .WithTags("Admin", "Media", "White label")
            .Accepts<IFormFile>("multipart/form-data")
            .RequireAuthorization(AuthPolicies.Admin)
            .RequirePermission(PredictionMarket.Domain.Administration.AdminPermissions.WhiteLabelSettingsManage)
            .AddEndpointFilter(WhiteLabelEndpoints.OwnWhiteLabelOnly)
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
        Guid id, ClaimsPrincipal principal,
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
        db.OutboxMessages.Add(AdminActionAudit.Administration(principal.GetUserId(), "event", id, "upload-image", "previous", imageUrl, clock.GetUtcNow()));
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { imageUrl });
    }

    /// <summary>
    /// Stores an immutable version of an owned draft's asset. Uploading never changes a published URL's bytes;
    /// attaching the returned URL is a separate draft update protected by the brand row lock.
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

        // Keep the legacy three-segment path readable by old API instances during rollout. The GUID now identifies
        // a content version, not the draft. Identical retries reuse the same key; different bytes never overwrite it.
        var objectName = WhiteLabelMediaObjectName(id, assetName, upload!.Content, upload.Format.Extension);
        objectName = await MediaRetentionService.ReserveBrandAssetAsync(db, objectName, cancellationToken);
        var mediaUrl = $"/api/media/{objectName}";
        await mediaStorage.PutAsync(objectName, upload.Content, upload.Format.ContentType, cancellationToken);
        // I/O happens without database locks. Read fresh state afterwards, not the entity tracked before the upload.
        var ownerUserId = principal.GetUserId();
        if (!await db.WhiteLabels.AsNoTracking().AnyAsync(x => x.Id == id && x.OwnerUserId == ownerUserId
                && x.Status == WhiteLabelStatus.Draft, cancellationToken))
            return Results.NotFound();
        return Results.Ok(new { mediaUrl });
    }

    /// <summary>
    /// Stores a brand asset for an operator and returns its URL without touching the brand. The operator saves the
    /// URL with the rest of the branding through the row-locked update, and the object is the same immutable content
    /// version a constructor draft uses, so an upload that is never saved cannot repaint a live brand.
    /// </summary>
    internal static async Task<IResult> UploadWhiteLabelAdminMediaAsync(
        Guid id,
        string asset,
        [FromForm(Name = "file")] IFormFile file,
        PredictionMarketDbContext db,
        IMediaStorage mediaStorage,
        CancellationToken cancellationToken, Guid? operatorId = null, TimeProvider? clock = null)
    {
        var assetName = asset?.Trim().ToLowerInvariant();
        if (assetName is not ("logo" or "logo-dark" or "favicon")) return Results.NotFound();
        if (!await db.WhiteLabels.AsNoTracking().AnyAsync(x => x.Id == id, cancellationToken)) return Results.NotFound();

        var (upload, error) = await ReadImageAsync(file, cancellationToken);
        if (error is not null) return error;

        // The dark logo is stored under the legacy `logo` file name: the content-version GUID already separates it
        // from the light one, and every API instance, old or new, accepts that name during a rolling deploy.
        var objectName = WhiteLabelMediaObjectName(
            id, assetName == "favicon" ? "favicon" : "logo", upload!.Content, upload.Format.Extension);
        objectName = await MediaRetentionService.ReserveBrandAssetAsync(db, objectName, cancellationToken);
        await mediaStorage.PutAsync(objectName, upload.Content, upload.Format.ContentType, cancellationToken);
        // I/O happens without database locks; the tenant is re-read afterwards in case it disappeared meanwhile.
        if (!await db.WhiteLabels.AsNoTracking().AnyAsync(x => x.Id == id, cancellationToken)) return Results.NotFound();
        if (operatorId.HasValue)
        {
            db.OutboxMessages.Add(AdminActionAudit.WhiteLabelAccess(operatorId.Value, id, "upload-" + assetName, "previous", objectName, (clock ?? TimeProvider.System).GetUtcNow()));
            await db.SaveChangesAsync(cancellationToken);
        }
        return Results.Ok(new { mediaUrl = $"/api/media/{objectName}" });
    }

    internal static string WhiteLabelMediaObjectName(Guid draftId, string asset, byte[] content, string extension)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(draftId.ToByteArray());
        hash.AppendData(content);
        var digest = hash.GetHashAndReset();
        // UUID version 8 distinguishes this version identity from the random v4 IDs used by legacy draft paths.
        digest[7] = (byte)((digest[7] & 0x0f) | 0x80);
        digest[8] = (byte)((digest[8] & 0x3f) | 0x80);
        return $"white-labels/{new Guid(digest.AsSpan(0, 16)):D}/{asset}.{extension}";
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
