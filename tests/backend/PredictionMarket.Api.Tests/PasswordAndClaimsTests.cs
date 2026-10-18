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
        var storedHash = Assert.IsType<string>(user.Account!.PasswordHash);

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
        var cookieVersion = AuthEndpoints.CredentialVersion(user.Account!);

        Assert.True(AuthEndpoints.CredentialVersionMatches(user.Account!, cookieVersion));
        Assert.False(AuthEndpoints.CredentialVersionMatches(user.Account!, null));

        user.SetPasswordHash("password-hash-after-rotation", now.AddSeconds(1));

        Assert.False(AuthEndpoints.CredentialVersionMatches(user.Account!, cookieVersion));
        Assert.True(AuthEndpoints.CredentialVersionMatches(user.Account!, AuthEndpoints.CredentialVersion(user.Account!)));
    }

    [Fact]
    public void Credential_version_reader_prefers_current_claim_and_accepts_legacy_qanta_claim()
    {
        var now = DateTimeOffset.UtcNow;
        var user = User.Register("legacy@example.com", "legacy_test", "Legacy Test", now);
        user.SetPasswordHash("password-hash", now);
        var version = AuthEndpoints.CredentialVersion(user.Account!);
        var stale = AuthEndpoints.CredentialVersion(User.Register("other@example.com", "other", now).Account!);

        var legacyOnly = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(AuthEndpoints.LegacyCredentialVersionClaim, version)], "test"));
        Assert.Equal(version, AuthEndpoints.ReadCredentialVersion(legacyOnly));
        Assert.True(AuthEndpoints.CredentialVersionMatches(user.Account!, AuthEndpoints.ReadCredentialVersion(legacyOnly)));

        var both = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(AuthEndpoints.CredentialVersionClaim, version),
            new Claim(AuthEndpoints.LegacyCredentialVersionClaim, stale)
        ], "test"));
        Assert.Equal(version, AuthEndpoints.ReadCredentialVersion(both));

        Assert.Null(AuthEndpoints.ReadCredentialVersion(new ClaimsPrincipal(new ClaimsIdentity("test"))));
    }

    [Fact]
    public void Legacy_credential_claim_is_adopted_onto_the_current_claim_type()
    {
        var version = AuthEndpoints.CredentialVersion(User.Register("adopt@example.com", "adopt", DateTimeOffset.UtcNow).Account!);
        var legacy = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim(AuthEndpoints.LegacyCredentialVersionClaim, version)
        ], "test"));

        var adopted = Assert.IsType<ClaimsPrincipal>(AuthEndpoints.AdoptLegacyCredentialVersion(legacy));
        Assert.Equal(version, adopted.FindFirstValue(AuthEndpoints.CredentialVersionClaim));
        Assert.Null(adopted.FindFirst(AuthEndpoints.LegacyCredentialVersionClaim));

        var current = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(AuthEndpoints.CredentialVersionClaim, version)], "test"));
        Assert.Null(AuthEndpoints.AdoptLegacyCredentialVersion(current));
    }
}
