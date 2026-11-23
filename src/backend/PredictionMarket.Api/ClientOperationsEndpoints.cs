using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Operations;
using PredictionMarket.Infrastructure.Operations;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

public static partial class ClientOperationsEndpoints
{
    public static IEndpointRouteBuilder MapClientOperationsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup("/api/admin/clients").RequireAuthorization(AuthPolicies.Admin).WithTags("Client operations");
        var account = endpoints.MapGroup("/api/account").RequireAuthorization(AuthPolicies.User);
        foreach (var group in new[] { admin, account }) group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(context); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "operations_revision_conflict" }); }
            catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            { return Results.Conflict(new { error = "operations_duplicate_request" }); }
        });
        // Every client read and command is scoped to the administrator's white label (ADR 0004): lists query only
        // that white label's clients, and a row reached by ID outside the scope is 404 exactly like a missing row.
        admin.MapGet("/users", UsersAsync).RequirePermission(AdminPermissions.UsersRead);
        admin.MapGet("/documents", DocumentsAsync).RequirePermission(AdminPermissions.DocumentsRead);
        admin.MapGet("/payments", PaymentsAsync).RequirePermission(AdminPermissions.PaymentsRead);
        admin.MapGet("/support", ConversationsAsync).RequirePermission(AdminPermissions.SupportRead);
        admin.MapGet("/sessions", SessionsAsync).RequirePermission(AdminPermissions.SessionsRead);
        admin.MapGet("/logins", LoginsAsync).RequirePermission(AdminPermissions.SessionsRead);
        admin.MapGet("/crosses", CrossesAsync).RequirePermission(AdminPermissions.CrossesRead);
        admin.MapGet("/risk", RiskAsync).RequirePermission(AdminPermissions.RiskRead);
        admin.MapGet("/risk/rules", async (PredictionMarketDbContext db, CancellationToken ct) => Results.Ok(await db.ClientRiskRules.AsNoTracking().OrderBy(x => x.Code).ToListAsync(ct)))
            .RequirePermission(AdminPermissions.RiskRead);
        admin.MapGet("/dashboard", DashboardAsync).RequirePermission(AdminPermissions.DashboardRead);
        admin.MapGet("/statistics", StatisticsAsync).RequirePermission(AdminPermissions.StatisticsRead);
        admin.MapPut("/users/{id:guid}/details", UpdateDetailsAsync).RequirePermission(AdminPermissions.UsersManage).RequireAntiforgery();
        admin.MapPost("/documents", UploadDocumentAsync).WithMetadata(new RequestSizeLimitAttribute(6_000_000), new RequestFormLimitsAttribute { MultipartBodyLengthLimit = 6_000_000 })
            .RequirePermission(AdminPermissions.DocumentsManage).RequireAntiforgery().RequireRateLimiting(AuthPolicies.MediaRateLimit);
        admin.MapGet("/documents/{id:guid}/file", DownloadDocumentAsync).RequirePermission(AdminPermissions.DocumentsRead);
        admin.MapPost("/documents/{id:guid}/review", ReviewDocumentAsync).RequirePermission(AdminPermissions.DocumentsManage).RequireAntiforgery();
        admin.MapPost("/payments", RequestPaymentAsync).RequirePermission(AdminPermissions.PaymentsManage).RequireAntiforgery();
        admin.MapPost("/payments/{id:guid}/review", ReviewPaymentAsync).RequirePermission(AdminPermissions.PaymentsManage).RequireAntiforgery();
        admin.MapPost("/support", OpenConversationAsync).RequirePermission(AdminPermissions.SupportManage).RequireAntiforgery();
        admin.MapGet("/support/{id:guid}", ConversationAsync).RequirePermission(AdminPermissions.SupportRead);
        admin.MapPost("/support/{id:guid}/messages", ReplyAsync).RequirePermission(AdminPermissions.SupportManage).RequireAntiforgery();
        admin.MapPost("/support/{id:guid}/close", CloseConversationAsync).RequirePermission(AdminPermissions.SupportManage).RequireAntiforgery();
        admin.MapPost("/sessions/{id:guid}/revoke", RevokeSessionAsync).RequirePermission(AdminPermissions.SessionsManage).RequireAntiforgery();
        // Risk rules are platform-wide; a white label reviews the alerts of its own clients.
        admin.MapPut("/risk/rules/{code}", ConfigureRuleAsync).RequirePermission(AdminPermissions.PlatformRiskRules).RequireAntiforgery();
        admin.MapPost("/risk/{id:guid}/review", ReviewRiskAsync).RequirePermission(AdminPermissions.RiskManage).RequireAntiforgery();
        admin.MapPost("/risk/evaluate", async (PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct) =>
            Results.Ok(new { evaluated = await ClientRiskMonitor.EvaluateAsync(db, clock.GetUtcNow(), ct) }))
            .RequirePermission(AdminPermissions.PlatformRiskRules).RequireAntiforgery();

        account.MapGet("/verification", async (ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var userId = principal.GetUserId(); var now = clock.GetUtcNow();
            return Results.Ok(await db.VerificationDocuments.AsNoTracking().Where(x => x.UserId == userId)
                .OrderByDescending(x => x.UploadedAt).Take(100).Select(x => new { x.Id, x.Type, x.Number, x.Country,
                    x.UploadedAt, x.ExpiresAt, Status = x.ExpiresAt <= now ? DocumentStatus.Expired : x.Status, x.ReviewReason }).ToListAsync(ct));
        });
        account.MapPost("/verification", UploadDocumentAsync).WithMetadata(new RequestSizeLimitAttribute(6_000_000), new RequestFormLimitsAttribute { MultipartBodyLengthLimit = 6_000_000 }).RequireAntiforgery().RequireRateLimiting(AuthPolicies.MediaRateLimit);
        account.MapGet("/verification/{id:guid}/file", DownloadDocumentAsync);
        account.MapGet("/payments", async (ClaimsPrincipal principal, PredictionMarketDbContext db, CancellationToken ct) =>
            Results.Ok(new { executionAvailable = false, items = await db.ClientPayments.AsNoTracking()
                .Where(x => x.UserId == principal.GetUserId()).OrderByDescending(x => x.CreatedAt).Take(100).ToListAsync(ct) }));
        account.MapPost("/payments", () => Results.Conflict(new { error = "payment_provider_not_configured" })).RequireAntiforgery();
        account.MapGet("/support", async (ClaimsPrincipal principal, PredictionMarketDbContext db, CancellationToken ct) =>
            Results.Ok(await db.SupportConversations.AsNoTracking().Where(x => x.UserId == principal.GetUserId()).OrderByDescending(x => x.LastMessageAt).Take(100).Select(x => new { x.Id, x.UserId, x.Subject, x.Status, x.StartedAt, x.AnsweredAt, x.LastMessageAt, x.FinishedAt, x.Revision }).ToListAsync(ct)));
        account.MapPost("/support", OpenConversationAsync).RequireAntiforgery().RequireRateLimiting(AuthPolicies.MediaRateLimit);
        account.MapGet("/support/{id:guid}", ConversationAsync);
        account.MapPost("/support/{id:guid}/messages", ReplyAsync).RequireAntiforgery().RequireRateLimiting(AuthPolicies.MediaRateLimit);
        account.MapPost("/support/{id:guid}/close", CloseConversationAsync).RequireAntiforgery();
        return endpoints;
    }

    // Only an administrator session (the admin cookie on /api/admin) acts as an operator. A legacy client row with the
    // Admin role is an ordinary client on /api/account.
    private static bool IsAdmin(ClaimsPrincipal principal) => principal.FindFirstValue(AdminAuth.AdminClaim) == "true";
    private static Guid? Scope(ClaimsPrincipal principal, Guid? requested) => AdminScope.From(principal).ClientFilter(requested);

    /// <summary>
    /// Whether the caller may act on this client: its own record for a client, a client of the administrator's
    /// white label for an administrator.
    /// </summary>
    private static async Task<bool> ClientInScopeAsync(PredictionMarketDbContext db, ClaimsPrincipal principal, Guid id, CancellationToken ct)
    {
        if (!IsAdmin(principal)) return await db.Users.AnyAsync(x => x.Id == id, ct);
        var scope = AdminScope.From(principal);
        return await db.Users.AnyAsync(x => x.Id == id && (scope.IsPlatform || x.WhiteLabelId == scope.WhiteLabelId), ct);
    }
    private static void Revision(long actual, long expected)
    { if (actual != expected) throw new DbUpdateConcurrencyException(); }
    private static string Reason(string? value) => AdminActionAudit.TryNormalizeReason(value, out var reason)
        ? reason : throw new DomainException("admin_reason_required");
    private static void Audit(PredictionMarketDbContext db, Guid actor, Guid id, string action, string before, string after, string reason, DateTimeOffset now, bool admin = true) =>
        db.OutboxMessages.Add(OutboxMessage.CreateSystem(admin ? "admin.client-operation" : "client.operation", JsonSerializer.Serialize(new
        { actorId = actor, actorKind = admin ? "admin" : "client", entityType = "client-operation", entityId = id, action, before, after, reason, timestamp = now }), now));

    private static async Task<IResult> UpdateDetailsAsync(Guid id, ClientDetailsRequest request, ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var reason = Reason(request.Reason);
        if (!await ClientInScopeAsync(db, principal, id, ct)) return Results.NotFound();
        var details = await db.ClientDetails.SingleOrDefaultAsync(x => x.UserId == id, ct);
        if (details is null) { details = ClientDetails.Create(id); db.ClientDetails.Add(details); }
        Revision(details.Revision, request.Revision);
        var before = JsonSerializer.Serialize(new { details.Country, details.Phone, details.IsPartner, details.Note });
        details.Update(request.Country, request.Phone, request.IsPartner, request.Note, clock.GetUtcNow());
        Audit(db, principal.GetUserId(), id, "details", before, JsonSerializer.Serialize(new { details.Country, details.Phone, details.IsPartner, details.Note }), reason, clock.GetUtcNow());
        await db.SaveChangesAsync(ct); return Results.Ok(new { details.UserId, details.Revision });
    }

    private static async Task<IResult> UploadDocumentAsync(HttpContext context, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (context.Request.ContentLength > 6_000_000) return Results.StatusCode(413);
        if (!context.Request.HasFormContentType) return Results.BadRequest(new { error = "operations_invalid_document" });
        var form = await context.Request.ReadFormAsync(ct);
        var userId = context.User.GetUserId();
        if (IsAdmin(context.User) && !Guid.TryParse(form["userId"], out userId)) return Results.BadRequest(new { error = "operations_invalid_user" });
        if (!await ClientInScopeAsync(db, context.User, userId, ct)) return Results.NotFound();
        var file = form.Files.GetFile("file");
        if (file is null || file.Length is < 1 or > 5_000_000) return Results.BadRequest(new { error = "operations_invalid_document" });
        var type = Parse<DocumentType>(form["type"]);
        DateTimeOffset? expiry = null;
        if (!string.IsNullOrWhiteSpace(form["expiresAt"]))
        {
            if (!DateTimeOffset.TryParse(form["expiresAt"], System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed)) return Results.BadRequest(new { error = "operations_invalid_date" });
            expiry = parsed.ToUniversalTime();
        }
        await using var stream = new MemoryStream(); await file.CopyToAsync(stream, ct); var bytes = stream.ToArray();
        var mime = bytes.AsSpan().StartsWith("%PDF-"u8) ? "application/pdf"
            : bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ? "image/png"
            : bytes.Length > 3 && bytes[0] == 255 && bytes[1] == 216 && bytes[2] == 255 ? "image/jpeg" : null;
        if (mime is null) return Results.BadRequest(new { error = "operations_invalid_document" });

        await using var transaction = db.Database.IsNpgsql() ? await db.Database.BeginTransactionAsync(ct) : null;
        if (transaction is not null && await db.Database.SqlQuery<Guid>(
                $"""SELECT "Id" AS "Value" FROM users WHERE "Id" = {userId} FOR UPDATE""").SingleOrDefaultAsync(ct) == Guid.Empty)
            return Results.NotFound();
        var now = clock.GetUtcNow();
        if (await db.VerificationDocuments.CountAsync(x => x.UserId == userId && x.UploadedAt >= now.AddDays(-1), ct) >= 20)
            return Results.StatusCode(429);

        var document = VerificationDocument.Submit(userId, type, form["number"].ToString(), form["country"].ToString(),
            Path.GetFileName(file.FileName), mime, bytes, expiry, now, IsAdmin(context.User) ? context.User.GetUserId() : null);
        db.VerificationDocuments.Add(document);
        Audit(db, context.User.GetUserId(), document.Id, "document-upload", "None", "Pending", "Document submitted", now, IsAdmin(context.User));
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Results.Ok(new { document.Id });
    }

    private static async Task<IResult> DownloadDocumentAsync(Guid id, HttpContext context, PredictionMarketDbContext db, CancellationToken ct)
    {
        var userId = context.User.GetUserId(); var admin = IsAdmin(context.User);
        var scope = admin ? AdminScope.From(context.User) : null;
        var document = await db.VerificationDocuments.AsNoTracking().Where(x => x.Id == id && (admin
                ? scope!.IsPlatform || db.Users.Any(u => u.Id == x.UserId && u.WhiteLabelId == scope.WhiteLabelId)
                : x.UserId == userId))
            .Select(x => new { x.Content, x.StoredSha256, x.StoredInPrivateBucket, x.ContentType, x.FileName }).SingleOrDefaultAsync(ct);
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers.CacheControl = "private, no-store";
        if (document is null) return Results.NotFound();
        var content = document.Content;
        if (document.StoredSha256 is { } digest)
        {
            var store = context.RequestServices.GetRequiredService<PredictionMarket.Application.Abstractions.IPrivateDocumentStorage>();
            var stored = document.StoredInPrivateBucket
                ? await store.GetDocumentAsync(id, ct)
                : await store.GetLegacyDocumentAsync(id, ct);
            if (stored is null || !string.Equals(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stored.Content)), digest, StringComparison.Ordinal))
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            content = stored.Content;
        }
        return Results.File(content, document.ContentType, document.FileName);
    }

    private static async Task<IResult> ReviewDocumentAsync(Guid id, ReviewRequest request, ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var reason = Reason(request.Reason); var document = await db.VerificationDocuments.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (document is null || !await ClientInScopeAsync(db, principal, document.UserId, ct)) return Results.NotFound(); Revision(document.Revision, request.Revision);
        if (await (from user in db.Users join admin in db.AdminAccounts on user.NormalizedEmail equals admin.NormalizedEmail
                   where user.Id == document.UserId && admin.Id == principal.GetUserId() select user.Id).AnyAsync(ct))
            throw new DomainException("operations_self_review");
        var before = document.Status.ToString(); document.Review(Parse<DocumentStatus>(request.Status), principal.GetUserId(), reason, clock.GetUtcNow());
        Audit(db, principal.GetUserId(), id, "document-review", before, document.Status.ToString(), reason, clock.GetUtcNow());
        await db.SaveChangesAsync(ct); return Results.Ok(new { document.Id, document.Status, document.Revision });
    }

    private static async Task<IResult> RequestPaymentAsync(PaymentRequest request, ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var reason = Reason(request.Reason);
        if (!await ClientInScopeAsync(db, principal, request.UserId, ct)) return Results.NotFound();
        var payment = ClientPayment.Request(request.UserId, Parse<PaymentDirection>(request.Direction), request.AmountAtoms, request.Method, request.PaymentAccount, request.IdempotencyKey, clock.GetUtcNow());
        var existing = await db.ClientPayments.SingleOrDefaultAsync(x => x.UserId == payment.UserId && x.IdempotencyKey == payment.IdempotencyKey, ct);
        if (existing is not null)
            return existing.Direction == payment.Direction && existing.AmountAtoms == payment.AmountAtoms && existing.Method == payment.Method && existing.PaymentAccount == payment.PaymentAccount
                ? Results.Ok(new { existing.Id, existing.Status }) : Results.Conflict(new { error = "operations_duplicate_request" });
        db.ClientPayments.Add(payment);
        Audit(db, principal.GetUserId(), payment.Id, "payment-request", "None", payment.Status.ToString(), reason, clock.GetUtcNow());
        await db.SaveChangesAsync(ct); return Results.Ok(new { payment.Id, payment.Status });
    }

    private static async Task<IResult> ReviewPaymentAsync(Guid id, ReviewRequest request, ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var reason = Reason(request.Reason); var payment = await db.ClientPayments.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (payment is null || !await ClientInScopeAsync(db, principal, payment.UserId, ct)) return Results.NotFound(); Revision(payment.Revision, request.Revision);
        var before = payment.Status.ToString(); payment.Review(Parse<PaymentStatus>(request.Status), reason, clock.GetUtcNow());
        Audit(db, principal.GetUserId(), id, "payment-review", before, payment.Status.ToString(), reason, clock.GetUtcNow());
        await db.SaveChangesAsync(ct); return Results.Ok(new { payment.Id, payment.Status, payment.Revision });
    }

    private static async Task<IResult> OpenConversationAsync(OpenChatRequest request, ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var actor = principal.GetUserId(); var userId = IsAdmin(principal) ? request.UserId ?? actor : actor;
        if (!await ClientInScopeAsync(db, principal, userId, ct)) return Results.NotFound();
        var previous = await db.SupportMessages.AsNoTracking().SingleOrDefaultAsync(x => x.AuthorId == actor && x.IdempotencyKey == request.IdempotencyKey, ct);
        if (previous is not null)
        {
            var original = await db.SupportConversations.AsNoTracking().SingleAsync(x => x.Id == previous.ConversationId, ct);
            return original.UserId == userId && original.Subject == request.Subject.Trim() && previous.Text == request.Text.Trim()
                ? Results.Ok(new { id = original.Id }) : Results.Conflict(new { error = "operations_duplicate_request" });
        }
        var now = clock.GetUtcNow();
        if (await db.SupportConversations.CountAsync(x => x.UserId == userId && x.Status != SupportStatus.Closed, ct) >= 10) return Results.StatusCode(429);
        var chat = SupportConversation.Open(userId, request.Subject, now);
        chat.Reply(actor, IsAdmin(principal), now); db.SupportConversations.Add(chat);
        db.SupportMessages.Add(SupportMessage.Create(chat.Id, actor, IsAdmin(principal), request.Text, request.IdempotencyKey, now));
        await db.SaveChangesAsync(ct); return Results.Ok(new { chat.Id });
    }

    private static async Task<IResult> ConversationAsync(Guid id, Guid? before, ClaimsPrincipal principal, PredictionMarketDbContext db, CancellationToken ct)
    {
        var actor = principal.GetUserId(); var admin = IsAdmin(principal);
        var chat = await db.SupportConversations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && (admin || x.UserId == actor), ct);
        if (chat is null || (admin && !await ClientInScopeAsync(db, principal, chat.UserId, ct))) return Results.NotFound();
        var query = db.SupportMessages.AsNoTracking().Where(x => x.ConversationId == id);
        if (before.HasValue)
        {
            var boundary = await query.SingleOrDefaultAsync(x => x.Id == before, ct);
            if (boundary is null) return Results.BadRequest(new { error = "operations_invalid_cursor" });
            query = query.Where(x => x.CreatedAt < boundary.CreatedAt || (x.CreatedAt == boundary.CreatedAt && x.Id.CompareTo(boundary.Id) < 0));
        }
        var messages = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Take(101).ToListAsync(ct);
        var page = messages.Take(100).Reverse();
        var next = messages.Count > 100 ? (Guid?)messages[99].Id : null;
        if (admin) return Results.Ok(new { conversation = chat, messages = page, next });
        return Results.Ok(new { conversation = new { chat.Id, chat.UserId, chat.Subject, chat.Status, chat.StartedAt, chat.AnsweredAt, chat.LastMessageAt, chat.FinishedAt, chat.Revision },
            messages = page.Select(x => new { x.Id, x.IsOperator, x.Text, x.CreatedAt }), next });
    }

    private static async Task<IResult> ReplyAsync(Guid id, ChatMessageRequest request, ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var actor = principal.GetUserId(); var admin = IsAdmin(principal);
        var chat = await db.SupportConversations.SingleOrDefaultAsync(x => x.Id == id && (admin || x.UserId == actor), ct);
        if (chat is null || (admin && !await ClientInScopeAsync(db, principal, chat.UserId, ct))) return Results.NotFound();
        var existing = await db.SupportMessages.AsNoTracking().SingleOrDefaultAsync(x => x.AuthorId == actor && x.IdempotencyKey == request.IdempotencyKey, ct);
        if (existing is not null) return existing.ConversationId == id && existing.Text == request.Text.Trim()
            ? Results.Ok(new { existing.Id }) : Results.Conflict(new { error = "operations_duplicate_request" });
        var now = clock.GetUtcNow(); chat.Reply(actor, admin, now);
        var message = SupportMessage.Create(id, actor, admin, request.Text, request.IdempotencyKey, now); db.SupportMessages.Add(message);
        await db.SaveChangesAsync(ct); return Results.Ok(new { message.Id });
    }

    private static async Task<IResult> CloseConversationAsync(Guid id, ReviewRequest request, ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var actor = principal.GetUserId(); var admin = IsAdmin(principal); var reason = Reason(request.Reason);
        var chat = await db.SupportConversations.SingleOrDefaultAsync(x => x.Id == id && (admin || x.UserId == actor), ct);
        if (chat is null || (admin && !await ClientInScopeAsync(db, principal, chat.UserId, ct))) return Results.NotFound();
        Revision(chat.Revision, request.Revision);
        var before = chat.Status.ToString(); chat.Close(clock.GetUtcNow());
        Audit(db, actor, id, "support-close", before, chat.Status.ToString(), reason, clock.GetUtcNow(), admin);
        await db.SaveChangesAsync(ct); return Results.Ok(new { chat.Id, chat.Status });
    }

    private static async Task<IResult> RevokeSessionAsync(Guid id, ReviewRequest request, ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var reason = Reason(request.Reason); var session = await db.ClientSessions.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (session is null || !await ClientInScopeAsync(db, principal, session.UserId, ct)) return Results.NotFound();
        if (session.RevokedAt is null)
        {
            session.Revoke(clock.GetUtcNow()); Audit(db, principal.GetUserId(), id, "session-revoke", "Active", "Revoked", reason, clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
        }
        return Results.Ok(new { session.Id, session.RevokedAt });
    }

    private static async Task<IResult> ConfigureRuleAsync(string code, RiskRuleRequest request, ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var reason = Reason(request.Reason); var rule = await db.ClientRiskRules.SingleOrDefaultAsync(x => x.Code == code, ct);
        if (rule is null) return Results.NotFound(); Revision(rule.Revision, request.Revision);
        var before = JsonSerializer.Serialize(rule); rule.Configure(request.Threshold, request.Enabled, Parse<RiskSeverity>(request.Severity));
        Audit(db, principal.GetUserId(), Guid.Empty, $"risk-rule:{code}", before, JsonSerializer.Serialize(rule), reason, clock.GetUtcNow());
        await db.SaveChangesAsync(ct); return Results.Ok(rule);
    }

    private static async Task<IResult> ReviewRiskAsync(Guid id, ReviewRequest request, ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var reason = Reason(request.Reason); var alert = await db.ClientRiskAlerts.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (alert is null || !await ClientInScopeAsync(db, principal, alert.UserId, ct)) return Results.NotFound(); Revision(alert.Revision, request.Revision);
        var before = alert.Status.ToString(); alert.Review(Parse<RiskStatus>(request.Status), principal.GetUserId(), reason);
        Audit(db, principal.GetUserId(), id, "risk-review", before, alert.Status.ToString(), reason, clock.GetUtcNow());
        await db.SaveChangesAsync(ct); return Results.Ok(new { alert.Id, alert.Status, alert.Revision });
    }
    internal static T Parse<T>(string? value) where T : struct, Enum =>
        Enum.TryParse<T>(value, true, out var result) && Enum.IsDefined(result) && !long.TryParse(value, out _)
            ? result : throw new DomainException("operations_invalid_filter");
}

public sealed record ReviewRequest(string Status, string Reason, long Revision);
public sealed record ClientDetailsRequest(string? Country, string? Phone, bool IsPartner, string? Note, long Revision, string Reason);
public sealed record PaymentRequest(Guid UserId, string Direction, long AmountAtoms, string Method, string PaymentAccount, string IdempotencyKey, string Reason);
public sealed record OpenChatRequest(Guid? UserId, string Subject, string Text, string IdempotencyKey);
public sealed record ChatMessageRequest(string Text, string IdempotencyKey);
public sealed record RiskRuleRequest(long Threshold, bool Enabled, string Severity, long Revision, string Reason);
