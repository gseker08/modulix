using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Persistence;
using Modulix.Modules.Warehouse.Contracts.Customs;

namespace Modulix.Modules.Warehouse.Customs;

/// <summary>
/// GTİP kataloğu (ADR-0032 K9). Tablolar modülün başvuru tablolarıdır (ADR-0046 bölüm 6): <c>platform</c> şemasındadır, RLS dışıdır ve tenant verisi
/// içermez. Okuma (<see cref="IGtipCatalog"/>, <see cref="IModuleReferenceData"/>) sorgu tarihinde yürürlükteki en yeni sürüme bakar; yönetim
/// (<see cref="IGtipCatalogAdmin"/>, <see cref="IPlatformReferenceStore"/>) platform yöneticisinindir ve her yazma platform denetim kaydına aynı işlemde yazılır.
/// </summary>
internal sealed class GtipCatalogService(IModuleReferenceData reads, IPlatformReferenceStore store, TimeProvider time) : IGtipCatalog, IGtipCatalogAdmin
{
    private const int InsertChunk = 2000;
    private const int MaxSearchLimit = 50;
    private const int MaxPageSize = 200;

    // ---- Okuma (modüller) ----

    public async Task<GtipCheck> CheckAsync(string code, DateOnly day, CancellationToken cancellationToken)
    {
        var (value, _) = GtipRules.Normalize(code);
        var version = await InForceAsync(day, cancellationToken);
        if (version is null)
        {
            return new GtipCheck(GtipCatalogStatus.NoCatalog, null, null);
        }

        if (value is null)
        {
            return new GtipCheck(GtipCatalogStatus.NotFound, null, version.Name);
        }

        var description = await reads.Query<GtipCatalogEntry>()
            .Where(e => e.VersionId == version.Id && e.Code == value)
            .Select(e => e.Description)
            .FirstOrDefaultAsync(cancellationToken);
        if (description is not null)
        {
            return new GtipCheck(GtipCatalogStatus.Found, description, version.Name);
        }

        var hasChildren = await reads.Query<GtipCatalogEntry>()
            .AnyAsync(e => e.VersionId == version.Id && e.Code.StartsWith(value), cancellationToken);
        return new GtipCheck(hasChildren ? GtipCatalogStatus.PrefixOnly : GtipCatalogStatus.NotFound, null, version.Name);
    }

    public async Task<IReadOnlyList<GtipSuggestion>> SearchAsync(string text, DateOnly day, int limit, CancellationToken cancellationToken)
    {
        var term = text?.Trim();
        if (string.IsNullOrEmpty(term))
        {
            return [];
        }

        var version = await InForceAsync(day, cancellationToken);
        if (version is null)
        {
            return [];
        }

        var entries = reads.Query<GtipCatalogEntry>().Where(e => e.VersionId == version.Id);
        return await Filter(entries, term)
            .OrderBy(e => e.Code)
            .Take(Math.Clamp(limit, 1, MaxSearchLimit))
            .Select(e => new GtipSuggestion(e.Code, e.Description, e.Unit))
            .ToListAsync(cancellationToken);
    }

    // ---- Yönetim (platform) ----

    public async Task<IReadOnlyList<GtipCatalogVersionView>> ListVersionsAsync(CancellationToken cancellationToken) =>
        await reads.Query<GtipCatalogVersion>()
            .OrderByDescending(v => v.EffectiveFrom)
            .Select(v => new GtipCatalogVersionView(v.Id, v.Name, v.EffectiveFrom, v.SourceFileName, v.EntryCount, v.CreatedAt))
            .ToListAsync(cancellationToken);

    public async Task<GtipCatalogVersionView> CreateVersionAsync(
        Guid actingUserId, GtipCatalogVersionInput input, IReadOnlyList<GtipCatalogEntryInput> entries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (GtipCatalogRules.ValidateEntries(entries) is { } entriesError)
        {
            throw new ArgumentException(entriesError, nameof(entries));
        }

        var version = new GtipCatalogVersion(input.Name, input.EffectiveFrom, input.SourceFileName, entries.Count, actingUserId, time.GetUtcNow());
        if (await reads.Query<GtipCatalogVersion>().AnyAsync(v => v.EffectiveFrom == input.EffectiveFrom, cancellationToken))
        {
            throw new GtipCatalogConflictException(
                GtipMessages.VersionExists(input.EffectiveFrom.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)));
        }

        await using var transaction = await store.BeginTransactionAsync(cancellationToken);
        store.Set<GtipCatalogVersion>().Add(version);
        await store.SaveChangesAsync(cancellationToken);

        // Satırlar parça parça yazılır: tek SaveChanges onbinlerce varlığı bellekte tutardı.
        await store.AddInChunksAsync(entries.Select(e => new GtipCatalogEntry(version.Id, e)), InsertChunk, cancellationToken);

        Audit(actingUserId, "gtip.version.created", new JsonObject
        {
            ["name"] = version.Name,
            ["effectiveFrom"] = version.EffectiveFrom.ToString("yyyy-MM-dd"),
            ["entryCount"] = version.EntryCount,
            ["sourceFileName"] = version.SourceFileName,
        });
        await store.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new GtipCatalogVersionView(version.Id, version.Name, version.EffectiveFrom, version.SourceFileName, version.EntryCount, version.CreatedAt);
    }

    public async Task DeleteVersionAsync(Guid actingUserId, Guid versionId, CancellationToken cancellationToken)
    {
        var version = await reads.Query<GtipCatalogVersion>().SingleOrDefaultAsync(v => v.Id == versionId, cancellationToken)
            ?? throw new GtipCatalogNotFoundException(GtipMessages.VersionNotFound);

        await using var transaction = await store.BeginTransactionAsync(cancellationToken);
        await store.Set<GtipCatalogEntry>().Where(e => e.VersionId == versionId).ExecuteDeleteAsync(cancellationToken);
        await store.Set<GtipCatalogVersion>().Where(v => v.Id == versionId).ExecuteDeleteAsync(cancellationToken);
        Audit(actingUserId, "gtip.version.deleted", new JsonObject
        {
            ["name"] = version.Name,
            ["effectiveFrom"] = version.EffectiveFrom.ToString("yyyy-MM-dd"),
            ["entryCount"] = version.EntryCount,
        });
        await store.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<GtipCatalogEntryPage> SearchEntriesAsync(
        Guid versionId, string? search, int page, int pageSize, CancellationToken cancellationToken, string? sort = null)
    {
        if (!await reads.Query<GtipCatalogVersion>().AnyAsync(v => v.Id == versionId, cancellationToken))
        {
            throw new GtipCatalogNotFoundException(GtipMessages.VersionNotFound);
        }

        var size = Math.Clamp(pageSize, 1, MaxPageSize);
        var number = Math.Clamp(page, 1, 100_000);
        var query = reads.Query<GtipCatalogEntry>().Where(e => e.VersionId == versionId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            query = Filter(query, search.Trim());
        }

        var total = await query.CountAsync(cancellationToken);
        // Anahtarlar GtipEntrySort.Keys'tedir; eşit satırlar koda göre sıralanır, birimi olmayanlar sonda kalır.
        var ordered = sort switch
        {
            "-code" => query.OrderByDescending(e => e.Code),
            "description" => query.OrderBy(e => e.Description).ThenBy(e => e.Code),
            "-description" => query.OrderByDescending(e => e.Description).ThenBy(e => e.Code),
            "unit" => query.OrderBy(e => e.Unit == null).ThenBy(e => e.Unit).ThenBy(e => e.Code),
            "-unit" => query.OrderBy(e => e.Unit == null).ThenByDescending(e => e.Unit).ThenBy(e => e.Code),
            _ => query.OrderBy(e => e.Code),
        };
        var items = await ordered
            .Skip((number - 1) * size).Take(size)
            .Select(e => new GtipCatalogEntryView(e.Code, e.Description, e.Unit))
            .ToListAsync(cancellationToken);
        return new GtipCatalogEntryPage(items, total, number, size);
    }

    // ---- Ortak ----

    /// <summary>Yalnızca rakam, nokta ve boşluktan oluşan arama kod ön eki, diğerleri tanım içinde aranır.</summary>
    private static IQueryable<GtipCatalogEntry> Filter(IQueryable<GtipCatalogEntry> entries, string term)
    {
        var digits = new string([.. term.Where(c => c is not ('.' or ' ' or ' '))]);
        return digits.Length > 0 && digits.All(char.IsAsciiDigit)
            ? entries.Where(e => e.Code.StartsWith(digits))
            : entries.Where(e => e.Description.Contains(term));
    }

    private async Task<VersionRef?> InForceAsync(DateOnly day, CancellationToken cancellationToken) =>
        await reads.Query<GtipCatalogVersion>()
            .Where(v => v.EffectiveFrom <= day)
            .OrderByDescending(v => v.EffectiveFrom)
            .Select(v => new VersionRef(v.Id, v.Name))
            .FirstOrDefaultAsync(cancellationToken);

    private void Audit(Guid actingUserId, string action, JsonObject details) => store.Audit(actingUserId, action, details.ToJsonString());

    private sealed record VersionRef(Guid Id, string Name);
}
