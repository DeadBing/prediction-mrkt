using PredictionMarket.Infrastructure;
using PredictionMarket.Worker;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddPredictionMarketInfrastructure(builder.Configuration);
builder.Services.AddHostedService<Worker>();
await builder.Build().RunAsync();
