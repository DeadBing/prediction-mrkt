using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Operations;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

internal static class ClientSessionTracking
{
    internal const string SessionClaim = "premarex:session";
    private const string DeviceCookie = "premarex_device";

    internal static Task<Guid> StartAsync(HttpContext context, User user, bool recordLogin = true) =>
        StartAsync(context, user.Id, user.PasswordLoginEnabled, recordLogin);

    internal static async Task<Guid> StartAsync(HttpContext context, Guid userId, bool passwordLoginEnabled, bool recordLogin = true)
    {
        var db = context.RequestServices.GetRequiredService<PredictionMarketDbContext>();
        var now = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        var protector = context.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector("Premarex.Device.v1");
        string? deviceId = null;
        if (context.Request.Cookies.TryGetValue(DeviceCookie, out var cookie))
        {
            try { deviceId = protector.Unprotect(cookie); }
            catch (CryptographicException) { }
        }
        if (deviceId is not { Length: 32 })
        {
            deviceId = Guid.NewGuid().ToString("N");
            context.Response.Cookies.Append(DeviceCookie, protector.Protect(deviceId), new CookieOptions
            { HttpOnly = true, Secure = context.Request.IsHttps || context.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<CookieAuthenticationOptions>>()
                .Get(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme).Cookie.SecurePolicy == CookieSecurePolicy.Always, SameSite = SameSiteMode.Lax, Path = "/", MaxAge = TimeSpan.FromDays(365) });
        }
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var agent = context.Request.Headers.UserAgent.ToString();
        var session = ClientSession.Create(userId, ip, agent, passwordLoginEnabled ? "Password" : "Google", deviceId, now);
        db.ClientSessions.Add(session);
        if (recordLogin) db.ClientLogins.Add(ClientLogin.Create(userId, ip, agent, true, now));
        await db.SaveChangesAsync(context.RequestAborted);
        return session.Id;
    }

    internal static async Task FailedAsync(HttpContext context, Guid? userId)
    {
        var db = context.RequestServices.GetRequiredService<PredictionMarketDbContext>();
        db.ClientLogins.Add(ClientLogin.Create(userId, context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            context.Request.Headers.UserAgent.ToString(), false, context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow()));
        await db.SaveChangesAsync(context.RequestAborted);
    }

    internal static async Task<bool> ValidateAsync(CookieValidatePrincipalContext context, Guid userId, bool passwordLoginEnabled)
    {
        var db = context.HttpContext.RequestServices.GetRequiredService<PredictionMarketDbContext>();
        var now = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        if (!Guid.TryParse(context.Principal?.FindFirstValue(SessionClaim), out var id))
        {
            // Old binaries can still issue valid cookies during a rolling deployment. Adopt at the first
            // authenticated request without inventing a historical successful login.
            id = await StartAsync(context.HttpContext, userId, passwordLoginEnabled, recordLogin: false);
            var identity = new ClaimsIdentity(context.Principal!.Identity as ClaimsIdentity);
            identity.AddClaim(new Claim(SessionClaim, id.ToString()));
            context.ReplacePrincipal(new ClaimsPrincipal(identity)); context.ShouldRenew = true;
            return true;
        }
        var session = await db.ClientSessions.SingleOrDefaultAsync(x => x.Id == id && x.UserId == userId, context.HttpContext.RequestAborted);
        if (session is null || session.RevokedAt != null || session.ExpiresAt <= now) return false;
        if (session.LastActiveAt <= now.AddMinutes(-1))
        {
            session.Touch(now); context.ShouldRenew = true;
            await db.SaveChangesAsync(context.HttpContext.RequestAborted);
        }
        return true;
    }

    internal static async Task EndAsync(HttpContext context)
    {
        if (!Guid.TryParse(context.User.FindFirstValue(SessionClaim), out var id)) return;
        var db = context.RequestServices.GetRequiredService<PredictionMarketDbContext>();
        var session = await db.ClientSessions.SingleOrDefaultAsync(x => x.Id == id, context.RequestAborted);
        if (session is null) return;
        session.Revoke(context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow());
        await db.SaveChangesAsync(context.RequestAborted);
    }
}
