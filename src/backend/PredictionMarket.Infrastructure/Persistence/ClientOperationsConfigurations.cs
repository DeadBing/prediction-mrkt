using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Operations;

namespace PredictionMarket.Infrastructure.Persistence;

internal sealed class ClientDetailsConfiguration : IEntityTypeConfiguration<ClientDetails>
{
    public void Configure(EntityTypeBuilder<ClientDetails> b)
    {
        b.ToTable("client_details"); b.HasKey(x => x.UserId);
        b.HasOne<User>().WithOne().HasForeignKey<ClientDetails>(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.Country).HasMaxLength(2); b.Property(x => x.Phone).HasMaxLength(16); b.Property(x => x.Note).HasMaxLength(1000);
        b.Property(x => x.Revision).IsConcurrencyToken(); b.HasIndex(x => x.Phone); b.HasIndex(x => new { x.Country, x.IsPartner });
    }
}

internal sealed class VerificationDocumentConfiguration : IEntityTypeConfiguration<VerificationDocument>
{
    public void Configure(EntityTypeBuilder<VerificationDocument> b)
    {
        b.HasOne<PredictionMarket.Domain.Administration.AdminAccount>().WithMany().HasForeignKey(x => x.SubmittedByAdminId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.StoredSha256).HasMaxLength(64);
        b.ToTable("verification_documents", table => table.HasCheckConstraint("ck_verification_private_bucket",
            """NOT "StoredInPrivateBucket" OR "StoredSha256" IS NOT NULL"""));
        b.Property(x => x.StoredInPrivateBucket).HasDefaultValue(false);
        b.HasKey(x => x.Id);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(30); b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Number).HasMaxLength(80); b.Property(x => x.Country).HasMaxLength(2);
        b.Property(x => x.FileName).HasMaxLength(160); b.Property(x => x.ContentType).HasMaxLength(80); b.Property(x => x.ReviewReason).HasMaxLength(500);
        b.Property(x => x.Revision).IsConcurrencyToken(); b.HasIndex(x => new { x.UserId, x.UploadedAt }); b.HasIndex(x => new { x.Status, x.UploadedAt });
    }
}

internal sealed class ClientPaymentConfiguration : IEntityTypeConfiguration<ClientPayment>
{
    public void Configure(EntityTypeBuilder<ClientPayment> b)
    {
        b.ToTable("client_payments", t => t.HasCheckConstraint("ck_client_payment_amount", "\"AmountAtoms\" > 0 AND \"AmountAtoms\" <= 1000000000000"));
        b.HasKey(x => x.Id); b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.Direction).HasConversion<string>().HasMaxLength(20); b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Currency).HasMaxLength(8); b.Property(x => x.Method).HasMaxLength(60); b.Property(x => x.PaymentAccount).HasMaxLength(200);
        b.Property(x => x.TransactionReference).HasMaxLength(200); b.Property(x => x.IdempotencyKey).HasMaxLength(100); b.Property(x => x.Reason).HasMaxLength(500);
        b.Property(x => x.Revision).IsConcurrencyToken(); b.HasIndex(x => new { x.UserId, x.IdempotencyKey }).IsUnique();
        b.HasIndex(x => new { x.Direction, x.CreatedAt }); b.HasIndex(x => new { x.UserId, x.Status, x.CreatedAt });
    }
}

internal sealed class SupportConversationConfiguration : IEntityTypeConfiguration<SupportConversation>
{
    public void Configure(EntityTypeBuilder<SupportConversation> b)
    {
        b.ToTable("support_conversations"); b.HasKey(x => x.Id); b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.Subject).HasMaxLength(160); b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Revision).IsConcurrencyToken(); b.HasIndex(x => new { x.UserId, x.StartedAt }); b.HasIndex(x => new { x.Status, x.LastMessageAt });
    }
}

internal sealed class SupportMessageConfiguration : IEntityTypeConfiguration<SupportMessage>
{
    public void Configure(EntityTypeBuilder<SupportMessage> b)
    {
        b.ToTable("support_messages"); b.HasKey(x => x.Id);
        b.HasOne<SupportConversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Restrict);
        // AuthorId is the client for a client message and the administrator (admin_accounts) for an operator message,
        // so it cannot reference a single table. The conversation foreign key still ties every message to its client.
        b.Property(x => x.Text).HasMaxLength(4000); b.Property(x => x.IdempotencyKey).HasMaxLength(100);
        b.HasIndex(x => new { x.ConversationId, x.CreatedAt }); b.HasIndex(x => new { x.AuthorId, x.IdempotencyKey }).IsUnique();
    }
}

internal sealed class ClientSessionConfiguration : IEntityTypeConfiguration<ClientSession>
{
    public void Configure(EntityTypeBuilder<ClientSession> b)
    {
        b.ToTable("client_sessions"); b.HasKey(x => x.Id); b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.Ip).HasMaxLength(64); b.Property(x => x.UserAgent).HasMaxLength(512); b.Property(x => x.DeviceId).HasMaxLength(64);
        b.Property(x => x.Device).HasMaxLength(30); b.Property(x => x.Browser).HasMaxLength(30); b.Property(x => x.Type).HasMaxLength(30);
        b.HasIndex(x => new { x.UserId, x.LastActiveAt }); b.HasIndex(x => x.LastActiveAt); b.HasIndex(x => x.Ip); b.HasIndex(x => x.DeviceId);
    }
}

internal sealed class ClientLoginConfiguration : IEntityTypeConfiguration<ClientLogin>
{
    public void Configure(EntityTypeBuilder<ClientLogin> b)
    {
        b.ToTable("client_logins"); b.HasKey(x => x.Id); b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.Ip).HasMaxLength(64); b.Property(x => x.Device).HasMaxLength(30); b.Property(x => x.Browser).HasMaxLength(30);
        b.HasIndex(x => new { x.UserId, x.CreatedAt }); b.HasIndex(x => new { x.Ip, x.CreatedAt });
    }
}

internal sealed class ClientRiskRuleConfiguration : IEntityTypeConfiguration<ClientRiskRule>
{
    public void Configure(EntityTypeBuilder<ClientRiskRule> b)
    {
        b.ToTable("client_risk_rules"); b.HasKey(x => x.Code); b.Property(x => x.Code).HasMaxLength(60);
        b.Property(x => x.Severity).HasConversion<string>().HasMaxLength(20); b.Property(x => x.Revision).IsConcurrencyToken();
        b.HasData(
            ClientRiskRule.Create("profit_deposit", 100, RiskSeverity.High),
            ClientRiskRule.Create("profit_amount", 1_000_000, RiskSeverity.Medium),
            ClientRiskRule.Create("floating_loss", 1_000_000, RiskSeverity.High),
            ClientRiskRule.Create("withdrawal_ratio", 80, RiskSeverity.Medium),
            ClientRiskRule.Create("shared_ip", 2, RiskSeverity.Medium),
            ClientRiskRule.Create("shared_device", 2, RiskSeverity.High),
            ClientRiskRule.Create("shared_identity", 2, RiskSeverity.High),
            ClientRiskRule.Create("rapid_withdrawal", 60, RiskSeverity.High),
            ClientRiskRule.Create("trading_volume", 10_000_000, RiskSeverity.Medium),
            ClientRiskRule.Create("unusual_pnl", 5_000_000, RiskSeverity.High),
            ClientRiskRule.Create("failed_deposits", 3, RiskSeverity.Medium),
            ClientRiskRule.Create("failed_withdrawals", 3, RiskSeverity.Medium));
    }
}

internal sealed class ClientRiskAlertConfiguration : IEntityTypeConfiguration<ClientRiskAlert>
{
    public void Configure(EntityTypeBuilder<ClientRiskAlert> b)
    {
        b.ToTable("client_risk_alerts"); b.HasKey(x => x.Id); b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.RuleCode).HasMaxLength(60); b.Property(x => x.Evidence).HasMaxLength(1000); b.Property(x => x.ReviewReason).HasMaxLength(500);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20); b.Property(x => x.Severity).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Revision).IsConcurrencyToken(); b.HasIndex(x => new { x.UserId, x.RuleCode }).IsUnique(); b.HasIndex(x => new { x.Status, x.LastSeenAt });
    }
}
