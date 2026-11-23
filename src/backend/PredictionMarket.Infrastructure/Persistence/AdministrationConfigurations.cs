using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Branding;

namespace PredictionMarket.Infrastructure.Persistence;

internal sealed class AdminAccountConfiguration : IEntityTypeConfiguration<AdminAccount>
{
    public void Configure(EntityTypeBuilder<AdminAccount> b)
    {
        b.ToTable("admin_accounts", t => t.HasCheckConstraint("ck_admin_accounts_status", "\"Status\" IN ('Active', 'Disabled')"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Email).HasMaxLength(AdminAccount.MaximumEmailLength).IsRequired();
        b.Property(x => x.NormalizedEmail).HasMaxLength(AdminAccount.MaximumEmailLength).IsRequired();
        b.HasIndex(x => x.NormalizedEmail).IsUnique();
        b.Property(x => x.DisplayName).HasMaxLength(AdminAccount.MaximumDisplayNameLength).IsRequired();
        b.Property(x => x.PasswordHash).HasMaxLength(512);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        b.Property(x => x.IsSuperAdmin).HasDefaultValue(false);
        b.HasIndex(x => new { x.WhiteLabelId, x.CreatedAt });
        b.HasIndex(x => x.RoleId);
        b.HasOne<WhiteLabel>().WithMany().HasForeignKey(x => x.WhiteLabelId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<AdminRole>().WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AdminRoleConfiguration : IEntityTypeConfiguration<AdminRole>
{
    public void Configure(EntityTypeBuilder<AdminRole> b)
    {
        // A system role is shared by every white label; a custom role belongs to exactly one.
        b.ToTable("admin_roles", t => t.HasCheckConstraint("ck_admin_roles_scope",
            "(\"IsSystem\" AND \"WhiteLabelId\" IS NULL AND \"Key\" IS NOT NULL) OR (NOT \"IsSystem\" AND \"WhiteLabelId\" IS NOT NULL)"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Key).HasMaxLength(40);
        b.Property(x => x.Name).HasMaxLength(AdminRole.MaximumNameLength).IsRequired();
        b.Property(x => x.Permissions).HasColumnType("text[]").IsRequired();
        b.Ignore(x => x.GrantedPermissions);
        b.HasIndex(x => x.Key).IsUnique().HasFilter("\"Key\" IS NOT NULL");
        b.HasIndex(x => new { x.WhiteLabelId, x.Name }).IsUnique().HasFilter("\"WhiteLabelId\" IS NOT NULL");
        b.HasOne<WhiteLabel>().WithMany().HasForeignKey(x => x.WhiteLabelId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AdminSessionConfiguration : IEntityTypeConfiguration<AdminSession>
{
    public void Configure(EntityTypeBuilder<AdminSession> b)
    {
        b.ToTable("admin_sessions");
        b.HasKey(x => x.Id);
        b.HasOne<AdminAccount>().WithMany().HasForeignKey(x => x.AdminId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.ExpiresAt);
    }
}
