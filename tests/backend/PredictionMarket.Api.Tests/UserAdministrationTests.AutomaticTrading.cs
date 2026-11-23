using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed partial class UserAdministrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Automatic_configuration_is_off_revisioned_audited_and_requires_super_admin_and_csrf(bool postgres)
    {
        await using var host = await Host.CreateAsync(postgres);
        if (host is null) return;
        var plain = await host.SeedUserAsync(admin: true);
        var super = await host.SeedUserAsync(admin: true, superAdmin: true);
        using var regular = host.Client(); using var privileged = host.Client(); using var anonymous = host.Client();
        await LoginAsync(regular, plain.Email); await LoginAsync(privileged, super.Email);
        const string route = "/api/admin/automatic-market-making";
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(route)).StatusCode);
        var initial = await privileged.GetFromJsonAsync<AutomaticTradingSnapshot>(route);
        Assert.NotNull(initial); Assert.False(initial.RuntimeEnabled); Assert.False(initial.Defaults.AutomaticEnabled);
        Assert.Equal(200, initial.Defaults.LmsrB); Assert.Equal(100, initial.Defaults.MinimumPriceAtoms); Assert.Equal(9900, initial.Defaults.MaximumPriceAtoms);
        Assert.False((await regular.GetFromJsonAsync<AutomaticTradingSnapshot>(route))!.CanManage);
        var request = new AutomaticTradingSettingsRequest(initial.Revision, "Global", null,
            new Dictionary<string, JsonElement> { ["lmsrB"] = JsonSerializer.SerializeToElement(400) }, false,
            "Review LMSR before explicit activation");
        Assert.Equal(HttpStatusCode.Forbidden, (await regular.PutAsJsonAsync(route, request)).StatusCode);
        privileged.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.BadRequest, (await privileged.PutAsJsonAsync(route, request)).StatusCode);
        await LoginAsync(privileged, super.Email);
        var response = await privileged.PutAsJsonAsync(route, request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        var saved = await response.Content.ReadFromJsonAsync<AutomaticTradingSnapshot>();
        Assert.Equal(initial.Revision + 1, saved!.Revision);
        Assert.Equal(400, saved.Profiles.Single(x => x.Scope == "Global").Effective.LmsrB);
        Assert.Equal(HttpStatusCode.Conflict, (await privileged.PutAsJsonAsync(route, request)).StatusCode);
        var invalid = request with { ExpectedRevision = saved.Revision, Overrides = new Dictionary<string, JsonElement>
            { ["lmsrB"] = JsonSerializer.SerializeToElement(0) } };
        Assert.Equal(HttpStatusCode.Conflict, (await privileged.PutAsJsonAsync(route, invalid)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await privileged.GetAsync(route + "/history?limit=1000")).StatusCode);
        var history = await privileged.GetFromJsonAsync<AutomaticTradingHistoryPage>(route + "/history?source=ClassicMM");
        Assert.Empty(history!.Items); Assert.Equal(0, history.Total);
        await using var auditScope = host.Factory.Services.CreateAsyncScope();
        var db = auditScope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        Assert.Single(await db.AutomaticTradingSettingsHistories.ToListAsync());
        Assert.Single(await db.OutboxMessages.Where(x => x.Type == "admin.automatic-trading-settings").ToListAsync());
    }

    [Fact]
    public async Task Only_a_super_admin_with_csrf_can_reset_the_selected_loss_stop()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        if (host is null) return;
        var regularAdmin = await host.SeedUserAsync(admin: true);
        var super = await host.SeedUserAsync(admin: true, superAdmin: true);
        using var regular = host.Client();
        using var privileged = host.Client();
        await LoginAsync(regular, regularAdmin.Email);
        await LoginAsync(privileged, super.Email);
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var stop = AutomaticLossStop.Create("Global", "automatic_global_daily_stop_loss", DateTimeOffset.UtcNow.AddDays(-3));
        db.Add(stop);
        await db.SaveChangesAsync();
        await db.Database.MigrateAsync("20261122174331_OutboxDispatchLeases");
        await db.Database.MigrateAsync();
        var upgraded = await db.Set<AutomaticLossStop>().AsNoTracking().SingleAsync();
        Assert.NotEqual(Guid.Empty, upgraded.StopId);
        Assert.Equal(stop.Reason, upgraded.Reason);

        const string route = "/api/admin/automatic-market-making";
        const string resetRoute = route + "/loss-stops/reset";
        var snapshot = (await privileged.GetFromJsonAsync<AutomaticTradingSnapshot>(route))!;
        Assert.Equal(upgraded.StopId, Assert.Single(snapshot.LossStops!).StopId);
        var request = new AutomaticLossStopResetRequest("Global", null, upgraded.StopId, "Reviewed the realized losses");
        Assert.Equal(HttpStatusCode.Forbidden, (await regular.PostAsJsonAsync(resetRoute, request)).StatusCode);
        privileged.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.BadRequest, (await privileged.PostAsJsonAsync(resetRoute, request)).StatusCode);
        await LoginAsync(privileged, super.Email);
        var response = await privileged.PostAsJsonAsync(resetRoute, request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = (await response.Content.ReadFromJsonAsync<AutomaticTradingSnapshot>())!;
        Assert.Empty(after.LossStops!);
        Assert.Equal(snapshot.Revision, after.Revision);
        Assert.Equal(HttpStatusCode.Conflict, (await privileged.PostAsJsonAsync(resetRoute, request)).StatusCode);
        Assert.Single(await db.OutboxMessages.Where(x => x.Type == "admin.automatic-loss-stop-reset").ToListAsync());
    }
}
