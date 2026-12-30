using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Sanctions;

namespace Modulix.Core.Sanctions;

/// <summary>
/// <c>core.sanctions-screening</c> işi (ADR-0085): hiç taranmamış, adı ya da vergi nosu değişmiş ya da liste damgası eski tarafları tarar ve
/// silinmiş tarafların bekleyen eşleşmelerini kapatır. Liste yüklü değilse hiçbir şey yazmaz. Ayar: <c>Jobs:core.sanctions-screening:BatchSize</c>
/// (varsayılan 200). Değişiklikleri zamanlayıcı kaydeder.
/// </summary>
public sealed class SanctionsScreeningJob(ISanctionsIndexProvider index, ISanctionsScreeningStore store) : IModuleJob
{
    public const string JobKey = "core.sanctions-screening";

    /// <summary>İşin sistem kimliği (izin taşımaz).</summary>
    public const string Identity = "core.sanctions-screening";

    private const int DefaultBatchSize = 200;

    public async Task<ModuleJobResult> RunAsync(ModuleJobContext context, CancellationToken cancellationToken)
    {
        SanctionsIndexSnapshot? snapshot = await index.GetAsync(cancellationToken);
        if (snapshot is null)
        {
            return ModuleJobResult.Nothing;
        }

        int take = context.PositiveInt("BatchSize", DefaultBatchSize);
        int closed = await store.CloseOrphanedAsync(take, cancellationToken);
        IReadOnlyList<SanctionsSubject> subjects = await store.GetPendingAsync(snapshot.ListStamp, take, cancellationToken);
        int flagged = 0;
        foreach (SanctionsSubject subject in subjects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<SanctionsCandidate> candidates = snapshot.Matcher.Match(new SanctionsScreeningQuery(subject.Name, TaxNumber: subject.TaxNumber));
            flagged += await store.ApplyAsync(subject, candidates, snapshot, cancellationToken);
        }

        int processed = subjects.Count + closed;
        if (processed == 0)
        {
            return ModuleJobResult.Nothing;
        }

        return new ModuleJobResult(flagged > 0 ? $"{flagged} olası yaptırım eşleşmesi incelemeye düştü." : null, flagged)
        {
            ProcessedCount = processed,
            HasMoreWork = subjects.Count == take || closed == take,
        };
    }
}
