using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Webhooks;

namespace Modulix.Infrastructure.Persistence.Configurations;

internal sealed class WebhookEndpointConfiguration : IEntityTypeConfiguration<WebhookEndpoint>
{
    public void Configure(EntityTypeBuilder<WebhookEndpoint> builder)
    {
        // Giden webhook uç noktası (ADR-0064): tenant verisi; Row-Level Security ile korunur (migration: TenantIsolationSql). Sır şifrelidir.
        builder.ToTable("WebhookEndpoints", DatabaseSchemas.Core);
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.TenantId).IsRequired();
        builder.Property(e => e.Name).HasMaxLength(WebhookEndpoint.NameMaxLength).IsRequired();
        builder.Property(e => e.Url).HasMaxLength(WebhookEndpoint.UrlMaxLength).IsRequired();
        builder.Property(e => e.EventTypes).HasMaxLength(WebhookEndpoint.EventTypesMaxLength).IsRequired();
        builder.Property(e => e.ProtectedSecret).HasMaxLength(1000).IsRequired();
        builder.Property(e => e.PreviousProtectedSecret).HasMaxLength(1000);
        builder.Property(e => e.Version).IsConcurrencyToken();
        builder.Property(e => e.FieldSelection).HasMaxLength(WebhookEndpoint.FieldSelectionMaxLength);
        builder.Ignore(e => e.EventTypeList);
        builder.HasIndex(e => new { e.TenantId, e.CreatedAt });
    }
}

internal sealed class WebhookDeliveryConfiguration : IEntityTypeConfiguration<WebhookDelivery>
{
    public void Configure(EntityTypeBuilder<WebhookDelivery> builder)
    {
        // Webhook teslimi (ADR-0064): tenant verisi; Row-Level Security ile korunur. Uç nokta silinince teslimleri de silinir.
        builder.ToTable("WebhookDeliveries", DatabaseSchemas.Core);
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.TenantId).IsRequired();
        builder.Property(d => d.EventType).HasMaxLength(WebhookDelivery.EventTypeMaxLength).IsRequired();
        builder.Property(d => d.Body).IsRequired();
        builder.Property(d => d.Status).HasConversion<byte>();
        builder.Property(d => d.LastError).HasMaxLength(WebhookDelivery.ErrorMaxLength);
        builder.HasOne<WebhookEndpoint>().WithMany().HasForeignKey(d => d.EndpointId).OnDelete(DeleteBehavior.Cascade);

        // Aynı olay aynı uç noktaya bir kez; zamanı gelen teslim taraması; uç noktanın geçmişi.
        builder.HasIndex(d => new { d.TenantId, d.EndpointId, d.EventId }).IsUnique();
        builder.HasIndex(d => new { d.TenantId, d.Status, d.NextAttemptAt });
        builder.HasIndex(d => new { d.EndpointId, d.CreatedAt });
    }
}
