using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Trading;

public static class TradingEligibility
{
    internal static IQueryable<User> TradableUsers(PredictionMarketDbContext db) =>
        db.Users.Where(user => !user.IsBlocked && !db.Accounts.Any(login => login.Id == user.AccountId && login.IsBlocked) &&
            (user.WhiteLabelId == WhiteLabel.PlatformId || db.WhiteLabels.Any(label => label.Id == user.WhiteLabelId &&
                label.Status != WhiteLabelStatus.Suspended && label.DisabledAt == null)));

    public static IQueryable<WalletAccount> TradableWallets(PredictionMarketDbContext db)
    {
        var users = TradableUsers(db);
        return db.WalletAccounts.Where(wallet => wallet.OwnerUserId == null || users.Any(user => user.Id == wallet.OwnerUserId));
    }
}
