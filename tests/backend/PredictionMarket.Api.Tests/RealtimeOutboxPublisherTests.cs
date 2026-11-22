using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PredictionMarket.Api.Realtime;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed class RealtimeOutboxPublisherTests
{
    [Fact]
    public async Task Retryable_failure_preserves_sequence_order()
    {
        await using var services = CreateServices();
        var now = new DateTimeOffset(2026, 8, 11, 12, 0, 0, TimeSpan.Zero);
        var poison = OutboxMessage.CreateSystem("broken", "not-json", now);
        var later = OutboxMessage.CreateSystem("later", "{}", now.AddSeconds(1));
        await SeedAsync(services, (poison, 1), (later, 2));

        var logger = new RecordingLogger<RealtimeOutboxPublisher>();
        var publisher = CreatePublisher(services, logger, maxAttempts: 3);

        var published = await publisher.PublishBatchAsync(CancellationToken.None);

        Assert.Equal(0, published);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var rows = await db.OutboxMessages.AsNoTracking().OrderBy(x => x.Sequence).ToListAsync();
        Assert.Equal(1, rows[0].Attempts);
        Assert.NotNull(rows[0].LastError);
        Assert.Null(rows[0].ProcessedAt);
        Assert.Equal(0, rows[1].Attempts);
        Assert.Null(rows[1].ProcessedAt);
        Assert.Contains(LogLevel.Error, logger.Levels);
        Assert.DoesNotContain(LogLevel.Critical, logger.Levels);
        Assert.True(rows[0].NextDispatchAt > DateTimeOffset.UtcNow);
        Assert.Null(rows[0].DispatchLeaseId);
        Assert.Null(rows[1].NextDispatchAt);
        Assert.Equal(0, await publisher.PublishBatchAsync(CancellationToken.None));
        Assert.Equal(1, (await db.OutboxMessages.AsNoTracking().SingleAsync(x => x.Id == poison.Id)).Attempts);
    }

    [Fact]
    public async Task Terminal_failure_is_retained_as_dead_letter_and_later_messages_continue()
    {
        await using var services = CreateServices();
        var now = new DateTimeOffset(2026, 8, 11, 12, 0, 0, TimeSpan.Zero);
        var poison = OutboxMessage.CreateSystem("broken", "not-json", now);
        poison.MarkFailed("first failure");
        poison.MarkFailed("second failure");
        var later = OutboxMessage.CreateSystem("later", "{}", now.AddSeconds(1));
        await SeedAsync(services, (poison, 1), (later, 2));

        var logger = new RecordingLogger<RealtimeOutboxPublisher>();
        var publisher = CreatePublisher(services, logger, maxAttempts: 3);

        var published = await publisher.PublishBatchAsync(CancellationToken.None);

        Assert.Equal(1, published);
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var rows = await db.OutboxMessages.AsNoTracking().OrderBy(x => x.Sequence).ToListAsync();
            Assert.Equal(3, rows[0].Attempts);
            Assert.NotNull(rows[0].LastError);
            Assert.Null(rows[0].ProcessedAt);
            Assert.NotNull(rows[1].ProcessedAt);
        }

        Assert.Contains(LogLevel.Critical, logger.Levels);

        // A durable dead letter remains queryable but is no longer eligible for delivery.
        Assert.Equal(0, await publisher.PublishBatchAsync(CancellationToken.None));
        await using var verificationScope = services.CreateAsyncScope();
        var verificationDb = verificationScope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        Assert.Equal(3, (await verificationDb.OutboxMessages.SingleAsync(x => x.Id == poison.Id)).Attempts);
    }

    private static ServiceProvider CreateServices()
    {
        var databaseName = Guid.NewGuid().ToString("N");
        var services = new ServiceCollection();
        services.AddDbContext<PredictionMarketDbContext>(options => options
            .UseInMemoryDatabase(databaseName)
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        return services.BuildServiceProvider();
    }

    private static RealtimeOutboxPublisher CreatePublisher(
        ServiceProvider services,
        RecordingLogger<RealtimeOutboxPublisher> logger,
        int maxAttempts)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Realtime:OutboxMaxAttempts"] = maxAttempts.ToString()
            })
            .Build();
        return new RealtimeOutboxPublisher(
            services.GetRequiredService<IServiceScopeFactory>(),
            null!,
            configuration,
            TimeProvider.System,
            logger);
    }

    private static async Task SeedAsync(
        ServiceProvider services,
        params (OutboxMessage Message, long Sequence)[] messages)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        foreach (var (message, sequence) in messages)
        {
            db.OutboxMessages.Add(message);
            db.Entry(message).Property(x => x.Sequence).CurrentValue = sequence;
        }

        await db.SaveChangesAsync();
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<LogLevel> Levels { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) => Levels.Add(logLevel);
    }
}
