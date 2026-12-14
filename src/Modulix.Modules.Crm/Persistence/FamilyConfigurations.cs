using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Persistence;

internal sealed class ProductFamilyPropertyConfiguration : IEntityTypeConfiguration<ProductFamilyProperty>
{
    public void Configure(EntityTypeBuilder<ProductFamilyProperty> builder)
    {
        CrmTables.ConfigureCommon(builder, "ProductFamilyProperties");
        builder.Property(p => p.Key).HasMaxLength(FamilyPropertyRules.KeyMaxLength).IsRequired();
        builder.Property(p => p.Name).HasMaxLength(FamilyPropertyRules.NameMaxLength).IsRequired();
        builder.Property(p => p.DataType).HasMaxLength(FamilyPropertyRules.DataTypeMaxLength).IsRequired();
        builder.Property(p => p.DefaultValue).HasMaxLength(FamilyPropertyRules.DefaultValueMaxLength);
        builder.Property(p => p.MinValue).HasPrecision(18, FamilyPropertyRules.DecimalScale);
        builder.Property(p => p.MaxValue).HasPrecision(18, FamilyPropertyRules.DecimalScale);
        builder.HasIndex(p => new { p.TenantId, p.FamilyId, p.Key }).IsUnique().HasDatabaseName("UX_ProductFamilyProperties_Key");
        builder.ToTable(t => t.HasCheckConstraint("CK_ProductFamilyProperties_DataType",
            "[DataType] IN ('Choice','Text','Integer','Decimal','YesNo')"));
        builder.HasOne(p => p.Family).WithMany().HasForeignKey(p => new { p.TenantId, p.FamilyId })
            .HasPrincipalKey(c => new { c.TenantId, c.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ProductFamilyPropertyOptionConfiguration : IEntityTypeConfiguration<ProductFamilyPropertyOption>
{
    public void Configure(EntityTypeBuilder<ProductFamilyPropertyOption> builder)
    {
        CrmTables.ConfigureCommon(builder, "ProductFamilyPropertyOptions");
        builder.Property(o => o.Key).HasMaxLength(FamilyPropertyRules.KeyMaxLength).IsRequired();
        builder.Property(o => o.Label).HasMaxLength(FamilyPropertyRules.OptionLabelMaxLength).IsRequired();
        builder.HasIndex(o => new { o.TenantId, o.PropertyId, o.Key }).IsUnique().HasDatabaseName("UX_ProductFamilyPropertyOptions_Key");
        builder.HasOne(o => o.Property).WithMany().HasForeignKey(o => new { o.TenantId, o.PropertyId })
            .HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ProductFamilyPropertyOverrideConfiguration : IEntityTypeConfiguration<ProductFamilyPropertyOverride>
{
    public void Configure(EntityTypeBuilder<ProductFamilyPropertyOverride> builder)
    {
        CrmTables.ConfigureCommon(builder, "ProductFamilyPropertyOverrides");
        builder.Property(o => o.DefaultValue).HasMaxLength(FamilyPropertyRules.DefaultValueMaxLength);
        builder.HasIndex(o => new { o.TenantId, o.FamilyId, o.PropertyId }).IsUnique().HasDatabaseName("UX_ProductFamilyPropertyOverrides_Pair");
        builder.HasIndex(o => new { o.TenantId, o.PropertyId });
        builder.HasOne(o => o.Family).WithMany().HasForeignKey(o => new { o.TenantId, o.FamilyId })
            .HasPrincipalKey(c => new { c.TenantId, c.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(o => o.Property).WithMany().HasForeignKey(o => new { o.TenantId, o.PropertyId })
            .HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}
