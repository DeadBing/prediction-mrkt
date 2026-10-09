using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed partial class UserAdministrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Central_mm_defaults_off_and_saves_require_super_admin_csrf_confirmation_and_current_revision(bool postgres)
    {
        await using var host = await Host.CreateAsync(postgres);
        if (host is null) return;
        var plain = await host.SeedUserAsync(admin: true);
        var super = await host.SeedUserAsync(admin: true, superAdmin: true);
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            if (!await db.WalletAccounts.AnyAsync(x => x.Kind == WalletAccountKind.Treasury))
            {
                var wallet = WalletAccount.CreateSystem(WalletAccountKind.Treasury, "MM test treasury", DateTimeOffset.UtcNow);
                wallet.Credit(1_000_000, DateTimeOffset.UtcNow); db.Add(wallet); await db.SaveChangesAsync();
            }
        }
        using var regular = host.Client(); using var privileged = host.Client(); using var anonymous = host.Client();
        await LoginAsync(regular, plain.Email); await LoginAsync(privileged, super.Email);
        const string route = "/api/admin/market-making";
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(route)).StatusCode);
        var first = await privileged.GetFromJsonAsync<MarketMakingSnapshot>(route);
        Assert.Equal(SystemTradingSettings.ExchangeOnly, first!.Settings.Mode);
        Assert.Equal(3, first.Settings.QuoteLevels); Assert.Equal(4, first.Settings.BaseQuoteSize);
        Assert.True(first.CanManage); Assert.False((await regular.GetFromJsonAsync<MarketMakingSnapshot>(route))!.CanManage);
        var request = new MarketMakingSettingsRequest(0, SystemTradingSettings.ExchangeOnly,
            new(100_000, 100_000, 100_000, 1_000_000, 10_000_000, 10_000, 50_000, 100_000),
            3, 4, [], false, true, "Configure tested global envelope");
        Assert.Equal(HttpStatusCode.Forbidden, (await regular.PutAsJsonAsync(route, request)).StatusCode);
        privileged.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.BadRequest, (await privileged.PutAsJsonAsync(route, request)).StatusCode);
        await LoginAsync(privileged, super.Email);
        Assert.Equal(HttpStatusCode.Conflict, (await privileged.PutAsJsonAsync(route, request with { ConfirmRiskIncrease = false })).StatusCode);
        var response = await privileged.PutAsJsonAsync(route, request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        var saved = await response.Content.ReadFromJsonAsync<MarketMakingSnapshot>();
        Assert.Equal(1, saved!.Settings.Revision); Assert.Equal(request.Limits, saved.Settings.Limits);
        Assert.Equal(TimeSpan.Zero, saved.Metrics.DailyPeriodStart.Offset);
        Assert.Equal(HttpStatusCode.Conflict, (await privileged.PutAsJsonAsync(route, request)).StatusCode);
        await using var auditScope = host.Factory.Services.CreateAsyncScope();
        var auditDb = auditScope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        Assert.Single(await auditDb.RiskProfiles.Where(x => x.CategoryId == null).ToListAsync());
        Assert.Single(await auditDb.MarketMakingSettingsHistories.ToListAsync());
        Assert.Equal(1, await auditDb.OutboxMessages.CountAsync(x => x.Type == "admin.market-making-settings"));
    }
}
