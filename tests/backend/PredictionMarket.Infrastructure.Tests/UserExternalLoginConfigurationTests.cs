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
        var login = model.FindEntityType(typeof(UserExternalLogin))!;

        Assert.True(user.FindProperty(nameof(User.PasswordHash))!.IsNullable);
        Assert.False(user.FindProperty(nameof(User.PasswordLoginEnabled))!.IsNullable);
        var passwordEmail = user.GetIndexes().Single(index =>
            index.Properties.Select(property => property.Name).SequenceEqual([nameof(User.NormalizedEmail)]));
        Assert.True(passwordEmail.IsUnique);
        Assert.Equal("\"PasswordLoginEnabled\"", passwordEmail.GetFilter());
        var passwordCredentialConstraint = Assert.Single(user.GetCheckConstraints(), constraint =>
            constraint.Name == "ck_users_password_credential");
        Assert.Equal(
            "\"PasswordLoginEnabled\" = (\"PasswordHash\" IS NOT NULL)",
            passwordCredentialConstraint.Sql);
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
