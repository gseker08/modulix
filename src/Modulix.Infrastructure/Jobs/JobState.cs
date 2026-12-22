using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Jobs;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Jobs;

/// <summary>
/// Bir işin firma için durumu (core.JobStates): duraklatma bayrağı ve son tur özeti (kalp atışı). (TenantId, JobKey) tekildir.
/// Tenant verisidir: Row-Level Security ile korunur, tenant dışa aktarımına ve silmesine girer.
/// </summary>
public sealed class JobState : ITenantEntity, ICompanyShared
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public string JobKey { get; set; } = string.Empty;

    public bool IsPaused { get; set; }

    public DateTimeOffset? PausedAt { get; set; }

    public DateTimeOffset? LastRunAt { get; set; }

    public JobRunStatus? LastStatus { get; set; }

    public int? LastProcessedCount { get; set; }

    public string? LastErrorCode { get; set; }

    public string? LastMessage { get; set; }

    public int? LastDurationMs { get; set; }
}

internal sealed class JobStateConfiguration : IEntityTypeConfiguration<JobState>
{
    public void Configure(EntityTypeBuilder<JobState> builder)
    {
        builder.ToTable("JobStates", DatabaseSchemas.Core);
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.TenantId).IsRequired();
        builder.Property(s => s.JobKey).HasMaxLength(JobRun.JobKeyMaxLength).IsRequired();
        builder.Property(s => s.LastStatus).HasConversion<string>().HasMaxLength(16);
        builder.Property(s => s.LastErrorCode).HasMaxLength(JobRun.ErrorCodeMaxLength);
        builder.Property(s => s.LastMessage).HasMaxLength(JobRun.MessageMaxLength);
        builder.Property(s => s.IsPaused).HasDefaultValue(false);

        builder.HasIndex(s => new { s.TenantId, s.JobKey }).IsUnique();
    }
}
