using PredictionMarket.Infrastructure;

namespace PredictionMarket.Worker;

/// <summary>
/// Explicit Worker entry point. Keeping it out of the global namespace prevents the executable's generated
/// top-level <c>Program</c> type from colliding with the API entry point in projects that reference both hosts.
/// </summary>
public static class WorkerProgram
{
    public static async Task Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddPredictionMarketInfrastructure(builder.Configuration);
        builder.Services.AddHostedService<Worker>();
        builder.Services.AddHostedService<TwelveDataQuoteWorker>();
        builder.Services.AddHostedService<PostgresLiveReferenceQuotePublisher>();
        await builder.Build().RunAsync();
    }
}
