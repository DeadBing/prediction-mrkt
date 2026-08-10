using Microsoft.AspNetCore.Antiforgery;

namespace PredictionMarket.Api;

public static class AntiforgeryEndpointExtensions
{
    public static RouteHandlerBuilder RequireAntiforgery(this RouteHandlerBuilder builder)
    {
        builder.WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        return builder;
    }
}
