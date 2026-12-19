using Archiving.Domain.Core;
using Archiving.Domain.Finance;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Archiving.Infrastructure.Persistence.Configurations;

// Finance schema (fin). Money is decimal(18,2). Cashiers and sites are references into core, never copies (standards §3.3).

internal static class FinanceSchema
{
    public const string Name = "fin";
    public static PropertyBuilder<decimal> Shekels(this PropertyBuilder<decimal> p) => p.HasPrecision(18, 2);
    public static PropertyBuilder<decimal?> Shekels(this PropertyBuilder<decimal?> p) => p.HasPrecision(18, 2);
}

internal sealed class TariffConfiguration : IEntityTypeConfiguration<Tariff>
{
    public void Configure(EntityTypeBuilder<Tariff> b)
    {
        b.Property(x => x.Amount).Shekels();
        b.Property(x => x.DecisionNumber).HasMaxLength(64);
        b.Property(x => x.Note).HasMaxLength(500);
        b.HasIndex(x => new { x.Kind, x.FromDate }).IsUnique().HasFilter("[is_deleted] = 0");
        b.MapPlatformTable(FinanceSchema.Name, "tariffs");
    }
}

internal sealed class CashShiftConfiguration : IEntityTypeConfiguration<CashShift>
{
    public void Configure(EntityTypeBuilder<CashShift> b)
    {
        b.Property(x => x.Number).HasMaxLength(32).IsRequired();
        b.Property(x => x.CountedCash).Shekels();
        b.Property(x => x.ExpectedCash).Shekels();
        b.Property(x => x.ExpectedCard).Shekels();
        b.Property(x => x.Difference).Shekels();
        b.Property(x => x.DifferenceReason).HasMaxLength(1000);
        b.Property(x => x.ReturnReason).HasMaxLength(1000);
        b.HasIndex(x => x.Number).IsUnique();
        // One open till per cashier and system, whatever the application servers do at the same moment.
        b.HasIndex(x => new { x.CashierEmployeeId, x.Stream }).IsUnique().HasFilter("[status] = 0 AND [is_deleted] = 0");
        b.HasIndex(x => new { x.Status, x.Stream, x.SiteId });
        b.HasIndex(x => x.OpenedAt);
        b.HasOne<Site>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Employee>().WithMany().HasForeignKey(x => x.CashierEmployeeId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Receipts).WithOne(r => r.CashShift).HasForeignKey(r => r.CashShiftId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Counts).WithOne(c => c.CashShift).HasForeignKey(c => c.CashShiftId).OnDelete(DeleteBehavior.Restrict);
        b.MapPlatformTable(FinanceSchema.Name, "shifts");
    }
}

internal sealed class CashCountConfiguration : IEntityTypeConfiguration<CashCount>
{
    public void Configure(EntityTypeBuilder<CashCount> b)
    {
        b.Property(x => x.Amount).Shekels();
        b.Property(x => x.Note).HasMaxLength(500);
        b.MapPlatformTable(FinanceSchema.Name, "cash_counts");
    }
}

internal sealed class ReceiptConfiguration : IEntityTypeConfiguration<Receipt>
{
    public void Configure(EntityTypeBuilder<Receipt> b)
    {
        b.Property(x => x.Number).HasMaxLength(32).IsRequired();
        b.Property(x => x.SourceType).HasMaxLength(32).IsRequired();
        b.Property(x => x.Reference).HasMaxLength(32).IsRequired();
        b.Property(x => x.UnitAmount).Shekels();
        b.Property(x => x.Amount).Shekels();
        b.Property(x => x.CardReference).HasMaxLength(32);
        b.Property(x => x.VoidReason).HasMaxLength(1000);
        b.HasIndex(x => x.Number).IsUnique();
        // Nobody pays twice for the same thing: one standing receipt per record and fee. CashDesk also refuses a fee that
        // only replaces one already paid (Fees.AlternativesOf).
        b.HasIndex(x => new { x.SourceType, x.SourceId, x.Kind }).IsUnique()
            .HasFilter("[is_voided] = 0 AND [reverses_receipt_id] IS NULL AND [is_deleted] = 0");
        b.HasIndex(x => x.ReversesReceiptId).IsUnique().HasFilter("[reverses_receipt_id] IS NOT NULL");
        b.HasIndex(x => x.IssuedAt);
        b.HasOne<Tariff>().WithMany().HasForeignKey(x => x.TariffId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Receipt>().WithMany().HasForeignKey(x => x.ReversesReceiptId).OnDelete(DeleteBehavior.Restrict);
        b.MapPlatformTable(FinanceSchema.Name, "receipts");
    }
}

internal sealed class BankDepositConfiguration : IEntityTypeConfiguration<BankDeposit>
{
    public void Configure(EntityTypeBuilder<BankDeposit> b)
    {
        b.Property(x => x.Number).HasMaxLength(32).IsRequired();
        b.Property(x => x.Amount).Shekels();
        b.Property(x => x.Note).HasMaxLength(500);
        b.Property(x => x.SlipNumber).HasMaxLength(64);
        b.Property(x => x.SlipAmount).Shekels();
        b.Property(x => x.SlipStorageKey).HasMaxLength(256);
        b.Property(x => x.SlipContentType).HasMaxLength(64);
        b.Property(x => x.SlipChecksum).HasMaxLength(128);
        b.Property(x => x.DifferenceReason).HasMaxLength(1000);
        b.Property(x => x.CancelReason).HasMaxLength(1000);
        b.HasIndex(x => x.Number).IsUnique();
        b.HasIndex(x => new { x.Status, x.Stream, x.SiteId });
        b.HasOne<Site>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Shifts).WithOne().HasForeignKey(s => s.BankDepositId).OnDelete(DeleteBehavior.Restrict);
        b.MapPlatformTable(FinanceSchema.Name, "bank_deposits");
    }
}
