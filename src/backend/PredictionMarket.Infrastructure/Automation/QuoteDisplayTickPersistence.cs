using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Automation;

namespace PredictionMarket.Infrastructure.Automation;

/// <summary>
/// Upserts the same coalesced last-price samples the live relay publishes. Persistence is best-effort and
/// display-only: a missing table during rolling deploy must not stop NOTIFY.
/// </summary>
public static class QuoteDisplayTickPersistence
{
    public const int PruneBatchSize = 500;
    public const int MaxPruneBatches = 100;

    public static async Task UpsertAsync(
        NpgsqlConnection connection,
        LiveReferenceQuote quote,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!LiveReferenceQuoteProtocol.IsValid(quote))
            throw new ArgumentException("Live reference quote is invalid.", nameof(quote));

        var tick = QuoteDisplayTick.Create(quote.Provider, quote.Symbol, quote.At, quote.Price);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO quote_display_ticks ("Id", "Provider", "Symbol", "At", "Price")
            VALUES (@id, @provider, @symbol, @at, @price)
            ON CONFLICT ("Provider", "Symbol", "At") DO UPDATE SET "Price" = EXCLUDED."Price"
            """;
        command.Parameters.AddWithValue("id", tick.Id);
        command.Parameters.AddWithValue("provider", tick.Provider);
        command.Parameters.AddWithValue("symbol", tick.Symbol);
        command.Parameters.AddWithValue("at", tick.At);
        command.Parameters.AddWithValue("price", tick.Price);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public static async Task<int> PruneExpiredAsync(
        NpgsqlConnection connection,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var total = 0;
        for (var batch = 0; batch < MaxPruneBatches; batch++)
        {
            var deleted = await PruneAsync(connection, now, cancellationToken);
            total += deleted;
            if (deleted < PruneBatchSize)
                return total;
        }

        return total;
    }

    public static async Task<int> PruneAsync(
        NpgsqlConnection connection,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var cutoff = now.ToUniversalTime() - ReferenceHistoryPolicy.DisplayTickRetention;
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            DELETE FROM quote_display_ticks
            WHERE ctid IN (
                SELECT ctid FROM quote_display_ticks
                WHERE "At" < @cutoff
                LIMIT {PruneBatchSize}
            )
            """;
        command.Parameters.AddWithValue("cutoff", cutoff);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
