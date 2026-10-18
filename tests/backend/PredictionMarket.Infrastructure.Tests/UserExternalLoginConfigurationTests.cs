using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class UserExternalLoginConfigurationTests
{
    [Fact]
    public void Relational_model_keeps_external_identity_unique_and_password_optional()
    {
        using var db = new PredictionMarketDbContext(new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only;Password=model_only")
            .Options);

        var model = db.GetService<IDesignTimeModel>().Model;
        var user = model.FindEntityType(typeof(User))!;
        var account = model.FindEntityType(typeof(Account))!;
        var login = model.FindEntityType(typeof(UserExternalLogin))!;

        // Credentials live on the account since ADR 0004; a client keeps a copy of the email for listings only.
        Assert.True(account.FindProperty(nameof(Account.PasswordHash))!.IsNullable);
        Assert.False(account.FindProperty(nameof(Account.PasswordLoginEnabled))!.IsNullable);
        Assert.Null(user.FindProperty("PasswordHash"));
        var passwordEmail = account.GetIndexes().Single(index =>
            index.Properties.Select(property => property.Name).SequenceEqual([nameof(Account.NormalizedEmail)]));
        Assert.True(passwordEmail.IsUnique);
        Assert.Equal("\"PasswordLoginEnabled\"", passwordEmail.GetFilter());
        var passwordCredentialConstraint = Assert.Single(account.GetCheckConstraints(), constraint =>
            constraint.Name == "ck_accounts_password_credential");
        Assert.Equal(
            "\"PasswordLoginEnabled\" = (\"PasswordHash\" IS NOT NULL)",
            passwordCredentialConstraint.Sql);
        var clientPerWhiteLabel = user.GetIndexes().Single(index =>
            index.Properties.Select(property => property.Name).SequenceEqual([nameof(User.AccountId), nameof(User.WhiteLabelId)]));
        Assert.True(clientPerWhiteLabel.IsUnique);
        Assert.Equal("user_external_logins", login.GetTableName());
        Assert.Equal(
            [nameof(UserExternalLogin.Provider), nameof(UserExternalLogin.ProviderSubject)],
            login.FindPrimaryKey()!.Properties.Select(property => property.Name));
        Assert.Equal(50, login.FindProperty(nameof(UserExternalLogin.Provider))!.GetMaxLength());
        Assert.Equal(255, login.FindProperty(nameof(UserExternalLogin.ProviderSubject))!.GetMaxLength());

        var oneProviderPerUser = login.GetIndexes().Single(index =>
            index.Properties.Select(property => property.Name)
                .SequenceEqual([nameof(UserExternalLogin.UserId), nameof(UserExternalLogin.Provider)]));
        Assert.True(oneProviderPerUser.IsUnique);

        var userForeignKey = login.GetForeignKeys().Single();
        Assert.Equal(typeof(User), userForeignKey.PrincipalEntityType.ClrType);
        Assert.Equal(DeleteBehavior.Cascade, userForeignKey.DeleteBehavior);
    }
}
