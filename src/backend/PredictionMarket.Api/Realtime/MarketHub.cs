using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Common;
using Microsoft.AspNetCore.SignalR;
using PredictionMarket.Infrastructure.Automation;

namespace PredictionMarket.Api.Realtime;

public sealed class MarketHub(PredictionMarket.Infrastructure.Persistence.PredictionMarketDbContext db, TimeProvider clock) : Hub
{
    public static string MarketGroup(Guid marketId) => $"market:{marketId:N}";
    public static string PrivateSessionGroup(Guid sessionId, string credentialVersion) => $"session:{sessionId:N}:{credentialVersion}";
    private static readonly string ReferenceInstance = Guid.NewGuid().ToString("N");
    public static string ReferenceSymbolGroup(string symbol)
    {
        if (!TwelveDataSymbols.IsSupportedInternalSymbol(symbol))
            throw new HubException("Unsupported live reference symbol.");
        return $"reference:twelvedata:{symbol}:{ReferenceInstance}";
    }

    public override async Task OnConnectedAsync()
    {
        var http = Context.GetHttpContext();
        if (http is not null && !await WhiteLabelContext.AcceptsVisitorsAsync(db, WhiteLabelContext.Effective(http), Context.ConnectionAborted))
        {
            Context.Abort();
            return;
        }
        if (Context.User?.Identity?.IsAuthenticated == true &&
            Guid.TryParse(Context.User.FindFirstValue(ClientSessionTracking.SessionClaim), out var sessionId) &&
            AuthEndpoints.ReadCredentialVersion(Context.User) is { } credentialVersion)
        {
            // Private membership is derived only from the authenticated cookie claim. Clients cannot
            // supply another user's id or join another user's group through a hub method.
            await Groups.AddToGroupAsync(Context.ConnectionId, PrivateSessionGroup(sessionId, credentialVersion));
        }

        await base.OnConnectedAsync();
    }

    public async Task JoinMarket(Guid marketId)
    {
        // Direct market snapshots are public for every published market, including hidden holdings a user can sell.
        if (!Context.Items.TryGetValue("markets", out var value) || value is not HashSet<Guid> subscriptions)
            Context.Items["markets"] = subscriptions = [];
        if (subscriptions.Contains(marketId)) return;
        var minute = clock.GetUtcNow().ToUnixTimeSeconds() / 60;
        var attempts = Context.Items.TryGetValue("market-join-window", out var window) && window is ValueTuple<long, int> previous && previous.Item1 == minute
            ? previous.Item2 : 0;
        if (subscriptions.Count >= 32 || attempts >= 64) throw new HubException("Market subscription is unavailable.");
        Context.Items["market-join-window"] = (minute, attempts + 1);
        if (!await db.Markets.AsNoTracking().AnyAsync(x => x.Id == marketId && x.Status != MarketStatus.Draft, Context.ConnectionAborted))
            throw new HubException("Market subscription is unavailable.");
        await Groups.AddToGroupAsync(Context.ConnectionId, MarketGroup(marketId));
        subscriptions.Add(marketId);
    }
    public async Task LeaveMarket(Guid marketId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, MarketGroup(marketId));
        if (Context.Items.TryGetValue("markets", out var markets)) (markets as HashSet<Guid>)?.Remove(marketId);
    }

    public Task JoinReferenceSymbol(string symbol)
        => Groups.AddToGroupAsync(Context.ConnectionId, ReferenceSymbolGroup(symbol));

    public Task LeaveReferenceSymbol(string symbol)
        => Groups.RemoveFromGroupAsync(Context.ConnectionId, ReferenceSymbolGroup(symbol));
}
