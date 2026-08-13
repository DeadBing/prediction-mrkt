using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Api;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Infrastructure.Automation;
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

        var alert = await LoadAsync(db);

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

        var alert = await LoadAsync(db);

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

        var alert = await LoadAsync(db, Now.AddMinutes(1));

        Assert.Equal("failed", alert.Status);
        Assert.Equal(0, alert.ActiveCount);
        Assert.Equal(2, alert.FallbackCount);
        Assert.Contains("invalid api key", alert.Detail);
    }

    [Fact]
    public async Task A_worker_that_has_not_reported_yet_is_a_warning_rather_than_silence()
    {
        await using var db = CreateDb();

        var alert = await LoadAsync(db);

        Assert.Equal("warning", alert.Status);
        Assert.NotNull(alert.Detail);
    }

    [Fact]
    public async Task Nothing_is_reported_while_forex_automation_is_disabled()
    {
        await using var db = CreateDb();

        var alert = await AdminReadEndpoints.LoadReferenceSubscriptionAlertAsync(
            db, new ConfigurationBuilder().Build(), Now, CancellationToken.None);

        Assert.Equal("healthy", alert.Status);
        Assert.Null(alert.Detail);
    }

    [Fact]
    public async Task The_non_secret_observability_flag_overrides_the_worker_automation_setting()
    {
        await using var db = CreateDb();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ForexAutomation:Enabled"] = "true",
            ["ReferenceQuotes:Enabled"] = "false"
        }).Build();

        var alert = await AdminReadEndpoints.LoadReferenceSubscriptionAlertAsync(
            db, configuration, Now, CancellationToken.None);

        Assert.Equal("healthy", alert.Status);
        Assert.Null(alert.Detail);
    }

    [Fact]
    public async Task A_connected_snapshot_older_than_the_bounded_lease_is_failed_not_healthy()
    {
        await using var db = CreateDb();
        await SeedAsync(db, health => health.RecordAcknowledgement(["EUR-USD", "XAU-USD"], [], Now));

        var alert = await LoadAsync(db, Now + AdminReadEndpoints.ReferenceSubscriptionLease + TimeSpan.FromTicks(1));

        Assert.Equal("failed", alert.Status);
        Assert.Equal(0, alert.ActiveCount);
        Assert.Equal(2, alert.FallbackCount);
        Assert.Contains("устарел", alert.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_connected_snapshot_at_the_lease_boundary_is_still_current()
    {
        await using var db = CreateDb();
        await SeedAsync(db, health => health.RecordAcknowledgement(["EUR-USD", "XAU-USD"], [], Now));

        var alert = await LoadAsync(db, Now + AdminReadEndpoints.ReferenceSubscriptionLease);

        Assert.Equal("healthy", alert.Status);
    }

    [Fact]
    public void Provider_secret_redaction_covers_raw_and_uri_escaped_forms()
    {
        const string secret = "abc+/=?&xyz";
        var encoded = Uri.EscapeDataString(secret);
        var reason = $"WebSocket failed with raw {secret} and encoded {encoded}";

        var redacted = ReferenceSubscriptionHealthPolicy.RedactFailureReason(reason, secret);

        Assert.DoesNotContain(secret, redacted, StringComparison.Ordinal);
        Assert.DoesNotContain(encoded, redacted, StringComparison.Ordinal);
        Assert.Contains("[redacted]", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void Subscription_health_lease_refresh_requires_connected_ack_and_is_throttled()
    {
        Assert.False(ReferenceSubscriptionHealthPolicy.ShouldRefresh(
            connected: true, pendingSymbolCount: 2, lastAttemptedAt: null, receivedAt: Now));
        Assert.False(ReferenceSubscriptionHealthPolicy.ShouldRefresh(
            connected: false, pendingSymbolCount: 0, lastAttemptedAt: null, receivedAt: Now));
        Assert.True(ReferenceSubscriptionHealthPolicy.ShouldRefresh(
            connected: true, pendingSymbolCount: 0, lastAttemptedAt: null, receivedAt: Now));
        Assert.False(ReferenceSubscriptionHealthPolicy.ShouldRefresh(
            connected: true, pendingSymbolCount: 0, lastAttemptedAt: Now,
            receivedAt: Now + ReferenceSubscriptionHealthPolicy.RefreshInterval - TimeSpan.FromTicks(1)));
        Assert.True(ReferenceSubscriptionHealthPolicy.ShouldRefresh(
            connected: true, pendingSymbolCount: 0, lastAttemptedAt: Now,
            receivedAt: Now + ReferenceSubscriptionHealthPolicy.RefreshInterval));
    }

    [Fact]
    public void Worker_health_refresh_and_shutdown_writes_are_bounded()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), ReferenceSubscriptionHealthPolicy.RefreshInterval);
        Assert.Equal(TimeSpan.FromSeconds(5), ReferenceSubscriptionHealthPolicy.ShutdownWriteTimeout);
    }

    [Fact]
    public async Task The_jobs_snapshot_carries_the_reference_quote_row()
    {
        await using var db = CreateDb();
        await SeedAsync(db, health => health.RecordAcknowledgement(["EUR-USD"], ["XAU-USD"], Now));

        var jobs = await AdminReadEndpoints.LoadJobsAsync(db, Now, ReferenceQuotesEnabled(), CancellationToken.None);
        var row = Assert.Single(jobs,
            job => job.GetType().GetProperty("Id")!.GetValue(job) as string == "reference-quotes");

        Assert.Equal("warning", row.GetType().GetProperty("Status")!.GetValue(row));
        Assert.Equal(1, row.GetType().GetProperty("Failed")!.GetValue(row));
    }

    private static IConfiguration ReferenceQuotesEnabled() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["ReferenceQuotes:Enabled"] = "true" })
        .Build();

    private static Task<AdminReadEndpoints.ReferenceSubscriptionAlert> LoadAsync(
        PredictionMarketDbContext db, DateTimeOffset? now = null) =>
        AdminReadEndpoints.LoadReferenceSubscriptionAlertAsync(
            db, ReferenceQuotesEnabled(), now ?? Now, CancellationToken.None);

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
