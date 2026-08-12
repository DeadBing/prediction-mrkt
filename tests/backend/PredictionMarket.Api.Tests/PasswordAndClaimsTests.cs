using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using PredictionMarket.Domain.Identity;

namespace PredictionMarket.Api.Tests;

public sealed class PasswordAndClaimsTests
{
    [Fact]
    public void Password_hasher_never_persists_plaintext_and_verifies_credentials()
    {
        var now = DateTimeOffset.UtcNow;
        var user = User.Register("user@example.com", "User", now);
        var hasher = new PasswordHasher<User>();
        var hash = hasher.HashPassword(user, "StrongPassword1!");
        user.SetPasswordHash(hash, now);
        var storedHash = Assert.IsType<string>(user.PasswordHash);

        Assert.NotEqual("StrongPassword1!", storedHash);
        Assert.NotEqual(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(user, storedHash, "StrongPassword1!"));
        Assert.Equal(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(user, storedHash, "wrong-password"));
    }

    [Fact]
    public void Authenticated_user_id_comes_from_name_identifier_claim()
    {
        var userId = Guid.NewGuid();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test"));
        Assert.Equal(userId, principal.GetUserId());
    }

    [Fact]
    public void Credential_version_invalidates_existing_cookie_claim_after_password_rotation()
    {
        var now = DateTimeOffset.UtcNow;
        var user = User.Register("admin@example.com", "admin_test", "Admin Test", now);
        user.SetPasswordHash("password-hash-before-rotation", now);
        var cookieVersion = AuthEndpoints.CredentialVersion(user);

        Assert.True(AuthEndpoints.CredentialVersionMatches(user, cookieVersion));
        Assert.False(AuthEndpoints.CredentialVersionMatches(user, null));

        user.SetPasswordHash("password-hash-after-rotation", now.AddSeconds(1));

        Assert.False(AuthEndpoints.CredentialVersionMatches(user, cookieVersion));
        Assert.True(AuthEndpoints.CredentialVersionMatches(user, AuthEndpoints.CredentialVersion(user)));
    }
}
