using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Archiving.Infrastructure.Persistence.Configurations;

/// <summary>ARCHIVE: the registry and internal correspondence. The older correspondence tables predate the schemas and
/// stay where they are; new tables go here.</summary>
internal static class ArchiveSchema
{
    public const string Name = "archive";
}

internal sealed class MailExceptionConfiguration : IEntityTypeConfiguration<MailException>
{
    public void Configure(EntityTypeBuilder<MailException> b)
    {
        b.Property(x => x.Reason).HasMaxLength(1000).IsRequired();
        b.Property(x => x.DecisionNote).HasMaxLength(2000);
        b.HasIndex(x => new { x.RequesterUserId, x.TargetUserId, x.Status });
        b.HasOne<User>().WithMany().HasForeignKey(x => x.RequesterUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.TargetUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApprovalRequest>().WithMany().HasForeignKey(x => x.ApprovalRequestId).OnDelete(DeleteBehavior.Restrict);
        b.MapPlatformTable(ArchiveSchema.Name, "mail_exceptions");
    }
}

internal sealed class MailSettingConfiguration : IEntityTypeConfiguration<MailSetting>
{
    public void Configure(EntityTypeBuilder<MailSetting> b)
    {
        b.Property(x => x.Key).HasMaxLength(64).IsRequired();
        b.Property(x => x.Value).HasMaxLength(500).IsRequired();
        b.HasIndex(x => x.Key).IsUnique().HasFilter("[is_deleted] = 0");
        b.MapPlatformTable(ArchiveSchema.Name, "mail_settings");
    }
}
