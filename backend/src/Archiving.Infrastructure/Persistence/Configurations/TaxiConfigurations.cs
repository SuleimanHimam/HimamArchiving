using Archiving.Domain.Core;
using Archiving.Domain.Taxi;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Archiving.Infrastructure.Persistence.Configurations;

// The taxi system lives in the parking schema (standards §3.3). Employees and sites are references into core, never copies;
// the receipt is known by its id and number only, because it is the cash desk's.

internal sealed class DeparturePermitConfiguration : IEntityTypeConfiguration<DeparturePermit>
{
    public void Configure(EntityTypeBuilder<DeparturePermit> b)
    {
        b.Property(x => x.Number).HasMaxLength(32);
        b.Property(x => x.DriverPermitNumber).HasMaxLength(32).IsRequired();
        b.Property(x => x.DriverName).HasMaxLength(200).IsRequired();
        b.Property(x => x.PlateNumber).HasMaxLength(20).IsRequired();
        b.Property(x => x.PlateKey).HasMaxLength(20).IsRequired();
        b.Property(x => x.SearchKey).HasMaxLength(300).IsRequired();
        b.Property(x => x.MobileEnc).HasMaxLength(512);
        b.Property(x => x.Amount).Shekels();
        b.Property(x => x.CancelReason).HasMaxLength(1000);
        b.HasIndex(x => x.Number).IsUnique().HasFilter("[number] IS NOT NULL");
        b.HasIndex(x => x.ReceiptId).IsUnique().HasFilter("[receipt_id] IS NOT NULL");
        b.HasIndex(x => x.RequestKey).IsUnique();
        b.HasIndex(x => new { x.SiteId, x.Status, x.IssuedAt });
        b.HasIndex(x => new { x.SiteId, x.PlateKey });
        b.HasIndex(x => x.IssuedAt);
        b.HasOne<Site>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Employee>().WithMany().HasForeignKey(x => x.IssuedByEmployeeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Employee>().WithMany().HasForeignKey(x => x.GateEmployeeId).OnDelete(DeleteBehavior.Restrict);
        b.MapPlatformTable("parking", "departure_permits");
    }
}
