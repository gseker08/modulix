using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Modulix.Core.Contracts.Files;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Sanctions;
using Modulix.Core.Sanctions;
using Modulix.Core.Sanctions.Parsing;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Sanctions;

public enum SanctionsRefreshOutcome
{
    /// <summary>Yeni sürüm açıldı.</summary>
    Updated,

    /// <summary>İçerik mevcut sürümle aynı.</summary>
    Unchanged,

    /// <summary>İndirme ya da ayrıştırma başarısız; mevcut sürüm kaldı.</summary>
    Failed,

    /// <summary>Kaynağın adresi yapılandırılmamış; hiçbir şey yazılmadı.</summary>
    NotConfigured,
}

public sealed record SanctionsRefreshResult(SanctionsSource Source, SanctionsRefreshOutcome Outcome, string? ErrorCode = null);

/// <summary>
/// Resmi listeleri alır (ADR-0085): kaynak başına indir, ayrıştır, özet çıkar, sürüm aç, kayıtları güncelle. İndirme veritabanı işlemi dışındadır.
/// Boş, bozuk ya da mevcudun yarısından küçük liste reddedilir: eski sürüm kalır ve <c>LastErrorCode</c> yazılır. Adresler günlüğe ve veritabanına
/// yazılmaz. Adres: <c>Sanctions:Sources:&lt;kaynak&gt;:Url</c>; MASAK için <c>Sanctions:Sources:masak:Files:&lt;program&gt;</c>.
/// </summary>
public sealed class SanctionsListRefresh(
    ModulixDbContext db,
    ISanctionsListDownloader downloader,
    ITabularFileReader tabular,
    ITransactionLock transactionLock,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<SanctionsListRefresh> logger)
{
    public const string DownloadFailed = "download-failed";

    public const string SuspiciousShrink = "suspicious-shrink";

    public const string SaveFailed = "save-failed";

    public const string MasakFilesKey = "Sanctions:Sources:masak:Files";

    public async Task<IReadOnlyList<SanctionsRefreshResult>> RefreshAllAsync(CancellationToken cancellationToken)
    {
        List<SanctionsRefreshResult> results = [];
        foreach (string key in SanctionsSources.All)
        {
            results.Add(await RefreshAsync(SanctionsSources.Parse(key), cancellationToken));
        }

        return results;
    }

    /// <summary>Bir kaynağın hatası diğerlerini etkilemez; hata sonuç olarak döner.</summary>
    public async Task<SanctionsRefreshResult> RefreshAsync(SanctionsSource source, CancellationToken cancellationToken)
    {
        string key = SanctionsSources.Key(source);
        IReadOnlyList<(string Program, string Url)> files = Files(source);
        if (files.Count == 0)
        {
            return new SanctionsRefreshResult(source, SanctionsRefreshOutcome.NotConfigured);
        }

        List<(string Program, byte[] Content)> contents = [];
        try
        {
            foreach ((string program, string url) in files)
            {
                contents.Add((program, await downloader.DownloadAsync(url, cancellationToken)));
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // İleti adres içerebilir: yalnız hata türü yazılır.
            logger.LogWarning("Yaptırım listesi indirilemedi ({Source}): {Error}", key, exception.GetType().Name);
            return await FailAsync(source, DownloadFailed, cancellationToken);
        }

        SanctionsParseResult parsed = Parse(source, contents, cancellationToken);
        if (parsed.List is not { } list)
        {
            return await FailAsync(source, parsed.ErrorCode ?? SanctionsParseErrors.InvalidFormat, cancellationToken);
        }

        try
        {
            return await SaveAsync(source, list, Hash(contents), cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Yaptırım listesi yazılamadı ({Source}).", key);
            return await FailAsync(source, SaveFailed, cancellationToken);
        }
    }

    private IReadOnlyList<(string Program, string Url)> Files(SanctionsSource source)
    {
        if (source == SanctionsSource.Masak)
        {
            return
            [
                .. configuration.GetSection(MasakFilesKey).GetChildren()
                    .Where(c => !string.IsNullOrWhiteSpace(c.Value))
                    .OrderBy(c => c.Key, StringComparer.Ordinal)
                    .Select(c => (c.Key, c.Value!)),
            ];
        }

        string key = SanctionsSources.Key(source);
        string fallback = source switch
        {
            SanctionsSource.Ofac => SanctionsSources.OfacDefaultUrl,
            SanctionsSource.Eu => SanctionsSources.EuDefaultUrl,
            _ => SanctionsSources.UnDefaultUrl,
        };
        string? url = configuration[$"Sanctions:Sources:{key}:Url"];
        return [(key, string.IsNullOrWhiteSpace(url) ? fallback : url)];
    }

    private SanctionsParseResult Parse(SanctionsSource source, List<(string Program, byte[] Content)> contents, CancellationToken cancellationToken)
    {
        try
        {
            if (source == SanctionsSource.Masak)
            {
                Dictionary<string, ParsedSanctionsEntry> entries = new(StringComparer.Ordinal);
                foreach ((string program, byte[] content) in contents)
                {
                    SanctionsParseResult result = MasakListParser.Parse(tabular.ReadRows(content, "liste.xlsx"), program, cancellationToken);

                    // Bir dosya başarısızsa bütün sürüm reddedilir: eksik liste "listeden çıktı" sayılmamalı.
                    if (result.List is null)
                    {
                        return result;
                    }

                    foreach (ParsedSanctionsEntry entry in result.List.Entries)
                    {
                        entries.TryAdd(entry.ExternalKey, entry);
                    }
                }

                return SanctionsParseResult.Success(new ParsedSanctionsList(null, [.. entries.Values]));
            }

            using MemoryStream stream = new(contents[0].Content, writable: false);
            return source switch
            {
                SanctionsSource.Ofac => OfacListParser.Parse(stream, cancellationToken),
                SanctionsSource.Eu => EuListParser.Parse(stream, cancellationToken),
                _ => UnListParser.Parse(stream, cancellationToken),
            };
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Yaptırım listesi ayrıştırılamadı ({Source}).", SanctionsSources.Key(source));
            return SanctionsParseResult.Failure(SanctionsParseErrors.InvalidFormat);
        }
    }

    private static string Hash(List<(string Program, byte[] Content)> contents)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach ((string program, byte[] content) in contents)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(program));
            hash.AppendData(SHA256.HashData(content));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private async Task<SanctionsRefreshResult> SaveAsync(
        SanctionsSource source, ParsedSanctionsList list, string hash, CancellationToken cancellationToken)
    {
        string key = SanctionsSources.Key(source);
        db.ChangeTracker.Clear();
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await transactionLock.AcquireAsync($"core.sanctions-list:{key}", cancellationToken);

        SanctionsSourceState state = await StateAsync(key, cancellationToken);
        SanctionsListVersion? current = state.CurrentVersionId is { } currentId
            ? await db.Set<SanctionsListVersion>().AsNoTracking().SingleOrDefaultAsync(v => v.Id == currentId, cancellationToken)
            : null;
        DateTimeOffset now = time.GetUtcNow();
        state.LastAttemptAt = now;

        List<ParsedSanctionsEntry> parsed = [.. list.Entries.Where(e => e.ExternalKey.Length <= SanctionsListEntry.ExternalKeyMaxLength).DistinctBy(e => e.ExternalKey, StringComparer.OrdinalIgnoreCase)];
        SanctionsRefreshResult result;
        if (current?.ContentSha256 == hash)
        {
            (state.LastSuccessAt, state.LastErrorCode) = (now, null);
            result = new SanctionsRefreshResult(source, SanctionsRefreshOutcome.Unchanged);
        }
        else if (parsed.Count == 0 || (current is not null && parsed.Count * 2 < current.EntryCount))
        {
            state.LastErrorCode = parsed.Count == 0 ? SanctionsParseErrors.EmptyList : SuspiciousShrink;
            result = new SanctionsRefreshResult(source, SanctionsRefreshOutcome.Failed, state.LastErrorCode);
        }
        else
        {
            SanctionsListVersion version = new()
            {
                Id = Guid.CreateVersion7(),
                Source = key,
                ContentSha256 = hash,
                PublishedAt = list.PublishedAt,
                FetchedAt = now,
                EntryCount = parsed.Count,
            };
            db.Set<SanctionsListVersion>().Add(version);
            await UpsertAsync(key, parsed, version.Id, cancellationToken);
            (state.CurrentVersionId, state.LastSuccessAt, state.LastErrorCode) = (version.Id, now, null);
            result = new SanctionsRefreshResult(source, SanctionsRefreshOutcome.Updated);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return result;
    }

    private async Task UpsertAsync(string source, List<ParsedSanctionsEntry> parsed, Guid versionId, CancellationToken cancellationToken)
    {
        Dictionary<string, SanctionsListEntry> existing = await db.Set<SanctionsListEntry>()
            .Where(e => e.Source == source)
            .ToDictionaryAsync(e => e.ExternalKey, StringComparer.OrdinalIgnoreCase, cancellationToken);
        foreach (ParsedSanctionsEntry entry in parsed)
        {
            if (!existing.Remove(entry.ExternalKey, out SanctionsListEntry? row))
            {
                row = new SanctionsListEntry { Id = Guid.CreateVersion7(), Source = source, ExternalKey = entry.ExternalKey };
                db.Set<SanctionsListEntry>().Add(row);
            }

            string name = Truncate(entry.PrimaryName, SanctionsListEntry.NameMaxLength)!;
            string aliases = JsonSerializer.Serialize(entry.Aliases);
            string identifiers = JsonSerializer.Serialize(entry.Identifiers);
            string? program = Truncate(entry.Program, SanctionsListEntry.ProgramMaxLength);
            string fingerprint = SanctionsFingerprints.ForEntry(entry);
            if (row.Fingerprint != fingerprint || row.PrimaryName != name || row.AliasesJson != aliases
                || row.IdentifiersJson != identifiers || row.Program != program || row.RemovedVersionId is not null)
            {
                row.Kind = entry.Kind;
                row.PrimaryName = name;
                row.AliasesJson = aliases;
                row.IdentifiersJson = identifiers;
                row.Program = program;
                row.Fingerprint = fingerprint;
                row.ChangedVersionId = versionId;
                row.RemovedVersionId = null;
            }
        }

        foreach (SanctionsListEntry removed in existing.Values.Where(e => e.RemovedVersionId is null))
        {
            removed.RemovedVersionId = versionId;
        }
    }

    private async Task<SanctionsRefreshResult> FailAsync(SanctionsSource source, string errorCode, CancellationToken cancellationToken)
    {
        string key = SanctionsSources.Key(source);
        db.ChangeTracker.Clear();
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await transactionLock.AcquireAsync($"core.sanctions-list:{key}", cancellationToken);
        SanctionsSourceState state = await StateAsync(key, cancellationToken);
        (state.LastAttemptAt, state.LastErrorCode) = (time.GetUtcNow(), errorCode);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return new SanctionsRefreshResult(source, SanctionsRefreshOutcome.Failed, errorCode);
    }

    private async Task<SanctionsSourceState> StateAsync(string key, CancellationToken cancellationToken)
    {
        SanctionsSourceState? state = await db.Set<SanctionsSourceState>().SingleOrDefaultAsync(s => s.Source == key, cancellationToken);
        if (state is null)
        {
            state = new SanctionsSourceState { Source = key };
            db.Set<SanctionsSourceState>().Add(state);
        }

        return state;
    }

    private static string? Truncate(string? value, int length) => value is null || value.Length <= length ? value : value[..length];
}
