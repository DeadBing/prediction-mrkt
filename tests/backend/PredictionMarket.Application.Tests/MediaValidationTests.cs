using PredictionMarket.Application.Media;

namespace PredictionMarket.Application.Tests;

public sealed class MediaValidationTests
{
    [Theory]
    [MemberData(nameof(SupportedImages))]
    public void Detects_supported_image_format_from_magic_bytes_only(
        byte[] content,
        string expectedExtension,
        string expectedContentType)
    {
        var valid = MediaFileValidator.TryDetect(content, out var format);

        Assert.True(valid);
        Assert.Equal(expectedExtension, format.Extension);
        Assert.Equal(expectedContentType, format.ContentType);
    }

    [Fact]
    public void Rejects_empty_unknown_and_oversized_content()
    {
        Assert.False(MediaFileValidator.TryDetect([], out _));
        Assert.False(MediaFileValidator.TryDetect("not an image"u8, out _));
        Assert.False(MediaFileValidator.TryDetect("GIF8zz"u8, out _));
        Assert.False(MediaFileValidator.TryDetect(new byte[MediaFileValidator.MaxBytes + 1], out _));
    }

    [Theory]
    [InlineData("avatars/8f452ed0-7155-4c96-af47-6369d10dcc47/40d9eb66259642c78e2957ef2626bbbd.jpg", "image/jpeg")]
    [InlineData("events/8f452ed071554c96af476369d10dcc47/40d9eb66-2596-42c7-8e29-57ef2626bbbd.png", "image/png")]
    [InlineData("events/8f452ed0-7155-4c96-af47-6369d10dcc47/40d9eb66259642c78e2957ef2626bbbd.webp", "image/webp")]
    [InlineData("avatars/8f452ed0-7155-4c96-af47-6369d10dcc47/40d9eb66259642c78e2957ef2626bbbd.gif", "image/gif")]
    [InlineData("white-labels/8f452ed0-7155-4c96-af47-6369d10dcc47/logo.png", "image/png")]
    [InlineData("white-labels/8f452ed0-7155-4c96-af47-6369d10dcc47/favicon.webp", "image/webp")]
    public void Accepts_only_canonical_media_object_paths(string objectName, string expectedContentType)
    {
        var valid = MediaObjectNameValidator.TryValidate(objectName, out var format);

        Assert.True(valid);
        Assert.Equal(expectedContentType, format.ContentType);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/avatars/8f452ed0-7155-4c96-af47-6369d10dcc47/40d9eb66259642c78e2957ef2626bbbd.jpg")]
    [InlineData("avatars/8f452ed0-7155-4c96-af47-6369d10dcc47/../40d9eb66259642c78e2957ef2626bbbd.jpg")]
    [InlineData("avatars\\8f452ed0-7155-4c96-af47-6369d10dcc47\\40d9eb66259642c78e2957ef2626bbbd.jpg")]
    [InlineData("other/8f452ed0-7155-4c96-af47-6369d10dcc47/40d9eb66259642c78e2957ef2626bbbd.jpg")]
    [InlineData("avatars/{8f452ed0-7155-4c96-af47-6369d10dcc47}/40d9eb66259642c78e2957ef2626bbbd.jpg")]
    [InlineData("avatars/8f452ed0-7155-4c96-af47-6369d10dcc47/40d9eb66259642c78e2957ef2626bbbd.exe")]
    [InlineData("avatars/8f452ed0-7155-4c96-af47-6369d10dcc47/40d9eb66259642c78e2957ef2626bbbd.JPG")]
    [InlineData("avatars/8f452ed0-7155-4c96-af47-6369d10dcc47/40d9eb66259642c78e2957ef2626bbbd.jpg/extra")]
    [InlineData("white-labels/8f452ed0-7155-4c96-af47-6369d10dcc47/logo.svg")]
    [InlineData("white-labels/8f452ed0-7155-4c96-af47-6369d10dcc47/banner.png")]
    public void Rejects_traversal_and_noncanonical_media_object_paths(string objectName)
    {
        Assert.False(MediaObjectNameValidator.TryValidate(objectName, out _));
    }

    public static TheoryData<byte[], string, string> SupportedImages => new()
    {
        { [0xFF, 0xD8, 0xFF, 0xE0], "jpg", "image/jpeg" },
        { [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], "png", "image/png" },
        { [0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x45, 0x42, 0x50], "webp", "image/webp" },
        { [0x47, 0x49, 0x46, 0x38, 0x37, 0x61, 0x00, 0x00], "gif", "image/gif" },
        { [0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x00, 0x00], "gif", "image/gif" }
    };
}
