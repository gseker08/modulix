using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Sanctions;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Sanctions;

/// <summary>
/// Taramanın tenant verisi: bekleyen tarafları SQL farkıyla bulur, eşleşmeleri karar kurallarına göre yazar. Değişiklikleri yalnız bağlama ekler.
/// Karar kuralları: onaylanan ya da yanlış bulunan eşleşme, taranan ad/kimlik ve liste kaydının parmak izi aynıyken korunur; biri değişirse
/// yeniden bekleyene döner (karar geçmişi kalır). Bekleyen kayıt listeden çıktıysa "listeden çıktı", taraf artık eşleşmiyor ya da silindiyse
/// "geçersiz" olur. Yüklü olmayan kaynağın eşleşmelerine dokunulmaz.
/// </summary>
internal sealed class SanctionsScreeningStore(ModulixDbContext db, ITenantContextAccessor tenant, TimeProvider time) : ISanctionsScreeningStore
{
    // Büyük/küçük harf ve aksan farkı da değişiklik sayılır (varsayılan harmanlama "Işık" ile "IŞIK"ı eşit sayar).
    private const string BinaryCollation = "Latin1_General_BIN2";

    public async Task<IReadOnlyList<SanctionsSubject>> GetPendingAsync(string listStamp, int take, CancellationToken cancellationToken)
    {
        var rows = await (
                from party in db.Set<Party>().AsNoTracking()
                join state in db.Set<SanctionsScreeningState>().AsNoTracking() on party.Id equals state.PartyId into states
                from state in states.DefaultIfEmpty()
                where state == null
                    || state.ListStamp != listStamp
                    || EF.Functions.Collate(party.Name, BinaryCollation) != state.ScreenedName
                    || EF.Functions.Collate(party.TaxNumber ?? string.Empty, BinaryCollation) != (state.ScreenedTaxNumber ?? string.Empty)
                orderby state == null ? 0 : 1, party.Id
                select new { party.Id, party.Name, party.TaxNumber })
            .Take(take)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new SanctionsSubject(r.Id, r.Name, r.TaxNumber))];
    }

    public async Task<int> ApplyAsync(
        SanctionsSubject subject, IReadOnlyList<SanctionsCandidate> candidates, SanctionsIndexSnapshot snapshot, CancellationToken cancellationToken)
    {
        Guid tenantId = tenant.Current!.TenantId;
        DateTimeOffset now = time.GetUtcNow();
        string subjectFingerprint = SanctionsFingerprints.ForSubject(subject.Name, subject.TaxNumber);
        Dictionary<(string Source, string Key), SanctionsMatch> existing = (await db.Set<SanctionsMatch>()
                .Where(m => m.PartyId == subject.PartyId)
                .ToListAsync(cancellationToken))
            .ToDictionary(m => (m.Source, m.EntryKey));
        Dictionary<string, Guid> versions = snapshot.Versions.ToDictionary(v => SanctionsSources.Key(v.Source), v => v.VersionId);
        int flagged = 0;

        foreach (SanctionsCandidate candidate in candidates)
        {
            string source = SanctionsSources.Key(candidate.Source);
            if (!existing.Remove((source, candidate.Entry.ExternalKey), out SanctionsMatch? match))
            {
                match = new SanctionsMatch
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantId,
                    PartyId = subject.PartyId,
                    Source = source,
                    EntryKey = candidate.Entry.ExternalKey,
                    Status = SanctionsMatchState.Pending,
                    DetectedAt = now,
                    UpdatedAt = now,
                    Version = 1,
                };
                Fill(match, subject, subjectFingerprint, candidate, versions[source]);
                db.Set<SanctionsMatch>().Add(match);
                flagged++;
                continue;
            }

            bool sameBasis = match.SubjectFingerprint == subjectFingerprint && match.EntryFingerprint == candidate.EntryFingerprint;
            if (match.Status is SanctionsMatchState.Confirmed or SanctionsMatchState.FalsePositive && sameBasis)
            {
                continue;
            }

            bool reopened = match.Status != SanctionsMatchState.Pending;
            bool changed = reopened || !sameBasis || match.MatchKind != candidate.MatchKind || Math.Abs(match.Score - candidate.Score) > 1e-9;
            Fill(match, subject, subjectFingerprint, candidate, versions[source]);

            // Yalnız liste sürümünün ilerlemesi sürümü artırmaz: inceleyen her gün çakışma almasın.
            if (changed)
            {
                Touch(match, SanctionsMatchState.Pending, now);
                flagged += reopened ? 1 : 0;
            }
        }

        flagged += await ApplyUnmatchedAsync([.. existing.Values.Where(m => versions.ContainsKey(m.Source))], subjectFingerprint, now, cancellationToken);

        SanctionsScreeningState? state = await db.Set<SanctionsScreeningState>()
            .SingleOrDefaultAsync(s => s.PartyId == subject.PartyId, cancellationToken);
        if (state is null)
        {
            state = new SanctionsScreeningState { Id = Guid.CreateVersion7(), TenantId = tenantId, PartyId = subject.PartyId };
            db.Set<SanctionsScreeningState>().Add(state);
        }

        state.ScreenedName = subject.Name;
        state.ScreenedTaxNumber = subject.TaxNumber;
        state.ListStamp = snapshot.ListStamp;
        state.ScreenedAt = now;
        return flagged;
    }

    public async Task<int> CloseOrphanedAsync(int take, CancellationToken cancellationToken)
    {
        IQueryable<Guid> parties = db.Set<Party>().Select(p => p.Id);
        List<Guid> orphaned = await db.Set<SanctionsScreeningState>()
            .Where(s => !parties.Contains(s.PartyId))
            .Select(s => s.PartyId)
            .Union(db.Set<SanctionsMatch>()
                .Where(m => m.Status == SanctionsMatchState.Pending && !parties.Contains(m.PartyId))
                .Select(m => m.PartyId))
            .OrderBy(id => id)
            .Take(take)
            .ToListAsync(cancellationToken);
        if (orphaned.Count == 0)
        {
            return 0;
        }

        DateTimeOffset now = time.GetUtcNow();
        foreach (SanctionsMatch match in await db.Set<SanctionsMatch>()
            .Where(m => m.Status == SanctionsMatchState.Pending && orphaned.Contains(m.PartyId))
            .ToListAsync(cancellationToken))
        {
            Touch(match, SanctionsMatchState.Obsolete, now);
        }

        db.Set<SanctionsScreeningState>().RemoveRange(
            await db.Set<SanctionsScreeningState>().Where(s => orphaned.Contains(s.PartyId)).ToListAsync(cancellationToken));
        return orphaned.Count;
    }

    /// <summary>Bu taramada aday çıkmayan eski eşleşmeler.</summary>
    private async Task<int> ApplyUnmatchedAsync(
        List<SanctionsMatch> matches, string subjectFingerprint, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (matches.Count == 0)
        {
            return 0;
        }

        string[] keys = [.. matches.Select(m => m.EntryKey).Distinct()];
        Dictionary<(string Source, string Key), SanctionsListEntry> entries = (await db.Set<SanctionsListEntry>().AsNoTracking()
                .Where(e => keys.Contains(e.ExternalKey))
                .ToListAsync(cancellationToken))
            .ToDictionary(e => (e.Source, e.ExternalKey));
        int flagged = 0;
        foreach (SanctionsMatch match in matches)
        {
            bool listed = entries.TryGetValue((match.Source, match.EntryKey), out SanctionsListEntry? entry) && entry.RemovedVersionId is null;
            if (match.Status == SanctionsMatchState.Pending)
            {
                Touch(match, listed ? SanctionsMatchState.Obsolete : SanctionsMatchState.Delisted, now);
            }
            else if (match.Status is SanctionsMatchState.Confirmed or SanctionsMatchState.FalsePositive
                && listed && (match.SubjectFingerprint != subjectFingerprint || match.EntryFingerprint != entry!.Fingerprint))
            {
                Touch(match, SanctionsMatchState.Pending, now);
                flagged++;
            }
        }

        return flagged;
    }

    private static void Fill(SanctionsMatch match, SanctionsSubject subject, string subjectFingerprint, SanctionsCandidate candidate, Guid versionId)
    {
        ParsedSanctionsEntry entry = candidate.Entry;
        match.EntryName = entry.PrimaryName;
        match.MatchKind = candidate.MatchKind;
        match.Score = candidate.Score;
        match.SubjectName = subject.Name;
        match.SubjectTaxNumber = subject.TaxNumber;
        match.SubjectFingerprint = subjectFingerprint;
        match.EntryFingerprint = candidate.EntryFingerprint;
        match.ListVersionId = versionId;
        match.EntrySnapshotJson = JsonSerializer.Serialize(new SanctionsEntrySnapshot(
            entry.Kind.ToString().ToLowerInvariant(),
            entry.PrimaryName,
            entry.Aliases,
            [.. entry.Identifiers.Select(i => new SanctionsIdentifierSnapshot(char.ToLowerInvariant(i.Type.ToString()[0]) + i.Type.ToString()[1..], i.Value))],
            entry.Program));
    }

    private static void Touch(SanctionsMatch match, SanctionsMatchState status, DateTimeOffset now)
    {
        match.Status = status;
        match.UpdatedAt = now;
        match.Version++;
    }
}
