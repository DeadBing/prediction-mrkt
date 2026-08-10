using PredictionMarket.Api;

namespace PredictionMarket.Api.Tests;

public sealed class AccountingConcurrencyBoundaryTests
{
    [Fact]
    public void Shared_treasury_and_user_block_updates_are_serialized_by_row_lock()
    {
        Assert.Contains("Treasury", AuthEndpoints.TreasuryGrantLockSql, StringComparison.Ordinal);
        Assert.EndsWith("FOR UPDATE", AuthEndpoints.TreasuryGrantLockSql, StringComparison.Ordinal);
        Assert.EndsWith("FOR UPDATE", AdminReadEndpoints.BlockUserLockSql, StringComparison.Ordinal);
    }
}
