using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;

namespace PredictionMarket.Infrastructure.Persistence;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> b)
    {
        // Credentials moved to accounts (ADR 0004). The legacy PasswordHash column stays in the table, unmapped and
        // no longer written, so binaries of the previous release keep reading it during the rollout.
        b.ToTable("users");
        b.HasKey(x => x.Id); b.Property(x => x.Email).HasMaxLength(320).IsRequired();
        b.Property(x => x.NormalizedEmail).HasMaxLength(320).IsRequired();
        b.HasIndex(x => x.NormalizedEmail);
        b.Property(x => x.PasswordLoginEnabled).IsRequired();
        b.Property(x => x.IsSuperAdmin).HasDefaultValue(false);
        b.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
        b.HasOne(x => x.Profile).WithOne().HasForeignKey<UserProfile>(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        // One client per account per white label; a client never moves between accounts or white labels.
        b.HasIndex(x => new { x.AccountId, x.WhiteLabelId }).IsUnique();
        b.HasIndex(x => new { x.WhiteLabelId, x.CreatedAt });
        b.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PredictionMarket.Domain.Branding.WhiteLabel>().WithMany().HasForeignKey(x => x.WhiteLabelId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    public void Configure(EntityTypeBuilder<Account> b)
    {
        b.ToTable("accounts", table => table.HasCheckConstraint(
            "ck_accounts_password_credential",
            "\"PasswordLoginEnabled\" = (\"PasswordHash\" IS NOT NULL)"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Email).HasMaxLength(Account.MaximumEmailLength).IsRequired();
        b.Property(x => x.NormalizedEmail).HasMaxLength(Account.MaximumEmailLength).IsRequired();
        // Same rule the users table used to enforce: one password login per email. An external-only account may
        // share an email with a password account, exactly as before the split.
        b.HasIndex(x => x.NormalizedEmail).IsUnique().HasFilter("\"PasswordLoginEnabled\"");
        b.Property(x => x.PasswordHash).HasMaxLength(Account.MaximumPasswordHashLength);
        b.Property(x => x.IsBlocked).HasDefaultValue(false);
    }
}

internal sealed class UserExternalLoginConfiguration : IEntityTypeConfiguration<UserExternalLogin>
{
    public void Configure(EntityTypeBuilder<UserExternalLogin> b)
    {
        b.ToTable("user_external_logins");
        b.HasKey(x => new { x.Provider, x.ProviderSubject });
        b.Property(x => x.Provider).HasMaxLength(50).IsRequired();
        b.Property(x => x.ProviderSubject).HasMaxLength(255).IsRequired();
        b.HasIndex(x => new { x.UserId, x.Provider }).IsUnique();
        b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class UserProfileConfiguration : IEntityTypeConfiguration<UserProfile>
{
    public void Configure(EntityTypeBuilder<UserProfile> b)
    {
        b.ToTable("user_profiles"); b.HasKey(x => x.UserId); b.Property(x => x.DisplayName).HasMaxLength(40).IsRequired();
        b.Property(x => x.Handle).HasMaxLength(24).IsRequired();
        // A handle is unique within one white label; the same person may use the same handle on every brand.
        b.HasIndex(x => new { x.WhiteLabelId, x.Handle }).IsUnique();
        b.Property(x => x.AvatarUrl).HasMaxLength(2048); b.Property(x => x.Bio).HasMaxLength(500);
    }
}

internal sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> b)
    {
        b.ToTable("categories"); b.HasKey(x => x.Id); b.Property(x => x.Slug).HasMaxLength(100).IsRequired();
        b.Property(x => x.Title).HasMaxLength(120).IsRequired(); b.HasIndex(x => x.Slug).IsUnique();
    }
}

internal sealed class EventConfiguration : IEntityTypeConfiguration<PredictionEvent>
{
    public void Configure(EntityTypeBuilder<PredictionEvent> b)
    {
        b.ToTable("events"); b.HasKey(x => x.Id); b.Property(x => x.Slug).HasMaxLength(100).IsRequired();
        b.Property(x => x.Title).HasMaxLength(200).IsRequired(); b.Property(x => x.Description).HasMaxLength(10_000); b.Property(x => x.ImageUrl).HasMaxLength(2048);
        b.Property(x => x.Grouping).HasConversion<string>().HasMaxLength(30).IsRequired();
        b.Property(x => x.SeriesKey).HasMaxLength(200);
        b.HasIndex(x => new { x.CategoryId, x.Slug }).IsUnique(); b.HasIndex(x => new { x.SeriesKey, x.CreatedAt });
        b.HasOne<Category>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Markets).WithOne().HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class MarketConfiguration : IEntityTypeConfiguration<Market>
{
    public void Configure(EntityTypeBuilder<Market> b)
    {
        b.ToTable("markets", t =>
        {
            t.HasCheckConstraint("ck_markets_payout", "\"PayoutAtoms\" = 10000");
            t.HasCheckConstraint("ck_markets_window", "\"OpensAt\" < \"ClosesAt\"");
            t.HasCheckConstraint("ck_markets_book_version", "\"BookVersion\" >= 0");
            t.HasCheckConstraint("ck_markets_trading_ended", "\"TradingEndedAt\" IS NULL OR (\"TradingEndedAt\" >= \"OpensAt\" AND \"TradingEndedAt\" <= \"ClosesAt\")");
            t.HasCheckConstraint("ck_markets_strike_price", "\"StrikePrice\" IS NULL OR \"StrikePrice\" > 0");
            t.HasCheckConstraint("ck_markets_trading_closes", "\"TradingClosesAt\" IS NULL OR (\"TradingClosesAt\" > \"OpensAt\" AND \"TradingClosesAt\" < \"ClosesAt\")");
        });
        b.HasKey(x => x.Id); b.Property(x => x.Slug).HasMaxLength(100).IsRequired(); b.Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.Property(x => x.Rules).HasMaxLength(10_000).IsRequired(); b.Property(x => x.Template).HasConversion<string>().HasMaxLength(40);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30); b.Property(x => x.SourceProvider).HasMaxLength(40);
        b.Property(x => x.SourceSymbol).HasMaxLength(32); b.Property(x => x.SourceInterval).HasMaxLength(32);
        b.Property(x => x.StrikePrice).HasPrecision(38, 18);
        b.HasIndex(x => new { x.EventId, x.Slug }).IsUnique(); b.HasIndex(x => new { x.Status, x.ClosesAt });
        b.HasMany(x => x.Outcomes).WithOne().HasForeignKey(x => x.MarketId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class OutcomeConfiguration : IEntityTypeConfiguration<Outcome>
{
    public void Configure(EntityTypeBuilder<Outcome> b)
    {
        b.ToTable("outcomes", t => t.HasCheckConstraint("ck_outcomes_probability", "\"InitialProbabilityBps\" BETWEEN 1 AND 9999"));
        b.HasKey(x => x.Id); b.Property(x => x.Slug).HasMaxLength(100).IsRequired(); b.Property(x => x.Title).HasMaxLength(120).IsRequired();
        b.HasIndex(x => new { x.MarketId, x.Slug }).IsUnique(); b.HasIndex(x => new { x.MarketId, x.SortOrder }).IsUnique();
    }
}

internal sealed class HourlyMarketJobConfiguration : IEntityTypeConfiguration<HourlyMarketJob>
{
    public void Configure(EntityTypeBuilder<HourlyMarketJob> b)
    {
        b.ToTable("hourly_market_jobs", t =>
        {
            t.HasCheckConstraint("ck_hourly_jobs_period", "\"Period\" IN ('1h', '1d', '1mo', '1y')");
            t.HasCheckConstraint("ck_hourly_jobs_window", "(\"Period\" = '1h' AND \"ObservationStart\" = (date_trunc('hour', \"ObservationStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"ObservationEnd\" = \"ObservationStart\" + interval '1 hour') OR (\"Period\" = '1d' AND \"ObservationStart\" = (date_trunc('day', \"ObservationStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"ObservationEnd\" = \"ObservationStart\" + interval '1 day') OR (\"Period\" = '1mo' AND \"ObservationStart\" = (date_trunc('month', \"ObservationStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"ObservationEnd\" = \"ObservationStart\" + interval '1 month') OR (\"Period\" = '1y' AND \"ObservationStart\" = (date_trunc('year', \"ObservationStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"ObservationEnd\" = \"ObservationStart\" + interval '1 year')");
            t.HasCheckConstraint("ck_hourly_jobs_attempts", "\"Attempts\" >= 0");
            t.HasCheckConstraint("ck_hourly_jobs_retry", "\"NextAttemptAt\" IS NULL OR \"LastAttemptAt\" IS NOT NULL");
        });
        b.HasKey(x => x.Id); b.Property(x => x.AutomationKey).HasMaxLength(200).IsRequired(); b.Property(x => x.Symbol).HasMaxLength(32).IsRequired();
        b.Property(x => x.Period).HasMaxLength(10).HasDefaultValue("1h").IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30); b.Property(x => x.LastError).HasMaxLength(2_000);
        b.HasIndex(x => x.AutomationKey).IsUnique(); b.HasIndex(x => x.MarketId).IsUnique();
        b.HasIndex(x => new { x.Status, x.NextAttemptAt }); b.HasIndex(x => new { x.Symbol, x.ObservationStart });
        b.HasIndex(x => x.ResolutionId).IsUnique().HasFilter("\"ResolutionId\" IS NOT NULL");
        b.HasOne<PredictionEvent>().WithMany().HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Market>().WithOne().HasForeignKey<HourlyMarketJob>(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<MarketResolution>().WithMany().HasForeignKey(x => x.ResolutionId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ReferenceCandleConfiguration : IEntityTypeConfiguration<ReferenceCandle>
{
    public void Configure(EntityTypeBuilder<ReferenceCandle> b)
    {
        b.ToTable("reference_candles", t =>
        {
            t.HasCheckConstraint("ck_reference_candles_interval", "\"Interval\" IN ('1h', '1d', '1mo', '1y')");
            t.HasCheckConstraint("ck_reference_candles_window", "(\"Interval\" = '1h' AND \"WindowStart\" = (date_trunc('hour', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 hour') OR (\"Interval\" = '1d' AND \"WindowStart\" = (date_trunc('day', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 day') OR (\"Interval\" = '1mo' AND \"WindowStart\" = (date_trunc('month', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 month') OR (\"Interval\" = '1y' AND \"WindowStart\" = (date_trunc('year', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 year')");
            t.HasCheckConstraint("ck_reference_candles_values", "\"Open\" > 0 AND \"Close\" > 0 AND \"Low\" > 0 AND \"High\" >= \"Low\" AND \"High\" >= GREATEST(\"Open\", \"Close\") AND \"Low\" <= LEAST(\"Open\", \"Close\") AND \"Volume\" >= 0");
        });
        b.HasKey(x => x.Id); b.Property(x => x.Provider).HasMaxLength(40).IsRequired(); b.Property(x => x.Symbol).HasMaxLength(32).IsRequired();
        b.Property(x => x.Interval).HasMaxLength(10).HasDefaultValue("1h").IsRequired();
        b.Property(x => x.Low).HasPrecision(38, 18); b.Property(x => x.High).HasPrecision(38, 18); b.Property(x => x.Open).HasPrecision(38, 18);
        b.Property(x => x.Close).HasPrecision(38, 18); b.Property(x => x.Volume).HasPrecision(38, 18);
        b.Property(x => x.EvidenceJson).HasColumnType("jsonb"); b.Property(x => x.SourceUrl).HasMaxLength(2_048);
        b.HasIndex(x => x.JobId).IsUnique(); b.HasIndex(x => x.MarketId).IsUnique(); b.HasIndex(x => new { x.Provider, x.Symbol, x.WindowStart });
        b.HasOne<HourlyMarketJob>().WithOne().HasForeignKey<ReferenceCandle>(x => x.JobId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Market>().WithOne().HasForeignKey<ReferenceCandle>(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class QuoteCandleConfiguration : IEntityTypeConfiguration<QuoteCandle>
{
    public void Configure(EntityTypeBuilder<QuoteCandle> b)
    {
        b.ToTable("quote_candles", t =>
        {
            t.HasCheckConstraint("ck_quote_candles_interval", "\"Interval\" IN ('15m', '1h', '4h', '1d', '1mo')");
            t.HasCheckConstraint("ck_quote_candles_window", "(\"Interval\" = '15m' AND EXTRACT(SECOND FROM \"WindowStart\" AT TIME ZONE 'UTC') = 0 AND MOD(EXTRACT(MINUTE FROM \"WindowStart\" AT TIME ZONE 'UTC')::int, 15) = 0 AND \"WindowEnd\" = \"WindowStart\" + interval '15 minutes') OR (\"Interval\" = '1h' AND \"WindowStart\" = (date_trunc('hour', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 hour') OR (\"Interval\" = '4h' AND \"WindowStart\" = (date_trunc('hour', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND MOD(EXTRACT(HOUR FROM \"WindowStart\" AT TIME ZONE 'UTC')::int, 4) = 0 AND \"WindowEnd\" = \"WindowStart\" + interval '4 hours') OR (\"Interval\" = '1d' AND \"WindowStart\" = (date_trunc('day', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 day') OR (\"Interval\" = '1mo' AND \"WindowStart\" = (date_trunc('month', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 month')");
            t.HasCheckConstraint("ck_quote_candles_values", "\"Open\" > 0 AND \"Close\" > 0 AND \"Low\" > 0 AND \"High\" >= \"Low\" AND \"High\" >= GREATEST(\"Open\", \"Close\") AND \"Low\" <= LEAST(\"Open\", \"Close\") AND (\"Volume\" IS NULL OR \"Volume\" >= 0)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Provider).HasMaxLength(40).IsRequired();
        b.Property(x => x.Symbol).HasMaxLength(32).IsRequired();
        b.Property(x => x.Interval).HasMaxLength(10).IsRequired();
        b.Property(x => x.Open).HasPrecision(38, 18);
        b.Property(x => x.High).HasPrecision(38, 18);
        b.Property(x => x.Low).HasPrecision(38, 18);
        b.Property(x => x.Close).HasPrecision(38, 18);
        b.Property(x => x.Volume).HasPrecision(38, 18);
        b.Property(x => x.Source).HasMaxLength(40).IsRequired();
        b.HasIndex(x => new { x.Provider, x.Symbol, x.Interval, x.WindowStart }).IsUnique();
        b.HasIndex(x => new { x.Symbol, x.Interval, x.WindowStart });
    }
}

internal sealed class QuoteDisplayTickConfiguration : IEntityTypeConfiguration<QuoteDisplayTick>
{
    public void Configure(EntityTypeBuilder<QuoteDisplayTick> b)
    {
        b.ToTable("quote_display_ticks", t =>
            t.HasCheckConstraint("ck_quote_display_ticks_price", "\"Price\" > 0"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Provider).HasMaxLength(40).IsRequired();
        b.Property(x => x.Symbol).HasMaxLength(32).IsRequired();
        b.Property(x => x.Price).HasPrecision(38, 18);
        b.HasIndex(x => new { x.Provider, x.Symbol, x.At }).IsUnique();
        b.HasIndex(x => new { x.Symbol, x.At });
    }
}

internal sealed class TwelveDataDailyCreditUsageConfiguration : IEntityTypeConfiguration<TwelveDataDailyCreditUsage>
{
    public void Configure(EntityTypeBuilder<TwelveDataDailyCreditUsage> b)
    {
        b.ToTable("twelve_data_daily_credit_usage", t =>
            t.HasCheckConstraint("ck_twelve_data_daily_credit_usage_positive", "\"CreditsUsed\" > 0"));
        b.HasKey(x => x.UtcDay);
        b.Property(x => x.UtcDay).ValueGeneratedNever();
    }
}

internal sealed class TwelveDataMinuteCreditUsageConfiguration : IEntityTypeConfiguration<TwelveDataMinuteCreditUsage>
{
    public void Configure(EntityTypeBuilder<TwelveDataMinuteCreditUsage> b)
    {
        b.ToTable("twelve_data_minute_credit_usage", t =>
        {
            t.HasCheckConstraint("ck_twelve_data_minute_credit_usage_positive", "\"CreditsUsed\" > 0");
            t.HasCheckConstraint("ck_twelve_data_minute_credit_usage_aligned",
                "\"MinuteStart\" = date_trunc('minute', \"MinuteStart\")");
        });
        b.HasKey(x => x.MinuteStart);
        b.Property(x => x.MinuteStart).ValueGeneratedNever();
    }
}

internal sealed class TwelveDataRestObservationConfiguration : IEntityTypeConfiguration<TwelveDataRestObservation>
{
    public void Configure(EntityTypeBuilder<TwelveDataRestObservation> b)
    {
        b.ToTable("twelve_data_rest_observations", t =>
        {
            t.HasCheckConstraint("ck_twelve_data_rest_observations_interval",
                "\"Interval\" IN ('1h', '1d', '1mo', '1y')");
            t.HasCheckConstraint("ck_twelve_data_rest_observations_window",
                "(\"Interval\" = '1h' AND \"WindowStart\" = (date_trunc('hour', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 hour') OR (\"Interval\" = '1d' AND \"WindowStart\" = (date_trunc('day', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 day') OR (\"Interval\" = '1mo' AND \"WindowStart\" = (date_trunc('month', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 month') OR (\"Interval\" = '1y' AND \"WindowStart\" = (date_trunc('year', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 year')");
            t.HasCheckConstraint("ck_twelve_data_rest_observations_values",
                "\"CandleCount\" > 0 AND \"Open\" > 0 AND \"Close\" > 0 AND \"Low\" > 0 AND \"High\" >= \"Low\" AND \"High\" >= GREATEST(\"Open\", \"Close\") AND \"Low\" <= LEAST(\"Open\", \"Close\") AND \"Volume\" >= 0");
            t.HasCheckConstraint("ck_twelve_data_rest_observations_fingerprint",
                "length(\"SeriesFingerprint\") = 64 AND \"SeriesFingerprint\" ~ '^[0-9a-f]{64}$'");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Symbol).HasMaxLength(32).IsRequired();
        b.Property(x => x.Interval).HasMaxLength(10).IsRequired();
        b.Property(x => x.SeriesFingerprint).HasMaxLength(64).IsRequired();
        b.Property(x => x.Open).HasPrecision(38, 18);
        b.Property(x => x.High).HasPrecision(38, 18);
        b.Property(x => x.Low).HasPrecision(38, 18);
        b.Property(x => x.Close).HasPrecision(38, 18);
        b.Property(x => x.Volume).HasPrecision(38, 18);
        b.Property(x => x.EvidenceSource).HasMaxLength(2_048).IsRequired();
        b.HasIndex(x => new { x.Symbol, x.Interval, x.WindowStart, x.WindowEnd, x.ObservedAt });
    }
}

internal sealed class WalletAccountConfiguration : IEntityTypeConfiguration<WalletAccount>
{
    public void Configure(EntityTypeBuilder<WalletAccount> b)
    {
        b.ToTable("wallet_accounts", t =>
        {
            t.HasCheckConstraint("ck_wallet_available", "\"AvailableAtoms\" >= 0");
            t.HasCheckConstraint("ck_wallet_reserved", "\"ReservedAtoms\" >= 0");
        });
        b.HasKey(x => x.Id); b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(30); b.Property(x => x.Name).HasMaxLength(120).IsRequired();
        b.HasData(WalletAccount.CreateTradingFeeRevenue());
        b.HasIndex(x => x.Kind).IsUnique().HasFilter("\"Kind\" IN ('Treasury', 'TradingFeeRevenue')");
        b.HasIndex(x => x.OwnerUserId).IsUnique().HasFilter("\"OwnerUserId\" IS NOT NULL");
        b.HasOne<User>().WithOne().HasForeignKey<WalletAccount>(x => x.OwnerUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class LedgerJournalConfiguration : IEntityTypeConfiguration<LedgerJournal>
{
    public void Configure(EntityTypeBuilder<LedgerJournal> b)
    {
        b.ToTable("ledger_journals"); b.HasKey(x => x.Id); b.Property(x => x.Type).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Reference).HasMaxLength(200).IsRequired(); b.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
        b.HasIndex(x => x.IdempotencyKey).IsUnique(); b.HasMany(x => x.Entries).WithOne().HasForeignKey(x => x.JournalId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Entries).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class LedgerEntryConfiguration : IEntityTypeConfiguration<LedgerEntry>
{
    public void Configure(EntityTypeBuilder<LedgerEntry> b)
    {
        b.ToTable("ledger_entries", t => t.HasCheckConstraint("ck_ledger_entry_nonzero", "\"AmountAtoms\" <> 0"));
        b.HasKey(x => x.Id); b.Property(x => x.Bucket).HasConversion<string>().HasMaxLength(20); b.HasIndex(x => new { x.AccountId, x.Id });
        b.HasOne<WalletAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> b)
    {
        b.ToTable("orders", t =>
        {
            t.HasCheckConstraint("ck_orders_price", "\"LimitPriceAtoms\" BETWEEN 100 AND 9900");
            t.HasCheckConstraint("ck_orders_quantity", "\"Quantity\" > 0 AND \"FilledQuantity\" >= 0 AND \"FilledQuantity\" <= \"Quantity\"");
            t.HasCheckConstraint("ck_orders_sequence", "\"BookSequence\" > 0");
            t.HasCheckConstraint("ck_orders_reservation", "\"ReservedAtoms\" IS NULL OR \"ReservedAtoms\" >= 0");
            t.HasCheckConstraint("ck_orders_fee_snapshot", "(\"FeeProfileId\" IS NULL AND \"FeeProfileRevision\" IS NULL AND \"FeeModel\" IS NULL AND \"SnapshotTakerFeeRate\" IS NULL AND \"SnapshotMakerFeeRate\" IS NULL) OR (\"FeeProfileId\" IS NOT NULL AND \"FeeProfileRevision\" IS NOT NULL AND \"FeeModel\" IS NOT NULL AND \"SnapshotTakerFeeRate\" IS NOT NULL AND \"SnapshotMakerFeeRate\" IS NOT NULL AND \"SnapshotTakerFeeRate\" BETWEEN 0 AND 1 AND \"SnapshotMakerFeeRate\" BETWEEN 0 AND 1)");
        });
        b.HasKey(x => x.Id); b.Property(x => x.Side).HasConversion<string>().HasMaxLength(10); b.Property(x => x.TimeInForce).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Source).HasConversion<string>().HasMaxLength(20); b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.PlacementStatus).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.FeeModel).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.SnapshotTakerFeeRate).HasPrecision(7, 6); b.Property(x => x.SnapshotMakerFeeRate).HasPrecision(7, 6);
        b.HasOne<TradingFeeProfile>().WithMany().HasForeignKey(x => x.FeeProfileId).OnDelete(DeleteBehavior.Restrict);
        b.Ignore(x => x.RemainingQuantity); b.Ignore(x => x.IsOpen); b.HasIndex(x => new { x.AccountId, x.ClientOrderId }).IsUnique();
        b.HasIndex(x => new { x.OutcomeId, x.BookSequence }).IsUnique();
        b.HasIndex(x => new { x.OutcomeId, x.Side, x.Status, x.LimitPriceAtoms, x.BookSequence });
        b.HasIndex(x => new { x.AccountId, x.CreatedAt, x.Id });
        b.HasIndex(x => new { x.AccountId, x.Status, x.CreatedAt });
        b.HasOne<WalletAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Market>().WithMany().HasForeignKey(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Outcome>().WithMany().HasForeignKey(x => x.OutcomeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class FillConfiguration : IEntityTypeConfiguration<Fill>
{
    public void Configure(EntityTypeBuilder<Fill> b)
    {
        b.ToTable("fills", t =>
        {
            t.HasCheckConstraint("ck_fills_price", "\"PriceAtoms\" BETWEEN 100 AND 9900");
            t.HasCheckConstraint("ck_fills_quantity", "\"Quantity\" > 0 AND \"GrossAtoms\" > 0");
            t.HasCheckConstraint("ck_fills_execution_order", "\"MatchSequence\" > 0 AND \"ExecutionIndex\" >= 0");
            t.HasCheckConstraint("ck_fills_counterparty_kind", "(\"Kind\" = 'Trade' AND \"SellOrderId\" IS NOT NULL AND \"SellerAccountId\" IS NOT NULL) OR (\"Kind\" = 'CompleteSetMint' AND \"SellOrderId\" IS NULL AND \"SellerAccountId\" IS NULL)");
        });
        b.HasKey(x => x.Id); b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.MakerFeeRate).HasPrecision(7, 6); b.Property(x => x.TakerFeeRate).HasPrecision(7, 6);
        b.Property(x => x.MakerFeeRate).HasDefaultValue(0m); b.Property(x => x.TakerFeeRate).HasDefaultValue(0m);
        b.Property(x => x.BuyerFeeAtoms).HasDefaultValue(0L); b.Property(x => x.SellerFeeAtoms).HasDefaultValue(0L);
        b.Property(x => x.FeeProfileRevision).HasDefaultValue(0L);
        b.HasOne<TradingFeeProfile>().WithMany().HasForeignKey(x => x.FeeProfileId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.BuyerFeeModel).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.SellerFeeModel).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.BuyerAppliedFeeRate).HasPrecision(7, 6); b.Property(x => x.SellerAppliedFeeRate).HasPrecision(7, 6);
        b.HasOne<TradingFeeProfile>().WithMany().HasForeignKey(x => x.BuyerFeeProfileId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TradingFeeProfile>().WithMany().HasForeignKey(x => x.SellerFeeProfileId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OutcomeId, x.CreatedAt, x.MatchSequence, x.ExecutionIndex });
        b.HasIndex(x => new { x.MarketId, x.CreatedAt, x.MatchSequence, x.ExecutionIndex });
        b.HasIndex(x => new { x.BuyerAccountId, x.CreatedAt });
        b.HasIndex(x => new { x.SellerAccountId, x.CreatedAt });
        b.HasOne<Market>().WithMany().HasForeignKey(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Outcome>().WithMany().HasForeignKey(x => x.OutcomeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<WalletAccount>().WithMany().HasForeignKey(x => x.BuyerAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<WalletAccount>().WithMany().HasForeignKey(x => x.SellerAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Order>().WithMany().HasForeignKey(x => x.MakerOrderId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Order>().WithMany().HasForeignKey(x => x.TakerOrderId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.ExecutionGroupId); b.HasIndex(x => x.TakerOrderId);
        b.HasOne<Order>().WithMany().HasForeignKey(x => x.BuyOrderId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Order>().WithMany().HasForeignKey(x => x.SellOrderId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PositionConfiguration : IEntityTypeConfiguration<Position>
{
    public void Configure(EntityTypeBuilder<Position> b)
    {
        b.ToTable("positions", t =>
        {
            t.HasCheckConstraint("ck_positions_quantity", "\"Quantity\" >= 0 AND \"ReservedQuantity\" >= 0 AND \"ReservedQuantity\" <= \"Quantity\"");
            t.HasCheckConstraint("ck_positions_cost", "\"CostBasisAtoms\" >= 0");
        });
        b.HasKey(x => x.Id); b.Ignore(x => x.FreeQuantity); b.HasIndex(x => new { x.AccountId, x.OutcomeId }).IsUnique();
        b.HasOne<WalletAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Outcome>().WithMany().HasForeignKey(x => x.OutcomeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PositionMovementConfiguration : IEntityTypeConfiguration<PositionMovement>
{
    public void Configure(EntityTypeBuilder<PositionMovement> b)
    {
        b.ToTable("position_movements", t => t.HasCheckConstraint("ck_position_movements_quantity", "\"Quantity\" > 0")); b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.FromAccountId, x.CreatedAt });
        b.HasIndex(x => new { x.ToAccountId, x.CreatedAt });
        b.HasOne<Outcome>().WithMany().HasForeignKey(x => x.OutcomeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<WalletAccount>().WithMany().HasForeignKey(x => x.FromAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<WalletAccount>().WithMany().HasForeignKey(x => x.ToAccountId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20); b.Property(x => x.Reference).HasMaxLength(200).IsRequired(); b.HasIndex(x => new { x.OutcomeId, x.CreatedAt });
    }
}

internal sealed class MarketCollateralConfiguration : IEntityTypeConfiguration<MarketCollateral>
{
    public void Configure(EntityTypeBuilder<MarketCollateral> b)
    {
        b.ToTable("market_collateral", t => t.HasCheckConstraint("ck_collateral_full_sets", "\"OutstandingSets\" >= 0 AND \"LockedAtoms\" = \"OutstandingSets\" * 10000"));
        b.HasKey(x => x.Id); b.HasIndex(x => x.MarketId).IsUnique(); b.HasIndex(x => x.AccountId).IsUnique();
        b.HasOne<Market>().WithOne().HasForeignKey<MarketCollateral>(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<WalletAccount>().WithOne().HasForeignKey<MarketCollateral>(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MarketMakerConfigConfiguration : IEntityTypeConfiguration<MarketMakerConfig>
{
    public void Configure(EntityTypeBuilder<MarketMakerConfig> b)
    {
        b.ToTable("market_maker_configs", t =>
        {
            t.HasCheckConstraint("ck_mm_spread", "\"SpreadAtoms\" BETWEEN 2 AND 9999");
            t.HasCheckConstraint("ck_mm_levels", "\"Levels\" BETWEEN 1 AND 10 AND \"LevelSpacingAtoms\" BETWEEN 1 AND 9999");
            t.HasCheckConstraint("ck_mm_limits", "\"QuoteSize\" > 0 AND \"MaxCashBudgetAtoms\" > 0 AND \"MaxInventoryPerOutcome\" > 0");
        });
        b.HasKey(x => x.Id); b.HasIndex(x => x.MarketId).IsUnique();
        b.HasOne<Market>().WithOne().HasForeignKey<MarketMakerConfig>(x => x.MarketId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<WalletAccount>().WithMany().HasForeignKey(x => x.SystemAccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MarketMakerStateConfiguration : IEntityTypeConfiguration<MarketMakerState>
{
    public void Configure(EntityTypeBuilder<MarketMakerState> b)
    {
        b.ToTable("market_maker_states", t =>
        {
            t.HasCheckConstraint("ck_mm_state_versions", "\"LastRefreshVersion\" >= 0 AND \"LastBookVersion\" >= 0");
            t.HasCheckConstraint("ck_mm_state_errors", "\"ConsecutiveErrors\" >= 0");
        });
        b.HasKey(x => x.Id); b.Property(x => x.LastError).HasMaxLength(2_000); b.HasIndex(x => x.MarketId).IsUnique();
        b.HasOne<Market>().WithOne().HasForeignKey<MarketMakerState>(x => x.MarketId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class MarketResolutionConfiguration : IEntityTypeConfiguration<MarketResolution>
{
    public void Configure(EntityTypeBuilder<MarketResolution> b)
    {
        b.ToTable("market_resolutions"); b.HasKey(x => x.Id); b.Property(x => x.Method).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20); b.Property(x => x.EvidenceJson).HasColumnType("jsonb"); b.Property(x => x.SourceUrl).HasMaxLength(2048);
        b.HasIndex(x => x.MarketId).IsUnique(); b.HasOne<Market>().WithOne().HasForeignKey<MarketResolution>(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Payouts).WithOne().HasForeignKey(x => x.ResolutionId).OnDelete(DeleteBehavior.Restrict); b.Navigation(x => x.Payouts).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class ResolutionPayoutConfiguration : IEntityTypeConfiguration<ResolutionPayout>
{
    public void Configure(EntityTypeBuilder<ResolutionPayout> b)
    {
        b.ToTable("resolution_payouts", t => t.HasCheckConstraint("ck_resolution_payout", "\"PayoutAtoms\" BETWEEN 0 AND 10000")); b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.ResolutionId, x.OutcomeId }).IsUnique(); b.HasOne<Outcome>().WithMany().HasForeignKey(x => x.OutcomeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> b)
    {
        b.ToTable("outbox_messages", t => t.HasCheckConstraint("ck_outbox_audience", "(\"Audience\" = 'System' AND \"MarketId\" IS NULL AND \"UserId\" IS NULL) OR (\"Audience\" = 'PublicMarket' AND \"MarketId\" IS NOT NULL AND \"UserId\" IS NULL) OR (\"Audience\" = 'PrivateUser' AND \"MarketId\" IS NULL AND \"UserId\" IS NOT NULL)"));
        b.HasKey(x => x.Id); b.Property(x => x.Type).HasMaxLength(200).IsRequired(); b.Property(x => x.PayloadJson).HasColumnType("jsonb"); b.Property(x => x.LastError).HasMaxLength(2000);
        b.Property(x => x.Sequence).UseIdentityByDefaultColumn(); b.Property(x => x.Audience).HasConversion<string>().HasMaxLength(20).HasDefaultValue(OutboxAudience.System);
        b.HasIndex(x => x.OccurredAt);
        b.HasIndex(x => x.DispatchLeaseId).HasFilter("\"DispatchLeaseId\" IS NOT NULL");
        b.HasIndex(x => x.Sequence).IsUnique(); b.HasIndex(x => new { x.ProcessedAt, x.Sequence }); b.HasIndex(x => new { x.UserId, x.ProcessedAt });
    }
}

internal sealed class PlatformSafetyStateConfiguration : IEntityTypeConfiguration<PlatformSafetyState>
{
    public void Configure(EntityTypeBuilder<PlatformSafetyState> b)
    {
        b.ToTable("platform_safety_state");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.StopReason).HasMaxLength(2_000);
        b.Property(x => x.RecoveryReason).HasMaxLength(500);
        b.HasData(PlatformSafetyState.CreateOperational(
            new DateTimeOffset(2026, 8, 12, 0, 0, 0, TimeSpan.Zero)));
    }
}
