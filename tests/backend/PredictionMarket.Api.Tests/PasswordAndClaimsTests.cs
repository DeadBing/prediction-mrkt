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
}
