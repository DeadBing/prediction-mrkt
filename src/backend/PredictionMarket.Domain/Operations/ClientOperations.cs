using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Operations;

public enum VerificationStatus { Unverified, Pending, Approved, Rejected, Expired, ResubmissionRequired }
public enum DocumentStatus { Pending, Approved, Rejected, Expired, ResubmissionRequired }
public enum DocumentType { Passport, IdentityCard, ResidencePermit, ProofOfAddress }
public enum PaymentDirection { Deposit, Withdrawal }
public enum PaymentStatus { Requested, Pending, Processing, Completed, Failed, Rejected, Cancelled, Refunded }
public enum SupportStatus { Waiting, Active, Closed }
public enum RiskSeverity { Low, Medium, High, Critical }
public enum RiskStatus { Open, Reviewed, Dismissed }

public static class OperationsInput
{
    public static string Text(string? value, int min, int max)
    {
        var text = value?.Trim() ?? "";
        if (text.Length < min || text.Length > max || text.Any(c => char.IsControl(c) && c is not '\n' and not '\r' and not '\t'))
            throw new DomainException("operations_invalid_input");
        return text;
    }

    public static string? Country(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var code = value.Trim().ToUpperInvariant();
        if (code.Length != 2 || code.Any(c => c is < 'A' or > 'Z')) throw new DomainException("operations_invalid_country");
        return code;
    }

    public static string? Phone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var phone = value.Trim();
        if (phone.Length is < 8 or > 16 || phone[0] != '+' || phone.Skip(1).Any(c => c is < '0' or > '9'))
            throw new DomainException("operations_invalid_phone");
        return phone;
    }
}

public sealed class ClientDetails
{
    private ClientDetails() { }
    public Guid UserId { get; private set; }
    public string? Country { get; private set; }
    public string? Phone { get; private set; }
    public bool IsPartner { get; private set; }
    public DateTimeOffset? PartnerSince { get; private set; }
    public string? Note { get; private set; }
    public long Revision { get; private set; }
    public static ClientDetails Create(Guid userId) => new() { UserId = userId };
    public void Update(string? country, string? phone, bool isPartner, string? note, DateTimeOffset now)
    {
        Country = OperationsInput.Country(country); Phone = OperationsInput.Phone(phone);
        if (isPartner && !IsPartner) PartnerSince = now;
        IsPartner = isPartner;
        Note = string.IsNullOrWhiteSpace(note) ? null : OperationsInput.Text(note, 1, 1000);
        Revision++;
    }
}

public sealed class VerificationDocument
{
    private VerificationDocument() { }
    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public DocumentType Type { get; private set; }
    public string Number { get; private set; } = "";
    public string Country { get; private set; } = "";
    public string FileName { get; private set; } = "";
    public string ContentType { get; private set; } = "";
    public byte[] Content { get; private set; } = [];
    public string? StoredSha256 { get; private set; }
    public bool StoredInPrivateBucket { get; private set; }
    public DocumentStatus Status { get; private set; }
    public DateTimeOffset UploadedAt { get; private set; }
    public DateTimeOffset? ExpiresAt { get; private set; }
    public DateTimeOffset? ReviewedAt { get; private set; }
    public Guid? ReviewerId { get; private set; }
    public Guid? SubmittedByAdminId { get; private set; }
    public string? ReviewReason { get; private set; }
    public long Revision { get; private set; }

    public static VerificationDocument Submit(Guid userId, DocumentType type, string number, string country,
        string fileName, string contentType, byte[] content, DateTimeOffset? expiresAt, DateTimeOffset now, Guid? submittedByAdminId = null)
    {
        if (!Enum.IsDefined(type) || content.Length is < 1 or > 5_000_000 || expiresAt <= now)
            throw new DomainException("operations_invalid_document");
        return new() { Id = Guid.NewGuid(), UserId = userId, Type = type,
            Number = OperationsInput.Text(number, 2, 80), Country = OperationsInput.Country(country) ?? throw new DomainException("operations_invalid_country"),
            FileName = OperationsInput.Text(fileName, 1, 160), ContentType = contentType, Content = content,
            UploadedAt = now, SubmittedByAdminId = submittedByAdminId, ExpiresAt = expiresAt, Status = DocumentStatus.Pending };
    }

    public void Review(DocumentStatus status, Guid actorId, string reason, DateTimeOffset now)
    {
        if (actorId == UserId || actorId == SubmittedByAdminId) throw new DomainException("operations_self_review_forbidden");
        if (status is not (DocumentStatus.Approved or DocumentStatus.Rejected or DocumentStatus.ResubmissionRequired)
            || Status is not (DocumentStatus.Pending or DocumentStatus.Approved) || ExpiresAt <= now)
            throw new DomainException("operations_invalid_transition");
        ReviewReason = OperationsInput.Text(reason, 5, 500); ReviewerId = actorId;
        Status = status; ReviewedAt = now; Revision++;
    }
}

/// <summary>Payment requests are separate from the VUSD ledger. Provider execution is deliberately unavailable
/// until conversion, reservation, refund and reconciliation rules have their own approved contract.</summary>
public sealed class ClientPayment
{
    private ClientPayment() { }
    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public PaymentDirection Direction { get; private set; }
    public PaymentStatus Status { get; private set; }
    public long AmountAtoms { get; private set; }
    public string Currency { get; private set; } = "VUSD";
    public string Method { get; private set; } = "";
    public string PaymentAccount { get; private set; } = "";
    public string? TransactionReference { get; private set; }
    public string IdempotencyKey { get; private set; } = "";
    public string? Reason { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public long Revision { get; private set; }

    public static ClientPayment Request(Guid userId, PaymentDirection direction, long amountAtoms, string method,
        string paymentAccount, string idempotencyKey, DateTimeOffset now)
    {
        if (!Enum.IsDefined(direction) || amountAtoms is <= 0 or > 1_000_000_000_000)
            throw new DomainException("operations_invalid_amount");
        return new() { Id = Guid.NewGuid(), UserId = userId, Direction = direction, AmountAtoms = amountAtoms,
            Method = OperationsInput.Text(method, 2, 60), PaymentAccount = OperationsInput.Text(paymentAccount, 2, 200),
            IdempotencyKey = OperationsInput.Text(idempotencyKey, 8, 100), CreatedAt = now, UpdatedAt = now,
            Status = direction == PaymentDirection.Withdrawal ? PaymentStatus.Requested : PaymentStatus.Pending };
    }

    public void Review(PaymentStatus status, string reason, DateTimeOffset now)
    {
        if (status is not (PaymentStatus.Rejected or PaymentStatus.Cancelled))
            throw new DomainException("payment_provider_not_configured");
        if (Status is not (PaymentStatus.Requested or PaymentStatus.Pending))
            throw new DomainException("operations_invalid_transition");
        Reason = OperationsInput.Text(reason, 5, 500); Status = status; UpdatedAt = now; Revision++;
    }
}

public sealed class SupportConversation
{
    private SupportConversation() { }
    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public Guid? ManagerId { get; private set; }
    public string Subject { get; private set; } = "";
    public SupportStatus Status { get; private set; }
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? AnsweredAt { get; private set; }
    public DateTimeOffset LastMessageAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public long Revision { get; private set; }
    public static SupportConversation Open(Guid userId, string subject, DateTimeOffset now) => new()
    { Id = Guid.NewGuid(), UserId = userId, Subject = OperationsInput.Text(subject, 3, 160), StartedAt = now,
        LastMessageAt = now, Status = SupportStatus.Waiting };
    public void Reply(Guid authorId, bool admin, DateTimeOffset now)
    {
        if (Status == SupportStatus.Closed || (!admin && authorId != UserId)) throw new DomainException("operations_invalid_transition");
        if (admin) { ManagerId = authorId; AnsweredAt ??= now; Status = SupportStatus.Active; }
        LastMessageAt = now; Revision++;
    }
    public void Close(DateTimeOffset now)
    {
        if (Status == SupportStatus.Closed) return;
        Status = SupportStatus.Closed; FinishedAt = now; Revision++;
    }
}

public sealed class SupportMessage
{
    private SupportMessage() { }
    public Guid Id { get; private set; }
    public Guid ConversationId { get; private set; }
    public Guid AuthorId { get; private set; }
    public bool IsOperator { get; private set; }
    public string Text { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public string IdempotencyKey { get; private set; } = "";
    public static SupportMessage Create(Guid conversationId, Guid authorId, bool isOperator, string text, string key, DateTimeOffset now) => new()
    { Id = Guid.NewGuid(), ConversationId = conversationId, AuthorId = authorId, IsOperator = isOperator,
        Text = OperationsInput.Text(text, 1, 4000), IdempotencyKey = OperationsInput.Text(key, 8, 100), CreatedAt = now };
}

public sealed class ClientSession
{
    private ClientSession() { }
    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string Ip { get; private set; } = "";
    public string UserAgent { get; private set; } = "";
    public string Device { get; private set; } = "";
    public string Browser { get; private set; } = "";
    public string Type { get; private set; } = "";
    public string DeviceId { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset LastActiveAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public static ClientSession Create(Guid userId, string ip, string agent, string type, string deviceId, DateTimeOffset now)
    {
        var (device, browser) = DescribeAgent(agent);
        return new() { Id = Guid.NewGuid(), UserId = userId, Ip = ip, UserAgent = agent[..Math.Min(agent.Length, 512)],
            Device = device, Browser = browser, Type = type, DeviceId = deviceId,
            CreatedAt = now, LastActiveAt = now, ExpiresAt = now.AddHours(8) };
    }
    public void Touch(DateTimeOffset now) { LastActiveAt = now; ExpiresAt = now.AddHours(8); }
    public void Revoke(DateTimeOffset now) => RevokedAt ??= now;
    public static (string Device, string Browser) DescribeAgent(string agent) => (
        agent.Contains("Android", StringComparison.OrdinalIgnoreCase) ? "Android" : agent.Contains("iPhone", StringComparison.OrdinalIgnoreCase) ? "iPhone"
            : agent.Contains("iPad", StringComparison.OrdinalIgnoreCase) ? "iPad" : agent.Contains("Windows", StringComparison.OrdinalIgnoreCase) ? "Windows"
            : agent.Contains("Macintosh", StringComparison.OrdinalIgnoreCase) ? "Mac" : agent.Contains("Linux", StringComparison.OrdinalIgnoreCase) ? "Linux" : "Unknown",
        agent.Contains("Edg/", StringComparison.OrdinalIgnoreCase) ? "Edge" : agent.Contains("Firefox/", StringComparison.OrdinalIgnoreCase) ? "Firefox"
            : agent.Contains("Chrome/", StringComparison.OrdinalIgnoreCase) ? "Chrome" : agent.Contains("Safari/", StringComparison.OrdinalIgnoreCase) ? "Safari" : "Unknown");
}

public sealed class ClientLogin
{
    private ClientLogin() { }
    public Guid Id { get; private set; }
    public Guid? UserId { get; private set; }
    public string Ip { get; private set; } = "";
    public string Device { get; private set; } = "";
    public string Browser { get; private set; } = "";
    public bool Succeeded { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public static ClientLogin Create(Guid? userId, string ip, string agent, bool succeeded, DateTimeOffset now)
    {
        var (device, browser) = ClientSession.DescribeAgent(agent);
        return new() { Id = Guid.NewGuid(), UserId = userId, Ip = ip, Device = device, Browser = browser, Succeeded = succeeded, CreatedAt = now };
    }
}

public sealed class ClientRiskRule
{
    private ClientRiskRule() { }
    public string Code { get; private set; } = "";
    public long Threshold { get; private set; }
    public bool Enabled { get; private set; }
    public RiskSeverity Severity { get; private set; }
    public long Revision { get; private set; }
    public static ClientRiskRule Create(string code, long threshold, RiskSeverity severity) => new()
        { Code = code, Threshold = threshold, Severity = severity, Enabled = true };
    public void Configure(long threshold, bool enabled, RiskSeverity severity)
    {
        var maximum = Code == "rapid_withdrawal" ? 10_080L
            : Code is "shared_ip" or "shared_device" or "shared_identity" or "failed_deposits" or "failed_withdrawals" or "profit_deposit" or "withdrawal_ratio" ? 100_000L
            : 1_000_000_000_000L;
        if (threshold < 1 || threshold > maximum || !Enum.IsDefined(severity)) throw new DomainException("operations_invalid_threshold");
        Threshold = threshold; Enabled = enabled; Severity = severity; Revision++;
    }
}

public sealed class ClientRiskAlert
{
    private ClientRiskAlert() { }
    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string RuleCode { get; private set; } = "";
    public string Evidence { get; private set; } = "";
    public RiskSeverity Severity { get; private set; }
    public RiskStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset LastSeenAt { get; private set; }
    public Guid? ReviewerId { get; private set; }
    public string? ReviewReason { get; private set; }
    public long Revision { get; private set; }
    public static ClientRiskAlert Create(Guid userId, string ruleCode, string evidence, RiskSeverity severity, DateTimeOffset now) => new()
    { Id = Guid.NewGuid(), UserId = userId, RuleCode = ruleCode, Evidence = evidence, Severity = severity,
        Status = RiskStatus.Open, CreatedAt = now, LastSeenAt = now };
    public void Observe(string evidence, RiskSeverity severity, DateTimeOffset now)
    {
        // A repeated observation must not conflict with an operator reviewing the same risk.
        if (Evidence != evidence || Severity != severity) Revision++;
        Evidence = evidence; Severity = severity; LastSeenAt = now;
    }
    public void Review(RiskStatus status, Guid actorId, string reason)
    {
        if (!Enum.IsDefined(status)) throw new DomainException("operations_invalid_transition");
        ReviewReason = OperationsInput.Text(reason, 5, 500); ReviewerId = actorId; Status = status; Revision++;
    }
}
