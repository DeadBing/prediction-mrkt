using Microsoft.AspNetCore.Antiforgery;

namespace PredictionMarket.Api;

public static class AntiforgeryEndpointExtensions
{
    public static RouteHandlerBuilder RequireAntiforgery(this RouteHandlerBuilder builder)
    {
        builder.WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        // Middleware records the verdict but does not stop JSON handlers. Enforce it before any mutation.
        return builder.AddEndpointFilter((context, next) =>
            context.HttpContext.Features.Get<IAntiforgeryValidationFeature>()?.IsValid == true
                ? next(context)
                : ValueTask.FromResult<object?>(Results.BadRequest(new { error = "csrf_validation_failed" })));
    }
}
