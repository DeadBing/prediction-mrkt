using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;

namespace PredictionMarket.Domain.Tests;

public sealed class UserIdentityTests
{
    [Fact]
    public void Registration_normalizes_email_and_keeps_credentials_on_the_account()
    {
        var now = DateTimeOffset.UtcNow;
        var user = User.Register(" Trader@Example.com ", "Trader", now);
        user.SetPasswordHash("a-real-password-hasher-output", now);

        Assert.Equal("Trader@Example.com", user.Email);
        Assert.Equal("TRADER@EXAMPLE.COM", user.NormalizedEmail);
        Assert.True(user.PasswordLoginEnabled);
        Assert.Equal(UserRole.User, user.Role);
        Assert.Equal(user.Id, user.AccountId);
        Assert.Equal(PredictionMarket.Domain.Branding.WhiteLabel.PlatformId, user.WhiteLabelId);
        Assert.Equal("a-real-password-hasher-output", user.Account!.PasswordHash);
    }

    [Fact]
    public void Registration_normalizes_public_handle()
    {
        var user = User.Register("trader@example.com", "  Trader_42 ", "Trader", DateTimeOffset.UtcNow);

        Assert.Equal("trader_42", user.Profile.Handle);
    }

    [Fact]
    public void Provider_registration_starts_without_a_password_and_uses_a_high_entropy_handle()
    {
        var user = User.RegisterExternal("oauth@example.com", "OAuth User", DateTimeOffset.UtcNow);

        Assert.Null(user.Account!.PasswordHash);
        Assert.False(user.PasswordLoginEnabled);
        Assert.Matches("^user_[0-9a-f]{19}$", user.Profile.Handle);
        Assert.Equal(24, user.Profile.Handle.Length);
    }

    [Fact]
    public void External_only_account_rejects_implicit_password_credentials()
    {
        var user = User.RegisterExternal("oauth@example.com", "OAuth User", DateTimeOffset.UtcNow);

        Assert.Throws<DomainException>(() =>
            user.SetPasswordHash("a-real-password-hasher-output", DateTimeOffset.UtcNow));
    }

    [Fact]
    public void External_login_keeps_the_provider_subject_as_a_stable_opaque_identifier()
    {
        var userId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        var login = UserExternalLogin.Create(userId, "Google", "Subject-With-Case", now);

        Assert.Equal(userId, login.UserId);
        Assert.Equal("Google", login.Provider);
        Assert.Equal("Subject-With-Case", login.ProviderSubject);
        Assert.Equal(now, login.CreatedAt);
    }

    [Theory]
    [InlineData("", "subject")]
    [InlineData("Google", "")]
    public void External_login_rejects_missing_provider_identity(string provider, string providerSubject)
    {
        Assert.Throws<DomainException>(() =>
            UserExternalLogin.Create(Guid.NewGuid(), provider, providerSubject, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void External_login_rejects_empty_user_id_and_oversized_provider_identity()
    {
        var now = DateTimeOffset.UtcNow;

        Assert.Throws<DomainException>(() => UserExternalLogin.Create(Guid.Empty, "Google", "subject", now));
        Assert.Throws<DomainException>(() => UserExternalLogin.Create(Guid.NewGuid(), new string('p', 51), "subject", now));
        Assert.Throws<DomainException>(() => UserExternalLogin.Create(Guid.NewGuid(), "Google", new string('s', 256), now));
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
