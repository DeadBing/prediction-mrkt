using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Identity;

namespace PredictionMarket.Infrastructure.Tests;

/// <summary>
/// Pre-tenancy fixtures write the schema an older binary saw: no accounts, administrators or catalog access tables,
/// and no tenant columns on clients (ADR 0004 / 20261018121120_WhiteLabelTenancy).
/// </summary>
internal static class TenancyTestModel
{
    public static void IgnoreTenancy(ModelBuilder model)
    {
        var outbox = model.Entity<PredictionMarket.Domain.Integration.OutboxMessage>();
        outbox.Ignore(x => x.DispatchLeaseId);
        outbox.Ignore(x => x.NextDispatchAt);
        // Remove the relationships first: an ignored CLR property would otherwise come back as a shadow foreign key.
        var user = model.Entity<User>().Metadata;
        foreach (var foreignKey in user.GetForeignKeys()
                     .Where(x => x.PrincipalEntityType.ClrType == typeof(WhiteLabel) || x.PrincipalEntityType.ClrType == typeof(Account))
                     .ToList())
            user.RemoveForeignKey(foreignKey);
        model.Ignore<Account>(); model.Ignore<AdminAccount>(); model.Ignore<AdminRole>();
        model.Ignore<WhiteLabelCategoryAccess>(); model.Ignore<WhiteLabelEventAccess>();
        model.Entity<User>().Ignore(x => x.Account);
        model.Entity<User>().Ignore(x => x.AccountId); model.Entity<User>().Ignore(x => x.WhiteLabelId);
        model.Entity<UserProfile>().Ignore(x => x.WhiteLabelId);
        model.Entity<WhiteLabel>().Ignore(x => x.MarketsEnabled);
    }

    /// <summary>Marks legacy client rows as administrators, the way the previous release represented them.</summary>
    public static Task PromoteLegacyAdminsAsync(DbContext db, params Guid[] ids) =>
        db.Database.ExecuteSqlRawAsync("UPDATE users SET \"Role\" = 'Admin' WHERE \"Id\" = ANY({0})", [ids]);
}
