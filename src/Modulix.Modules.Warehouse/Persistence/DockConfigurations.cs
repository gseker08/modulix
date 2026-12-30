using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Warehouse.Domain;

namespace Modulix.Modules.Warehouse.Persistence;

internal sealed class DockConfiguration : IEntityTypeConfiguration<Dock>
{
    public void Configure(EntityTypeBuilder<Dock> builder)
    {
        WarehouseTables.ConfigureCommon(builder, "Docks");
        builder.Property(d => d.Code).HasMaxLength(Dock.CodeMaxLength).IsRequired();
        builder.Property(d => d.Name).HasMaxLength(Dock.NameMaxLength).IsRequired();
        builder.Property(d => d.Description).HasMaxLength(Dock.DescriptionMaxLength);
        builder.Property(d => d.IsActive).HasDefaultValue(true);

        builder.HasIndex(d => new { d.TenantId, d.FacilityId, d.Code }).IsUnique().HasDatabaseName("UX_Docks_Code");

        // Tesis aynı tenant'ta olmalıdır; rampası olan tesis silinemez.
        builder.HasOne<Facility>().WithMany().HasForeignKey(d => new { d.TenantId, d.FacilityId })
            .HasPrincipalKey(f => new { f.TenantId, f.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DockAppointmentConfiguration : IEntityTypeConfiguration<DockAppointment>
{
    public void Configure(EntityTypeBuilder<DockAppointment> builder)
    {
        WarehouseTables.ConfigureCommon(builder, "DockAppointments");
        builder.Property(a => a.Direction).HasMaxLength(DockAppointment.DirectionMaxLength).IsUnicode(false).IsRequired();
        builder.Property(a => a.Status).HasMaxLength(DockAppointment.StatusMaxLength).IsUnicode(false).IsRequired();
        builder.Property(a => a.Plate).HasMaxLength(DockAppointment.PlateMaxLength);
        builder.Property(a => a.PlateKey).HasMaxLength(DockAppointment.PlateMaxLength);
        builder.Property(a => a.DriverName).HasMaxLength(DockAppointment.DriverNameMaxLength);
        builder.Property(a => a.DriverPhone).HasMaxLength(DockAppointment.DriverPhoneMaxLength);
        builder.Property(a => a.Reference).HasMaxLength(DockAppointment.ReferenceMaxLength);
        builder.Property(a => a.Note).HasMaxLength(DockAppointment.NoteMaxLength);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint(
                "CK_DockAppointments_Duration",
                $"[DurationMinutes] >= {DockAppointment.MinDurationMinutes} AND [DurationMinutes] <= {DockAppointment.MaxDurationMinutes}");
            t.HasCheckConstraint("CK_DockAppointments_Pallets", "[PalletCount] IS NULL OR [PalletCount] >= 0");
        });

        // Çakışma sorgusu rampa ve başlangıca, araç sırası durum ve varışa göre okur.
        builder.HasIndex(a => new { a.TenantId, a.DockId, a.StartsAt });
        builder.HasIndex(a => new { a.TenantId, a.Status, a.ArrivedAt });

        // Bir rampada aynı anda en çok bir araç: uygulama denetimine ek olarak veritabanı kısıtı.
        builder.HasIndex(a => new { a.TenantId, a.DockId }).IsUnique()
            .HasFilter($"[Status] = '{WarehouseModule.AppointmentStatuses.AtDock}'").HasDatabaseName("UX_DockAppointments_AtDock");

        // Tesis, rampa ve firma aynı tenant'ta olmalıdır; randevusu olan kayıt silinemez.
        builder.HasOne<Facility>().WithMany().HasForeignKey(a => new { a.TenantId, a.FacilityId })
            .HasPrincipalKey(f => new { f.TenantId, f.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Dock>().WithMany().HasForeignKey(a => new { a.TenantId, a.DockId })
            .HasPrincipalKey(d => new { d.TenantId, d.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Party>().WithMany().HasForeignKey(a => new { a.TenantId, a.PartyId })
            .HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}
