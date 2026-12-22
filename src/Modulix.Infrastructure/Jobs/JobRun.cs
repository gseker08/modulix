using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Jobs;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Jobs;

/// <summary>
/// Bir zamanlı iş turunun geçmiş satırı (core.JobRuns). Tenant verisidir: Row-Level Security ile korunur, tenant dışa aktarımına ve
/// silmesine girer. Yalnızca hatalı, iş yapan, durum değiştiren ve elle çalıştırılan turlar yazılır; boş başarılı turlar
/// <see cref="JobState"/> satırına işlenir. Hata metni sabit koddur ve güvenli kısa metindir; exception metni saklanmaz.
/// </summary>
public sealed class JobRun : ITenantEntity, ICompanyShared
{
    public const int JobKeyMaxLength = 100;
    public const int ErrorCodeMaxLength = 64;
    public const int MessageMaxLength = 300;

    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public string JobKey { get; set; } = string.Empty;

    public DateTimeOffset StartedAt { get; set; }

    public int DurationMs { get; set; }

    public JobRunStatus Status { get; set; }

    public ModuleJobTrigger Trigger { get; set; }

    public int? ProcessedCount { get; set; }

    public string? ErrorCode { get; set; }

    public string? Message { get; set; }
}

internal sealed class JobRunConfiguration : IEntityTypeConfiguration<JobRun>
{
    public void Configure(EntityTypeBuilder<JobRun> builder)
    {
        // İş çalışma geçmişi: tenant verisi; Row-Level Security ile korunur (migration: TenantIsolationSql).
        builder.ToTable("JobRuns", DatabaseSchemas.Core);
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.TenantId).IsRequired();
        builder.Property(r => r.JobKey).HasMaxLength(JobRun.JobKeyMaxLength).IsRequired();
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.Trigger).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.ErrorCode).HasMaxLength(JobRun.ErrorCodeMaxLength);
        builder.Property(r => r.Message).HasMaxLength(JobRun.MessageMaxLength);

        builder.HasIndex(r => new { r.TenantId, r.StartedAt }).IsDescending(false, true);
        builder.HasIndex(r => new { r.TenantId, r.JobKey, r.StartedAt }).IsDescending(false, false, true);
        builder.HasIndex(r => r.StartedAt);
    }
}
