using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;

namespace PredictionMarket.Domain.Tests;

public sealed class UserIdentityTests
{
    [Fact]
    public void Registration_normalizes_email_and_admin_promotion_is_explicit()
    {
        var now = DateTimeOffset.UtcNow;
        var user = User.Register(" Trader@Example.com ", "Trader", now);
        user.SetPasswordHash("a-real-password-hasher-output", now);
        user.PromoteToAdmin(now);

        Assert.Equal("Trader@Example.com", user.Email);
        Assert.Equal("TRADER@EXAMPLE.COM", user.NormalizedEmail);
        Assert.Equal(UserRole.Admin, user.Role);
        Assert.NotEqual("", user.PasswordHash);
    }

    [Fact]
    public void Registration_normalizes_public_handle()
    {
        var user = User.Register("trader@example.com", "  Trader_42 ", "Trader", DateTimeOffset.UtcNow);

        Assert.Equal("trader_42", user.Profile.Handle);
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("кириллица")]
    [InlineData("bad-handle")]
    [InlineData("_starts_wrong")]
    public void Registration_rejects_invalid_handle(string handle)
    {
        Assert.Throws<DomainException>(() =>
            User.Register("trader@example.com", handle, "Trader", DateTimeOffset.UtcNow));
    }
}
