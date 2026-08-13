using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using PredictionMarket.Infrastructure.Automation;

namespace PredictionMarket.Api.Realtime;

public sealed class MarketHub : Hub
{
    public static string MarketGroup(Guid marketId) => $"market:{marketId:N}";
    public static string PrivateUserGroup(Guid userId) => $"user:{userId:N}";
    public static string ReferenceSymbolGroup(string symbol)
    {
        if (!TwelveDataSymbols.IsSupportedInternalSymbol(symbol))
            throw new HubException("Unsupported live reference symbol.");
        return $"reference:twelvedata:{symbol}";
    }

    public override async Task OnConnectedAsync()
    {
        if (Context.User?.Identity?.IsAuthenticated == true &&
            Guid.TryParse(Context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            // Private membership is derived only from the authenticated cookie claim. Clients cannot
            // supply another user's id or join another user's group through a hub method.
            await Groups.AddToGroupAsync(Context.ConnectionId, PrivateUserGroup(userId));
        }

        await base.OnConnectedAsync();
    }

    public Task JoinMarket(Guid marketId) => Groups.AddToGroupAsync(Context.ConnectionId, MarketGroup(marketId));
    public Task LeaveMarket(Guid marketId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, MarketGroup(marketId));

    public Task JoinReferenceSymbol(string symbol)
        => Groups.AddToGroupAsync(Context.ConnectionId, ReferenceSymbolGroup(symbol));

    public Task LeaveReferenceSymbol(string symbol)
        => Groups.RemoveFromGroupAsync(Context.ConnectionId, ReferenceSymbolGroup(symbol));
}
