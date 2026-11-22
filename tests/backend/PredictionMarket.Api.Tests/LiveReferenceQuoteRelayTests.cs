using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PredictionMarket.Api.Realtime;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Worker;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace PredictionMarket.Api.Tests;

public sealed class LiveReferenceQuoteRelayTests
{
    [Fact]
    public void SignalR_payload_uses_provider_tick_time_with_a_utc_z_suffix()
    {
        var quote = new LiveReferenceQuote("twelvedata", "EUR-USD",
            new DateTimeOffset(2026, 8, 13, 12, 0, 1, TimeSpan.Zero), 1.1734m);

        var payload = ReferencePriceEvent.From(quote);

        Assert.Equal("2026-08-13T12:00:01.0000000Z", payload.At);
        Assert.Equal(quote.Price, payload.Price);
    }

    [Theory]
    [InlineData("EUR-USD")]
    [InlineData("XAU-USD")]
    public void Hub_accepts_only_the_production_live_symbols(string symbol)
    {
        Assert.StartsWith($"reference:twelvedata:{symbol}:", MarketHub.ReferenceSymbolGroup(symbol));
    }

    [Theory]
    [InlineData("GBP-USD")]
    [InlineData("eur-usd")]
    [InlineData("")]
    public void Hub_rejects_legacy_alias_and_empty_symbols(string symbol)
    {
        Assert.Throws<HubException>(() => MarketHub.ReferenceSymbolGroup(symbol));
    }

    [Theory]
    [InlineData(-120_000, true)]
    [InlineData(-120_001, false)]
    [InlineData(5_000, true)]
    [InlineData(5_001, false)]
    public void Listener_buffers_only_ticks_inside_the_receive_time_window(
        int offsetMilliseconds,
        bool expected)
    {
        var now = new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
        var payload = LiveReferenceQuoteProtocol.Serialize(new LiveReferenceQuote(
            "twelvedata", "EUR-USD", now.AddMilliseconds(offsetMilliseconds), 1.1734m));
        var buffer = new LiveReferenceQuoteBuffer();

        Assert.Equal(expected, PostgresLiveReferenceQuoteListener.TryBufferNotification(
            LiveReferenceQuoteTransportOptions.ChannelName, payload, now, buffer));
        Assert.Equal(expected ? 1 : 0, buffer.Drain().Count);
    }

    [Fact]
    public void Listener_rejects_the_valid_payload_on_a_different_channel()
    {
        var now = new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
        var payload = LiveReferenceQuoteProtocol.Serialize(new LiveReferenceQuote(
            "twelvedata", "XAU-USD", now, 3_350m));
        var buffer = new LiveReferenceQuoteBuffer();

        Assert.False(PostgresLiveReferenceQuoteListener.TryBufferNotification(
            "prediction_market_reference_price_v2", payload, now, buffer));
        Assert.Empty(buffer.Drain());
    }

    [Fact]
    public async Task Explicitly_disabled_relay_terminates_both_services_before_connecting()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ReferenceQuotes:Enabled"] = "false", ["ForexAutomation:Enabled"] = "true",
            ["ConnectionStrings:Postgres"] = "Host=localhost;Port=1;Database=disabled;Timeout=1"
        }).Build();
        var options = LiveReferenceQuoteTransportOptions.Read(configuration);
        var quotes = new LiveReferenceQuoteBuffer();
        using var listener = new PostgresLiveReferenceQuoteListener(options, quotes, new RecordingSink(),
            TimeProvider.System, NullLogger<PostgresLiveReferenceQuoteListener>.Instance);
        using var publisher = new PostgresLiveReferenceQuotePublisher(options, quotes, TimeProvider.System,
            NullLogger<PostgresLiveReferenceQuotePublisher>.Instance);
        await listener.StartAsync(CancellationToken.None);
        await publisher.StartAsync(CancellationToken.None);
        await Task.WhenAll(listener.ExecuteTask!, publisher.ExecuteTask!).WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Postgres_notify_round_trip_reaches_validated_sink_when_configured()
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ReferenceQuotes:Enabled"] = "true", ["ConnectionStrings:Postgres"] = connectionString }).Build();
        var sink = new RecordingSink();
        var listener = new PostgresLiveReferenceQuoteListener(
            LiveReferenceQuoteTransportOptions.Read(configuration),
            new LiveReferenceQuoteBuffer(),
            sink,
            TimeProvider.System,
            NullLogger<PostgresLiveReferenceQuoteListener>.Instance);

        await listener.StartAsync(CancellationToken.None);
        try
        {
            var quote = new LiveReferenceQuote("twelvedata", "EUR-USD",
                DateTimeOffset.UtcNow.AddSeconds(-1), 1.1734m);
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while (!sink.Received.Task.IsCompleted)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT pg_notify(@channel, @payload)";
                command.Parameters.AddWithValue("channel", LiveReferenceQuoteTransportOptions.ChannelName);
                command.Parameters.AddWithValue("payload", LiveReferenceQuoteProtocol.Serialize(quote));
                await command.ExecuteNonQueryAsync(timeout.Token);
                await Task.WhenAny(sink.Received.Task, Task.Delay(250, timeout.Token));
            }

            Assert.Equal(quote, await sink.Received.Task.WaitAsync(timeout.Token));
        }
        finally
        {
            await listener.StopAsync(CancellationToken.None);
            listener.Dispose();
        }
    }

    [Fact]
    public async Task Postgres_listener_reconnects_after_its_session_is_terminated_when_configured()
    {
        var configured = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres");
        if (string.IsNullOrWhiteSpace(configured)) return;

        var applicationName = $"relay-listener-test-{Guid.NewGuid():N}";
        var listenerConnection = new NpgsqlConnectionStringBuilder(configured)
        {
            ApplicationName = applicationName
        }.ConnectionString;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ReferenceQuotes:Enabled"] = "true", ["ConnectionStrings:Postgres"] = listenerConnection }).Build();
        var sink = new SequenceSink();
        var listener = new PostgresLiveReferenceQuoteListener(
            LiveReferenceQuoteTransportOptions.Read(configuration),
            new LiveReferenceQuoteBuffer(),
            sink,
            TimeProvider.System,
            NullLogger<PostgresLiveReferenceQuoteListener>.Instance);

        await listener.StartAsync(CancellationToken.None);
        try
        {
            await using var sender = new NpgsqlConnection(configured);
            await sender.OpenAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var first = new LiveReferenceQuote("twelvedata", "XAU-USD",
                DateTimeOffset.UtcNow.AddSeconds(-2), 3_350m);
            Assert.Equal(first, await NotifyUntilReceivedAsync(sender, first, sink, timeout.Token));

            await using (var terminate = sender.CreateCommand())
            {
                terminate.CommandText = """
                    SELECT COALESCE(bool_or(pg_terminate_backend(pid)), false)
                    FROM pg_stat_activity
                    WHERE application_name = @application_name AND pid <> pg_backend_pid()
                    """;
                terminate.Parameters.AddWithValue("application_name", applicationName);
                Assert.True((bool)(await terminate.ExecuteScalarAsync(timeout.Token))!);
            }

            var afterReconnect = first with { At = first.At.AddSeconds(1), Price = 3_351m };
            Assert.Equal(afterReconnect,
                await NotifyUntilReceivedAsync(sender, afterReconnect, sink, timeout.Token));
        }
        finally
        {
            await listener.StopAsync(CancellationToken.None);
            listener.Dispose();
        }
    }

    [Fact]
    public async Task Worker_publisher_reaches_a_joined_real_signalr_client_through_postgres_when_configured()
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        var values = new Dictionary<string, string?>
        {
            ["ReferenceQuotes:Enabled"] = "true", ["ConnectionStrings:Postgres"] = connectionString,
            ["Cors:Enabled"] = "false"
        };
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(values)));
        using var client = factory.CreateClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var negotiate = await client.PostAsync(
            "/hubs/market/negotiate?negotiateVersion=1", new StringContent(string.Empty), timeout.Token);
        negotiate.EnsureSuccessStatusCode();
        using var negotiateJson = JsonDocument.Parse(await negotiate.Content.ReadAsStringAsync(timeout.Token));
        var connectionToken = negotiateJson.RootElement.GetProperty("connectionToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(connectionToken));

        using var socket = await factory.Server.CreateWebSocketClient().ConnectAsync(
            new Uri($"ws://localhost/hubs/market?id={Uri.EscapeDataString(connectionToken!)}"), timeout.Token);
        await SendSignalRAsync(socket, "{\"protocol\":\"json\",\"version\":1}", timeout.Token);
        Assert.Equal(JsonValueKind.Object, (await ReceiveSignalRFrameAsync(socket, timeout.Token)).ValueKind);
        await SendSignalRAsync(socket,
            "{\"type\":1,\"invocationId\":\"join\",\"target\":\"JoinReferenceSymbol\",\"arguments\":[\"EUR-USD\"]}",
            timeout.Token);
        var completion = await ReceiveSignalRFrameAsync(socket, timeout.Token,
            root => root.TryGetProperty("type", out var type) && type.GetInt32() == 3);
        Assert.Equal("join", completion.GetProperty("invocationId").GetString());
        Assert.False(completion.TryGetProperty("error", out _));

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var publisherBuffer = new LiveReferenceQuoteBuffer();
        var publisher = new PostgresLiveReferenceQuotePublisher(
            LiveReferenceQuoteTransportOptions.Read(configuration),
            publisherBuffer,
            TimeProvider.System,
            NullLogger<PostgresLiveReferenceQuotePublisher>.Instance);
        await publisher.StartAsync(timeout.Token);
        using var pumpCancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var pump = Task.Run(async () =>
        {
            var price = 1.1734m;
            while (!pumpCancellation.IsCancellationRequested)
            {
                publisherBuffer.TryRecord(new LiveReferenceQuote(
                    "twelvedata", "EUR-USD", DateTimeOffset.UtcNow, price += 0.0001m));
                await Task.Delay(200, pumpCancellation.Token);
            }
        }, pumpCancellation.Token);

        try
        {
            var invocation = await ReceiveSignalRFrameAsync(socket, timeout.Token,
                root => root.TryGetProperty("type", out var type) && type.GetInt32() == 1 &&
                        root.TryGetProperty("target", out var target) &&
                        target.GetString() == "referencePriceEvent");
            var payload = invocation.GetProperty("arguments")[0];
            Assert.Equal("twelvedata", payload.GetProperty("provider").GetString());
            Assert.Equal("EUR-USD", payload.GetProperty("symbol").GetString());
            Assert.EndsWith("Z", payload.GetProperty("at").GetString());
            Assert.True(payload.GetProperty("price").GetDecimal() > 0);
        }
        finally
        {
            pumpCancellation.Cancel();
            try { await pump; }
            catch (OperationCanceledException) { }
            await publisher.StopAsync(CancellationToken.None);
            publisher.Dispose();
        }
    }

    [Fact]
    public async Task Two_api_nodes_share_the_same_realtime_transport_when_a_backplane_is_configured()
    {
        var redis = Environment.GetEnvironmentVariable("PREMAREX_TEST_REDIS");
        if (string.IsNullOrWhiteSpace(redis)) return;
        WebApplicationFactory<Program> NewNode() => new WebApplicationFactory<Program>().WithWebHostBuilder(
            builder => builder.UseSetting("ConnectionStrings:SignalR", redis));
        await using var first = NewNode();
        await using var second = NewNode();
        using var peer = second.CreateClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var uri = new Uri("ws://localhost/hubs/market");
        using var socket = await first.Server.CreateWebSocketClient().ConnectAsync(uri, timeout.Token);
        await SendSignalRAsync(socket, "{\"protocol\":\"json\",\"version\":1}", timeout.Token);
        await ReceiveSignalRFrameAsync(socket, timeout.Token);
        var manager = second.Services.GetRequiredService<HubLifetimeManager<MarketHub>>();
        Assert.Contains("Redis", manager.GetType().Name);
        var notice = Guid.NewGuid().ToString();
        var context = second.Services.GetRequiredService<IHubContext<MarketHub>>();
        await context.Clients.All.SendAsync("replicaProbe", notice, timeout.Token);
        var result = await ReceiveSignalRFrameAsync(socket, timeout.Token, frame =>
            frame.TryGetProperty("target", out var target) && target.GetString() == "replicaProbe");
        Assert.Equal(notice, result.GetProperty("arguments")[0].GetString());
    }

    internal static async Task SendSignalRAsync(
        WebSocket socket,
        string json,
        CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(json + '\u001e');
        await socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken);
    }

    internal static async Task<JsonElement> ReceiveSignalRFrameAsync(
        WebSocket socket,
        CancellationToken cancellationToken,
        Func<JsonElement, bool>? predicate = null)
    {
        var buffer = new byte[8_192];
        while (true)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                    throw new WebSocketException("SignalR test socket closed before the expected frame.");
                message.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            var frames = Encoding.UTF8.GetString(message.ToArray())
                .Split('\u001e', StringSplitOptions.RemoveEmptyEntries);
            foreach (var frame in frames)
            {
                using var document = JsonDocument.Parse(frame);
                var root = document.RootElement;
                if (predicate is null || predicate(root)) return root.Clone();
            }
        }
    }

    private static async Task<LiveReferenceQuote> NotifyUntilReceivedAsync(
        NpgsqlConnection connection,
        LiveReferenceQuote quote,
        SequenceSink sink,
        CancellationToken cancellationToken)
    {
        // The listener drains on a one-second timer and the notify loop can deliver the previous quote more
        // than once. After a reconnect that leftover must not be mistaken for the new tick.
        while (true)
        {
            var received = sink.ReadAsync(cancellationToken).AsTask();
            while (!received.IsCompleted)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT pg_notify(@channel, @payload)";
                command.Parameters.AddWithValue("channel", LiveReferenceQuoteTransportOptions.ChannelName);
                command.Parameters.AddWithValue("payload", LiveReferenceQuoteProtocol.Serialize(quote));
                await command.ExecuteNonQueryAsync(cancellationToken);
                await Task.WhenAny(received, Task.Delay(250, cancellationToken));
            }

            var actual = await received;
            if (actual == quote) return actual;
        }
    }

    private sealed class RecordingSink : ILiveReferenceQuoteSink
    {
        public TaskCompletionSource<LiveReferenceQuote> Received { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task SendAsync(LiveReferenceQuote quote, CancellationToken cancellationToken)
        {
            Received.TrySetResult(quote);
            return Task.CompletedTask;
        }
    }

    private sealed class SequenceSink : ILiveReferenceQuoteSink
    {
        private readonly Channel<LiveReferenceQuote> received = Channel.CreateUnbounded<LiveReferenceQuote>();

        public Task SendAsync(LiveReferenceQuote quote, CancellationToken cancellationToken) =>
            received.Writer.WriteAsync(quote, cancellationToken).AsTask();

        public ValueTask<LiveReferenceQuote> ReadAsync(CancellationToken cancellationToken) =>
            received.Reader.ReadAsync(cancellationToken);
    }
}
