using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Sanctions;
using Modulix.Core.Sanctions;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Sanctions;

/// <summary>
/// Eşleme dizininin sunucu düzeyinde önbelleği: liste damgası değişmedikçe yeniden kurulmaz. Yalnız tenant'sız platform tabloları okunur
/// (ayrı kapsamda), bu yüzden bütün tenant'lar aynı dizini paylaşır.
/// </summary>
internal sealed class SanctionsIndexCache(IServiceScopeFactory scopes) : ISanctionsIndexProvider, IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);

    private SanctionsIndexSnapshot? cached;

    public async Task<SanctionsIndexSnapshot?> GetAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var current = await (
                from state in db.Set<SanctionsSourceState>().AsNoTracking()
                join version in db.Set<SanctionsListVersion>().AsNoTracking() on state.CurrentVersionId equals version.Id
                select new { version.Source, version.Id, version.FetchedAt })
            .ToListAsync(cancellationToken);
        if (current.Count == 0)
        {
            return null;
        }

        List<SanctionsListVersionRef> versions =
        [
            .. current.OrderBy(v => v.Source, StringComparer.Ordinal)
                .Select(v => new SanctionsListVersionRef(SanctionsSources.Parse(v.Source), v.Id, v.FetchedAt)),
        ];
        string stamp = $"v{SanctionsMatcher.AlgorithmVersion}:{string.Join(',', versions.Select(v => v.VersionId.ToString("N")))}";

        await gate.WaitAsync(cancellationToken);
        try
        {
            if (cached?.ListStamp == stamp)
            {
                return cached;
            }

            string[] sources = [.. current.Select(v => v.Source)];
            List<SanctionsListEntry> rows = await db.Set<SanctionsListEntry>().AsNoTracking()
                .Where(e => sources.Contains(e.Source) && e.RemovedVersionId == null)
                .OrderBy(e => e.Source).ThenBy(e => e.ExternalKey)
                .ToListAsync(cancellationToken);
            cached = new SanctionsIndexSnapshot(new SanctionsMatcher(rows.Select(ToIndexEntry)), stamp, versions);
            return cached;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose() => gate.Dispose();

    private static SanctionsIndexEntry ToIndexEntry(SanctionsListEntry row) => new(
        SanctionsSources.Parse(row.Source),
        new ParsedSanctionsEntry(
            row.ExternalKey,
            row.Kind,
            row.PrimaryName,
            JsonSerializer.Deserialize<List<string>>(row.AliasesJson) ?? [],
            JsonSerializer.Deserialize<List<SanctionsIdentifier>>(row.IdentifiersJson) ?? [],
            row.Program));
}
