using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PredictionMarket.Application.Abstractions;

namespace PredictionMarket.Api.Tests;

public sealed class ResolutionCorrectionEndpointContractTests
{
    [Fact]
    public async Task Mapping_registers_read_models_and_three_csrf_protected_admin_commands()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IResolutionCorrectionService, StubService>();
        await using var app = builder.Build();

        app.MapResolutionCorrectionEndpoints();

        var routes = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(x => x.Endpoints).OfType<RouteEndpoint>()
            .ToDictionary(x => x.RoutePattern.RawText!, StringComparer.Ordinal);
        Assert.Equal(5, routes.Count);
        AssertGetAdmin(routes["/api/admin/resolution-incidents"]);
        AssertGetAdmin(routes["/api/admin/resolution-corrections"]);
        AssertPostAdmin(routes["/api/admin/markets/{id:guid}/resolution-corrections/preview"]);
        AssertPostAdmin(routes["/api/admin/resolution-corrections/{id:guid}/confirm"]);
        AssertPostAdmin(routes["/api/admin/resolution-corrections/{id:guid}/reject"]);
    }

    [Theory]
    [InlineData("Resolution correction was not found.", "resolution_correction_not_found", StatusCodes.Status404NotFound)]
    [InlineData("A different administrator must confirm the correction.", "second_admin_required", StatusCodes.Status409Conflict)]
    [InlineData("Resolution incident is not open for this correction.", "resolution_incident_not_open", StatusCodes.Status409Conflict)]
    [InlineData("Treasury balance is insufficient for resolution compensation.", "resolution_treasury_insufficient", StatusCodes.Status503ServiceUnavailable)]
    [InlineData("Correction evidence must be a valid JSON object.", "invalid_resolution_correction", StatusCodes.Status400BadRequest)]
    [InlineData("An economic-release market is corrected only as a whole group of three variants.",
        "economic_release_group_correction_required", StatusCodes.Status409Conflict)]
    [InlineData("A football-match market is corrected only as a whole group of three variants.",
        "football_match_group_correction_required", StatusCodes.Status409Conflict)]
    public void Domain_failures_have_stable_error_codes_and_http_statuses(
        string message,
        string expectedCode,
        int expectedStatus)
    {
        var contract = ResolutionCorrectionEndpoints.ErrorContractFor(message);
        Assert.Equal(expectedCode, contract.Code);
        Assert.Equal(expectedStatus, contract.Status);
    }

    private static void AssertPostAdmin(RouteEndpoint endpoint)
    {
        Assert.Contains("POST", endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods);
        Assert.Contains(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(),
            x => x.Policy == AuthPolicies.Admin);
        Assert.Contains(endpoint.Metadata, metadata =>
            metadata.GetType().Name.Contains("Antiforgery", StringComparison.OrdinalIgnoreCase));
    }

    private static void AssertGetAdmin(RouteEndpoint endpoint)
    {
        Assert.Contains("GET", endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods);
        Assert.Contains(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(),
            x => x.Policy == AuthPolicies.Admin);
    }

    private sealed class StubService : IResolutionCorrectionService
    {
        public Task<ResolutionCorrectionResult> ProposeAsync(
            ProposeResolutionCorrectionCommand command,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ResolutionCorrectionResult> ConfirmAsync(
            Guid correctionId,
            Guid confirmingAdminId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ResolutionCorrectionResult> RejectAsync(
            Guid correctionId,
            Guid rejectingAdminId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
