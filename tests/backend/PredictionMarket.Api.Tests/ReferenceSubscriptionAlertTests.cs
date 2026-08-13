using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Api;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed class ReferenceSubscriptionAlertTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 13, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_provider_that_streams_every_symbol_raises_nothing()
    {
        await using var db = CreateDb();
        await SeedAsync(db, health => health.RecordAcknowledgement(["EUR-USD", "XAU-USD"], [], Now));

        var alert = await AdminReadEndpoints.LoadReferenceSubscriptionAlertAsync(db, ForexEnabled(), CancellationToken.None);

        Assert.Equal("healthy", alert.Status);
        Assert.Equal(2, alert.ActiveCount);
        Assert.Equal(0, alert.FallbackCount);
        Assert.Null(alert.Detail);
    }

    [Fact]
    public async Task A_symbol_the_provider_cannot_stream_is_reported_as_a_warning_and_names_the_symbol()
    {
        await using var db = CreateDb();
        await SeedAsync(db, health => health.RecordAcknowledgement(["EUR-USD"], ["XAU-USD"], Now));

        var alert = await AdminReadEndpoints.LoadReferenceSubscriptionAlertAsync(db, ForexEnabled(), CancellationToken.None);

        // The platform keeps running on REST for that symbol, so the operator has to be told which one degraded.
        Assert.Equal("warning", alert.Status);
        Assert.Equal(1, alert.ActiveCount);
        Assert.Equal(1, alert.FallbackCount);
        Assert.Contains("XAU-USD", alert.Detail);
    }

    [Fact]
    public async Task A_session_that_never_connected_is_reported_as_failed_with_its_reason()
    {
        await using var db = CreateDb();
        await SeedAsync(db, health =>
        {
            health.RecordAcknowledgement(["EUR-USD", "XAU-USD"], [], Now);
            health.RecordDisconnected("WebSocketException: invalid api key", Now.AddMinutes(1));
        });

        var alert = await AdminReadEndpoints.LoadReferenceSubscriptionAlertAsync(db, ForexEnabled(), CancellationToken.None);

        Assert.Equal("failed", alert.Status);
        Assert.Equal(0, alert.ActiveCount);
        Assert.Equal(2, alert.FallbackCount);
        Assert.Contains("invalid api key", alert.Detail);
    }

    [Fact]
    public async Task A_worker_that_has_not_reported_yet_is_a_warning_rather_than_silence()
    {
        await using var db = CreateDb();

        var alert = await AdminReadEndpoints.LoadReferenceSubscriptionAlertAsync(db, ForexEnabled(), CancellationToken.None);

        Assert.Equal("warning", alert.Status);
        Assert.NotNull(alert.Detail);
    }

    [Fact]
    public async Task Nothing_is_reported_while_forex_automation_is_disabled()
    {
        await using var db = CreateDb();

        var alert = await AdminReadEndpoints.LoadReferenceSubscriptionAlertAsync(
            db, new ConfigurationBuilder().Build(), CancellationToken.None);

        Assert.Equal("healthy", alert.Status);
        Assert.Null(alert.Detail);
    }

    [Fact]
    public async Task The_jobs_snapshot_carries_the_reference_quote_row()
    {
        await using var db = CreateDb();
        await SeedAsync(db, health => health.RecordAcknowledgement(["EUR-USD"], ["XAU-USD"], Now));

        var jobs = await AdminReadEndpoints.LoadJobsAsync(db, Now, ForexEnabled(), CancellationToken.None);
        var row = Assert.Single(jobs,
            job => job.GetType().GetProperty("Id")!.GetValue(job) as string == "reference-quotes");

        Assert.Equal("warning", row.GetType().GetProperty("Status")!.GetValue(row));
        Assert.Equal(1, row.GetType().GetProperty("Failed")!.GetValue(row));
    }

    private static IConfiguration ForexEnabled() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["ForexAutomation:Enabled"] = "true" })
        .Build();

    private static async Task SeedAsync(PredictionMarketDbContext db, Action<ReferenceSubscriptionHealth> configure)
    {
        var health = ReferenceSubscriptionHealth.Create(ReferenceSubscriptionProviders.TwelveData, Now);
        configure(health);
        db.ReferenceSubscriptionHealth.Add(health);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"reference-subscription-{Guid.NewGuid():N}").Options);
}
