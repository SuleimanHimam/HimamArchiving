using Archiving.Domain.Core;
using Archiving.Domain.Parking;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Archiving.Infrastructure.Persistence.Configurations;

// المبيت, in the parking schema (standards §3.3). Employees, sites and car parks are references into core, never copies.

internal sealed class ParkingLotConfiguration : IEntityTypeConfiguration<ParkingLot>
{
    public void Configure(EntityTypeBuilder<ParkingLot> b)
    {
        b.HasIndex(x => x.SiteLocationId).IsUnique();
        b.HasOne(x => x.Location).WithMany().HasForeignKey(x => x.SiteLocationId).OnDelete(DeleteBehavior.Restrict);
        b.MapPlatformTable("parking", "lots");
    }
}

internal sealed class VehicleTypeConfiguration : IEntityTypeConfiguration<VehicleType>
{
    public void Configure(EntityTypeBuilder<VehicleType> b)
    {
        b.Property(x => x.Name).HasMaxLength(100).IsRequired();
        b.HasIndex(x => x.Name).IsUnique().HasFilter("[is_deleted] = 0");
        b.MapPlatformTable("parking", "vehicle_types");
    }
}

internal sealed class ParkingRequestConfiguration : IEntityTypeConfiguration<ParkingRequest>
{
    public void Configure(EntityTypeBuilder<ParkingRequest> b)
    {
        b.Property(x => x.Number).HasMaxLength(32).IsRequired();
        b.Property(x => x.DocumentNumberEnc).HasMaxLength(512).IsRequired();
        b.Property(x => x.DocumentHash).HasMaxLength(32).IsRequired();
        b.Property(x => x.DriverName).HasMaxLength(200).IsRequired();
        b.Property(x => x.MobileEnc).HasMaxLength(512).IsRequired();
        b.Property(x => x.SearchKey).HasMaxLength(300).IsRequired();
        b.Property(x => x.PlateNumber).HasMaxLength(20).IsRequired();
        b.Property(x => x.PlateKey).HasMaxLength(20).IsRequired();
        b.Property(x => x.Color).HasMaxLength(50);
        b.Property(x => x.PaperTicketNumber).HasMaxLength(32);
        b.Property(x => x.OtherReceiverName).HasMaxLength(200);
        b.Property(x => x.OtherReceiverDocumentEnc).HasMaxLength(512);
        b.Property(x => x.Note).HasMaxLength(1000);
        b.Property(x => x.CancelReason).HasMaxLength(1000);
        b.HasIndex(x => x.Number).IsUnique();
        b.HasIndex(x => x.RequestKey).IsUnique();
        // Not unique: a plate typed in part may be two cars.
        b.HasIndex(x => new { x.SiteId, x.PlateKey }).HasFilter("[status] = 0 AND [is_deleted] = 0");
        b.HasIndex(x => new { x.SiteId, x.Status, x.ReceivedAt });
        b.HasIndex(x => new { x.SiteId, x.DocumentHash });
        b.HasOne<Site>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Lot).WithMany().HasForeignKey(x => x.LotId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.VehicleType).WithMany().HasForeignKey(x => x.VehicleTypeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Employee>().WithMany().HasForeignKey(x => x.ParkedByEmployeeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Employee>().WithMany().HasForeignKey(x => x.ReceivedByEmployeeId).OnDelete(DeleteBehavior.Restrict);
        b.MapPlatformTable("parking", "parking_requests");
    }
}

internal sealed class ParkingBookingConfiguration : IEntityTypeConfiguration<ParkingBooking>
{
    public void Configure(EntityTypeBuilder<ParkingBooking> b)
    {
        b.Property(x => x.Number).HasMaxLength(32).IsRequired();
        b.Property(x => x.ExternalReference).HasMaxLength(64).IsRequired();
        b.Property(x => x.DocumentNumberEnc).HasMaxLength(512).IsRequired();
        b.Property(x => x.DocumentHash).HasMaxLength(32).IsRequired();
        b.Property(x => x.DriverName).HasMaxLength(200).IsRequired();
        b.Property(x => x.MobileEnc).HasMaxLength(512).IsRequired();
        b.Property(x => x.SearchKey).HasMaxLength(300).IsRequired();
        b.Property(x => x.PlateNumber).HasMaxLength(20).IsRequired();
        b.Property(x => x.PlateKey).HasMaxLength(20).IsRequired();
        b.Property(x => x.OtherReceiverName).HasMaxLength(200);
        b.Property(x => x.CancelReason).HasMaxLength(1000);
        b.HasIndex(x => x.Number).IsUnique();
        b.HasIndex(x => x.ExternalReference).IsUnique();
        b.HasIndex(x => x.RequestId).IsUnique().HasFilter("[request_id] IS NOT NULL");
        b.HasIndex(x => new { x.SiteId, x.Status });
        b.HasOne<Site>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Lot).WithMany().HasForeignKey(x => x.LotId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.VehicleType).WithMany().HasForeignKey(x => x.VehicleTypeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ParkingRequest>().WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Restrict);
        b.MapPlatformTable("parking", "parking_bookings");
    }
}

internal sealed class RequestPhotoConfiguration : IEntityTypeConfiguration<RequestPhoto>
{
    public void Configure(EntityTypeBuilder<RequestPhoto> b)
    {
        b.Property(x => x.StorageKey).HasMaxLength(500).IsRequired();
        b.Property(x => x.ContentType).HasMaxLength(100).IsRequired();
        b.Property(x => x.Checksum).HasMaxLength(128).IsRequired();
        b.Property(x => x.RemoveReason).HasMaxLength(1000);
        b.HasOne<ParkingRequest>().WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Restrict);
        b.MapPlatformTable("parking", "request_photos");
    }
}

internal sealed class RequestEventConfiguration : IEntityTypeConfiguration<RequestEvent>
{
    public void Configure(EntityTypeBuilder<RequestEvent> b)
    {
        b.Property(x => x.Reason).HasMaxLength(1000);
        b.HasOne<ParkingRequest>().WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Restrict);
        b.MapPlatformTable("parking", "request_events");
    }
}

internal sealed class DocumentHashKeyConfiguration : IEntityTypeConfiguration<DocumentHashKey>
{
    public void Configure(EntityTypeBuilder<DocumentHashKey> b)
    {
        b.Property(x => x.KeyEnc).HasMaxLength(512).IsRequired();
        b.MapPlatformTable("parking", "document_hash_keys");
    }
}
