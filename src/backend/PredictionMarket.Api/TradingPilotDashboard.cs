using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

internal static class TradingPilotDashboard
{
    internal sealed record Trace(DateTimeOffset At, string Bot, Guid? MarketId, string? MarketTitle,
        string Action, string Status, string? Detail);
    internal sealed record Snapshot(string Status, DateTimeOffset StartsAt, DateTimeOffset EndsAt,
        DateTimeOffset UpdatedAt, Guid[] WalletIds, int Markets, int EligibleNow, int Rejections, Trace[] Recent);
    internal sealed record Dashboard(string Status, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt,
        DateTimeOffset? UpdatedAt, int Accounts, int Markets, int EligibleNow, int Rejections, int Orders,
        int Trades, int BotVsBotTrades, int BotVsOtherTrades, long VolumeAtoms, long FeesAtoms, Trace[] Recent);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Dashboard Disabled = new("Disabled", null, null, null, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, []);

    internal static async Task<IResult> ReadAsync(HttpContext http, IConfiguration configuration,
        PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var path = configuration["TradingPilot:ReportPath"] ?? "/var/run/premarex-pilot/report.json";
        Snapshot? snapshot;
        try
        {
            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length > 256 * 1024) return Unavailable();
            snapshot = await JsonSerializer.DeserializeAsync<Snapshot>(input, Json, ct);
        }
        catch (FileNotFoundException) { return Results.Ok(Disabled); }
        catch (DirectoryNotFoundException) { return Results.Ok(Disabled); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return Unavailable(); }

        if (snapshot is null || snapshot.Status is not ("Running" or "Cleanup" or "Completed") ||
            snapshot.EndsAt <= snapshot.StartsAt || snapshot.WalletIds is not { Length: <= 3 } ||
            snapshot.Recent is not { Length: <= 100 } || snapshot.UpdatedAt < snapshot.StartsAt ||
            snapshot.Markets < 0 || snapshot.Rejections < 0 || snapshot.EligibleNow < 0 ||
            snapshot.Recent.Any(t => t is null || t.Action is not ("Scan" or "Place" or "Cancel" or "Connect" or "Stop") ||
                t.Status is not ("Ok" or "Skipped" or "Error") || t.Bot is null)) return Unavailable();

        return Results.Ok(await BuildAsync(snapshot, db, clock.GetUtcNow(), ct));
    }

    private static IResult Unavailable() => Results.Json(new { error = "trading_pilot_report_unavailable" }, statusCode: 503);

    internal static async Task<Dashboard> BuildAsync(Snapshot run, PredictionMarketDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var wallets = run.WalletIds.Distinct().ToArray();
        var status = run.Status;
        if (status != "Completed" && now - run.UpdatedAt >= TimeSpan.FromMinutes(5)) status = "Stale";
        else if (status == "Running" && now >= run.EndsAt) status = "Cleanup";

        var orderCount = 0;
        var internalTrades = 0;
        var externalTrades = 0;
        long gross = 0, fees = 0;
        if (wallets.Length > 0)
        {
            // Pilot wallets are dedicated to this run. Include any late fill while the last orders are being cancelled.
            var orders = db.Orders.Where(o => wallets.Contains(o.AccountId) && o.CreatedAt >= run.StartsAt);
            orderCount = await orders.CountAsync(ct);
            var groups = db.Fills.Where(f => f.CreatedAt >= run.StartsAt &&
                (wallets.Contains(f.BuyerAccountId) || (f.SellerAccountId.HasValue && wallets.Contains(f.SellerAccountId.Value))))
                .Select(f => f.ExecutionGroupId);
            var legs = from fill in db.Fills
                       join maker in db.Orders on fill.MakerOrderId equals maker.Id
                       join taker in db.Orders on fill.TakerOrderId equals taker.Id
                       where groups.Contains(fill.ExecutionGroupId)
                       select new { fill.ExecutionGroupId, fill.GrossAtoms,
                           Both = wallets.Contains(maker.AccountId) && wallets.Contains(taker.AccountId),
                           Fees = (wallets.Contains(fill.BuyerAccountId) ? fill.BuyerFeeAtoms : 0) +
                               (fill.SellerAccountId.HasValue && wallets.Contains(fill.SellerAccountId.Value) ? fill.SellerFeeAtoms : 0) };
            var totals = await legs.GroupBy(x => x.Both).Select(g => new { Both = g.Key,
                Trades = g.Select(x => x.ExecutionGroupId).Distinct().Count(), Gross = g.Sum(x => x.GrossAtoms),
                Fees = g.Sum(x => x.Fees) }).ToListAsync(ct);
            foreach (var row in totals)
            {
                if (row.Both) internalTrades = row.Trades;
                else externalTrades = row.Trades;
                gross += row.Gross;
                fees += row.Fees;
            }
        }
        return new(status, run.StartsAt, run.EndsAt, run.UpdatedAt, wallets.Length, run.Markets, run.EligibleNow,
            run.Rejections, orderCount, internalTrades + externalTrades, internalTrades, externalTrades, gross, fees, run.Recent);
    }
}
