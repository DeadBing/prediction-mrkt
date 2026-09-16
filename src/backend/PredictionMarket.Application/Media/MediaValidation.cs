namespace PredictionMarket.Application.Media;

public readonly record struct MediaFileFormat(string Extension, string ContentType);

public static class MediaFileValidator
{
    public const int MaxBytes = 5 * 1024 * 1024;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] RiffSignature = "RIFF"u8.ToArray();
    private static readonly byte[] WebpSignature = "WEBP"u8.ToArray();

    public static bool TryDetect(ReadOnlySpan<byte> content, out MediaFileFormat format)
    {
        format = default;
        if (content.IsEmpty || content.Length > MaxBytes) return false;

        if (content.Length >= 3 && content[0] == 0xFF && content[1] == 0xD8 && content[2] == 0xFF)
        {
            format = new MediaFileFormat("jpg", "image/jpeg");
            return true;
        }

        if (content.Length >= PngSignature.Length && content[..PngSignature.Length].SequenceEqual(PngSignature))
        {
            format = new MediaFileFormat("png", "image/png");
            return true;
        }

        if (content.Length >= 12 && content[..4].SequenceEqual(RiffSignature) && content.Slice(8, 4).SequenceEqual(WebpSignature))
        {
            format = new MediaFileFormat("webp", "image/webp");
            return true;
        }

        if (content.StartsWith("GIF87a"u8) || content.StartsWith("GIF89a"u8))
        {
            format = new MediaFileFormat("gif", "image/gif");
            return true;
        }

        return false;
    }

    public static bool TryFromExtension(string extension, out MediaFileFormat format)
    {
        format = extension switch
        {
            "jpg" => new MediaFileFormat("jpg", "image/jpeg"),
            "png" => new MediaFileFormat("png", "image/png"),
            "webp" => new MediaFileFormat("webp", "image/webp"),
            "gif" => new MediaFileFormat("gif", "image/gif"),
            _ => default
        };
        return !string.IsNullOrEmpty(format.Extension);
    }
}

public static class MediaObjectNameValidator
{
    private static readonly HashSet<string> GuidNamedPrefixes = new(StringComparer.Ordinal) { "avatars", "events" };
    private static readonly HashSet<string> WhiteLabelAssetNames = new(StringComparer.Ordinal) { "logo", "favicon" };

    public static bool TryValidate(string? objectName, out MediaFileFormat format)
    {
        format = default;
        if (string.IsNullOrWhiteSpace(objectName) || objectName.Length > 256 ||
            objectName[0] == '/' || objectName[^1] == '/' || objectName.Contains('\\') ||
            objectName.Contains("..", StringComparison.Ordinal) || objectName.Any(char.IsControl))
            return false;

        var segments = objectName.Split('/');
        if (segments.Length != 3 || !IsGuidSegment(segments[1]))
            return false;

        var dot = segments[2].LastIndexOf('.');
        if (dot <= 0 || dot != segments[2].IndexOf('.'))
            return false;

        var fileName = segments[2][..dot];
        if (GuidNamedPrefixes.Contains(segments[0]))
        {
            if (!IsGuidSegment(fileName)) return false;
        }
        else if (segments[0] == "white-labels")
        {
            if (!WhiteLabelAssetNames.Contains(fileName)) return false;
        }
        else return false;

        return MediaFileValidator.TryFromExtension(segments[2][(dot + 1)..], out format);
    }

    private static bool IsGuidSegment(string value) =>
        Guid.TryParseExact(value, "D", out _) || Guid.TryParseExact(value, "N", out _);
}
