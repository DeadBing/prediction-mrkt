using Microsoft.AspNetCore.Antiforgery;

namespace PredictionMarket.Api;

public static class AntiforgeryEndpointExtensions
{
    public const string InvalidTokenError = "invalid_antiforgery_token";

    public static RouteHandlerBuilder RequireAntiforgery(this RouteHandlerBuilder builder)
    {
        builder.WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        builder.AddEndpointFilter(ValidateAsync);
        return builder;
    }

    public static IResult InvalidTokenResult() => Results.Problem(
        statusCode: StatusCodes.Status400BadRequest,
        title: "Antiforgery validation failed",
        detail: "A valid antiforgery token is required in the X-CSRF-TOKEN header.",
        extensions: new Dictionary<string, object?> { ["error"] = InvalidTokenError });

    private static async ValueTask<object?> ValidateAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        // UseAntiforgery only records a verdict on IAntiforgeryValidationFeature; short-circuiting is
        // done by the parameter binder, which exists only for form-bound endpoints. It also skips
        // methods it does not treat as form submissions, so DELETE never gets a verdict at all.
        var validation = http.Features.Get<IAntiforgeryValidationFeature>();
        if (validation is null)
        {
            try
            {
                await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http);
            }
            catch (AntiforgeryValidationException)
            {
                return InvalidTokenResult();
            }
        }
        else if (!validation.IsValid)
        {
            return InvalidTokenResult();
        }

        return await next(context);
    }
}
