using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Resolution;

namespace PredictionMarket.Api.Tests;

public sealed class DisputeEndpointContractTests
{
    [Fact]
    public void Eligibility_payload_uses_the_browser_contract_field_names()
    {
        var payload = new DisputeEligibilityResult(
            Guid.NewGuid(), Guid.NewGuid(), true, null, DateTimeOffset.UtcNow,
            12, 120_000, 50_000, 75_000, null);

        var json = JsonSerializer.SerializeToElement(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.True(json.GetProperty("isEligible").GetBoolean());
        Assert.Equal(12, json.GetProperty("eligibleQuantityAtClose").GetInt64());
        Assert.Equal(120_000, json.GetProperty("exposureAtomsAtClose").GetInt64());
        Assert.True(json.TryGetProperty("ineligibilityReason", out _));
    }

    [Fact]
    public async Task Mapping_registers_user_and_admin_dispute_routes_with_required_guards()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IDisputeWorkflowService, StubWorkflow>();
        builder.Services.AddDbContext<PredictionMarketDbContext>(options =>
            options.UseInMemoryDatabase($"dispute-endpoints-{Guid.NewGuid():N}"));
        await using var app = builder.Build();

        app.MapDisputeEndpoints();

        var routes = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(x => x.Endpoints)
            .OfType<RouteEndpoint>()
            .ToDictionary(x => x.RoutePattern.RawText!, StringComparer.Ordinal);
        Assert.Equal(6, routes.Count);
        AssertRoute(routes, "/api/markets/{id:guid}/dispute-eligibility", "GET", AuthPolicies.User);
        AssertRoute(routes, "/api/markets/{id:guid}/disputes", "POST", AuthPolicies.User);
        AssertRoute(routes, "/api/account/disputes", "GET", AuthPolicies.User);
        AssertRoute(routes, "/api/admin/disputes", "GET", AuthPolicies.Admin);
        AssertRoute(routes, "/api/admin/disputes/{id:guid}/accept", "POST", AuthPolicies.Admin);
        AssertRoute(routes, "/api/admin/disputes/{id:guid}/reject", "POST", AuthPolicies.Admin);

        var submission = routes["/api/markets/{id:guid}/disputes"];
        Assert.Equal(AuthPolicies.OrderRateLimit,
            submission.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName);
        Assert.Contains(submission.Metadata, metadata =>
            metadata.GetType().Name.Contains("Antiforgery", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(routes["/api/admin/disputes/{id:guid}/accept"].Metadata, metadata =>
            metadata.GetType().Name.Contains("Antiforgery", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(routes["/api/admin/disputes/{id:guid}/reject"].Metadata, metadata =>
            metadata.GetType().Name.Contains("Antiforgery", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(DisputeWorkflowErrors.MarketNotFound, StatusCodes.Status404NotFound)]
    [InlineData(DisputeWorkflowErrors.UserBlocked, StatusCodes.Status403Forbidden)]
    [InlineData(DisputeWorkflowErrors.MarketCloseSnapshotUnavailable, StatusCodes.Status409Conflict)]
    [InlineData(DisputeWorkflowErrors.ChallengeWindowClosed, StatusCodes.Status409Conflict)]
    [InlineData(DisputeWorkflowErrors.DisputeAlreadySubmitted, StatusCodes.Status409Conflict)]
    [InlineData(DisputeWorkflowErrors.AdminDecisionConflict, StatusCodes.Status409Conflict)]
    [InlineData(DisputeWorkflowErrors.InsufficientBondBalance, StatusCodes.Status422UnprocessableEntity)]
    [InlineData(DisputeWorkflowErrors.TreasuryConfigurationInvalid, StatusCodes.Status503ServiceUnavailable)]
    [InlineData(DisputeWorkflowErrors.InvalidReason, StatusCodes.Status400BadRequest)]
    public void Workflow_error_codes_have_stable_http_statuses(string code, int expectedStatus) =>
        Assert.Equal(expectedStatus, DisputeEndpoints.StatusCodeFor(code));

    private static void AssertRoute(
        IReadOnlyDictionary<string, RouteEndpoint> routes,
        string pattern,
        string method,
        string policy)
    {
        var endpoint = routes[pattern];
        Assert.Contains(method, endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods);
        Assert.Contains(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(), x => x.Policy == policy);
    }

    private sealed class StubWorkflow : IDisputeWorkflowService
    {
        public Task<DisputeEligibilityResult> GetEligibilityAsync(
            Guid userId,
            Guid marketId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<MarketDisputeResult> SubmitAsync(
            SubmitMarketDisputeCommand command,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<MarketDisputeResult> DecideAsync(
            DecideMarketDisputeCommand command,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
