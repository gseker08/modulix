using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Infrastructure.Sanctions;

namespace Modulix.Infrastructure.Persistence.Configurations;

// Yaptırım taraması (ADR-0085). Liste tabloları platform şemasındadır (herkese açık veri, RLS dışı);
// tarama, eşleşme ve karar tabloları tenant verisidir ve Row-Level Security ile korunur (migration: TenantIsolationSql).

internal sealed class SanctionsSourceStateConfiguration : IEntityTypeConfiguration<SanctionsSourceState>
{
    public void Configure(EntityTypeBuilder<SanctionsSourceState> builder)
    {
        builder.ToTable("SanctionsSources", DatabaseSchemas.Platform);
        builder.HasKey(s => s.Source);
        builder.Property(s => s.Source).HasMaxLength(SanctionsSourceState.SourceMaxLength);
        builder.Property(s => s.LastErrorCode).HasMaxLength(SanctionsSourceState.ErrorCodeMaxLength);
    }
}

internal sealed class SanctionsListVersionConfiguration : IEntityTypeConfiguration<SanctionsListVersion>
{
    public void Configure(EntityTypeBuilder<SanctionsListVersion> builder)
    {
        builder.ToTable("SanctionsListVersions", DatabaseSchemas.Platform);
        builder.HasKey(v => v.Id);
        builder.Property(v => v.Id).ValueGeneratedNever();
        builder.Property(v => v.Source).HasMaxLength(SanctionsSourceState.SourceMaxLength).IsRequired();
        builder.Property(v => v.ContentSha256).HasMaxLength(SanctionsMatch.FingerprintLength).IsRequired();
        builder.HasIndex(v => new { v.Source, v.FetchedAt });
    }
}

internal sealed class SanctionsListEntryConfiguration : IEntityTypeConfiguration<SanctionsListEntry>
{
    public void Configure(EntityTypeBuilder<SanctionsListEntry> builder)
    {
        builder.ToTable("SanctionsListEntries", DatabaseSchemas.Platform);
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Source).HasMaxLength(SanctionsSourceState.SourceMaxLength).IsRequired();
        builder.Property(e => e.ExternalKey).HasMaxLength(SanctionsListEntry.ExternalKeyMaxLength).IsRequired();
        builder.Property(e => e.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(e => e.PrimaryName).HasMaxLength(SanctionsListEntry.NameMaxLength).IsRequired();
        builder.Property(e => e.AliasesJson).IsRequired();
        builder.Property(e => e.IdentifiersJson).IsRequired();
        builder.Property(e => e.Program).HasMaxLength(SanctionsListEntry.ProgramMaxLength);
        builder.Property(e => e.Fingerprint).HasMaxLength(SanctionsMatch.FingerprintLength).IsRequired();
        builder.HasIndex(e => new { e.Source, e.ExternalKey }).IsUnique();
    }
}

internal sealed class SanctionsScreeningStateConfiguration : IEntityTypeConfiguration<SanctionsScreeningState>
{
    public void Configure(EntityTypeBuilder<SanctionsScreeningState> builder)
    {
        builder.ToTable("SanctionsScreeningStates", DatabaseSchemas.Core);
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.TenantId).IsRequired();
        builder.Property(s => s.ScreenedName).HasMaxLength(Party.NameMaxLength).IsRequired();
        builder.Property(s => s.ScreenedTaxNumber).HasMaxLength(Party.TaxNumberMaxLength);
        builder.Property(s => s.ListStamp).HasMaxLength(SanctionsScreeningState.ListStampMaxLength).IsRequired();
        builder.HasIndex(s => new { s.TenantId, s.PartyId }).IsUnique();
    }
}

internal sealed class SanctionsMatchConfiguration : IEntityTypeConfiguration<SanctionsMatch>
{
    public void Configure(EntityTypeBuilder<SanctionsMatch> builder)
    {
        builder.ToTable("SanctionsMatches", DatabaseSchemas.Core);
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.TenantId).IsRequired();
        builder.HasAlternateKey(m => new { m.TenantId, m.Id });
        builder.Property(m => m.Source).HasMaxLength(SanctionsSourceState.SourceMaxLength).IsRequired();
        builder.Property(m => m.EntryKey).HasMaxLength(SanctionsListEntry.ExternalKeyMaxLength).IsRequired();
        builder.Property(m => m.EntryName).HasMaxLength(SanctionsListEntry.NameMaxLength).IsRequired();
        builder.Property(m => m.MatchKind).HasConversion<string>().HasMaxLength(16);
        builder.Property(m => m.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(m => m.SubjectName).HasMaxLength(Party.NameMaxLength).IsRequired();
        builder.Property(m => m.SubjectTaxNumber).HasMaxLength(Party.TaxNumberMaxLength);
        builder.Property(m => m.SubjectFingerprint).HasMaxLength(SanctionsMatch.FingerprintLength).IsRequired();
        builder.Property(m => m.EntrySnapshotJson).IsRequired();
        builder.Property(m => m.EntryFingerprint).HasMaxLength(SanctionsMatch.FingerprintLength).IsRequired();
        builder.Property(m => m.Version).IsConcurrencyToken();
        builder.HasIndex(m => new { m.TenantId, m.PartyId, m.Source, m.EntryKey }).IsUnique();
        builder.HasIndex(m => new { m.TenantId, m.Status, m.DetectedAt });
    }
}

internal sealed class SanctionsDecisionConfiguration : IEntityTypeConfiguration<SanctionsDecision>
{
    public void Configure(EntityTypeBuilder<SanctionsDecision> builder)
    {
        builder.ToTable("SanctionsDecisions", DatabaseSchemas.Core);
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.TenantId).IsRequired();
        builder.Property(d => d.Decision).HasConversion<string>().HasMaxLength(16);
        builder.Property(d => d.Reason).HasMaxLength(SanctionsDecision.ReasonMaxLength).IsRequired();
        builder.Property(d => d.EntrySnapshotJson).IsRequired();
        builder.HasOne<SanctionsMatch>()
            .WithMany()
            .HasForeignKey(d => new { d.TenantId, d.MatchId })
            .HasPrincipalKey(m => new { m.TenantId, m.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(d => new { d.TenantId, d.MatchId, d.DecidedAt });
    }
}
