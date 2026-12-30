using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Sanctions;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Records;
using Modulix.Core.Sanctions;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Platform;

namespace Modulix.Infrastructure.Sanctions;

/// <summary>Yaptırım uçlarının hatası: HTTP durumu, çevrilen ileti ve istemcinin ayırt edeceği kısa kod.</summary>
public sealed class SanctionsProblemException(int status, ServerMessage message, string code) : Exception(message.Text)
{
    public int Status { get; } = status;

    public ServerMessage Localized { get; } = message;

    public string Code { get; } = code;
}

public sealed record SanctionsSourceStatus(
    string Source,
    bool Enabled,
    Guid? VersionId,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? FetchedAt,
    int EntryCount,
    DateTimeOffset? LastAttemptAt,
    DateTimeOffset? LastSuccessAt,
    string? LastErrorCode);

public sealed record SanctionsMatchView(SanctionsMatch Match, string PartyName, PartyKind? PartyKind);

public sealed record SanctionsDecisionView(SanctionsDecision Decision, string DecidedByName);

public sealed record SanctionsMatchDetailView(
    SanctionsMatchView Match,
    string? SubjectTaxNumber,
    SanctionsEntrySnapshot Entry,
    DateTimeOffset ListFetchedAt,
    IReadOnlyList<SanctionsDecisionView> Decisions);

/// <summary>
/// Eşleşme incelemesi ve elle tarama (ADR-0085). Görünürlük: çağıranın <c>core.party</c> okuma izni yoksa ya da taraf kayıt kapsamı/gizli
/// kümesi dışındaysa eşleşme listede, sayımda ve ayrıntıda dönmez, karar ucu "bulunamadı" verir. İzinler uç noktada denetlenir.
/// </summary>
public sealed class SanctionsReviewService(
    ModulixDbContext db,
    ITenantContextAccessor tenantAccessor,
    ITenantScopeFactory tenantScopes,
    ISanctionsIndexProvider index,
    ISanctionsScreeningStore store,
    IPermissionService permissions,
    IFieldAccessService fieldAccess,
    IEnumerable<ISharedRecordVisibility> visibilities,
    IAuditWriter audit,
    IConfiguration configuration,
    TimeProvider time) : ISanctionsScreening
{
    public const string MatchAuditKey = "core.sanctions-match";

    public const string ScreeningAuditKey = "core.sanctions-screening";

    private const int MaxPageSize = 100;

    public async Task<IReadOnlyList<SanctionsSourceStatus>> ListStatusAsync(CancellationToken cancellationToken)
    {
        Dictionary<string, SanctionsSourceState> states = await db.Set<SanctionsSourceState>().AsNoTracking()
            .ToDictionaryAsync(s => s.Source, cancellationToken);
        Guid[] ids = [.. states.Values.Where(s => s.CurrentVersionId is not null).Select(s => s.CurrentVersionId!.Value)];
        Dictionary<Guid, SanctionsListVersion> versions = await db.Set<SanctionsListVersion>().AsNoTracking()
            .Where(v => ids.Contains(v.Id))
            .ToDictionaryAsync(v => v.Id, cancellationToken);
        bool enabled = configuration.GetValue("Sanctions:Enabled", false);
        bool masakConfigured = configuration.GetSection(SanctionsListRefresh.MasakFilesKey).GetChildren().Any();

        return
        [
            .. SanctionsSources.All.Select(source =>
            {
                SanctionsSourceState? state = states.GetValueOrDefault(source);
                SanctionsListVersion? version = state?.CurrentVersionId is { } id ? versions.GetValueOrDefault(id) : null;
                return new SanctionsSourceStatus(
                    source,
                    enabled && (source != SanctionsSources.Masak || masakConfigured),
                    version?.Id,
                    version?.PublishedAt,
                    version?.FetchedAt,
                    version?.EntryCount ?? 0,
                    state?.LastAttemptAt,
                    state?.LastSuccessAt,
                    state?.LastErrorCode);
            }),
        ];
    }

    public async Task<(IReadOnlyList<SanctionsMatchView> Items, int Page, int PageSize, int TotalCount)> ListMatchesAsync(
        IReadOnlyList<SanctionsMatchState>? states, string? source, Guid? partyId, string? search, int? page, int? pageSize,
        CancellationToken cancellationToken)
    {
        int number = Math.Max(page ?? 1, 1);
        int size = Math.Clamp(pageSize ?? 25, 1, MaxPageSize);
        IQueryable<SanctionsMatch> query = db.Set<SanctionsMatch>().AsNoTracking();
        if (states is not null)
        {
            query = query.Where(m => states.Contains(m.Status));
        }

        if (!string.IsNullOrEmpty(source))
        {
            query = query.Where(m => m.Source == source);
        }

        if (partyId is { } party)
        {
            query = query.Where(m => m.PartyId == party);
        }

        if (search?.Trim() is { Length: > 0 } term)
        {
            IQueryable<Party> parties = db.Set<Party>().Where(p => p.Name.Contains(term));
            query = query.Where(m => m.EntryName.Contains(term) || m.SubjectName.Contains(term) || parties.Any(p => p.Id == m.PartyId));
        }

        if (await VisibleAsync(query, cancellationToken) is not { } visible)
        {
            return ([], number, size, 0);
        }

        int total = await visible.CountAsync(cancellationToken);
        List<SanctionsMatch> matches = await visible
            .OrderByDescending(m => m.DetectedAt).ThenByDescending(m => m.Score).ThenBy(m => m.Id)
            .Skip((number - 1) * size)
            .Take(size)
            .ToListAsync(cancellationToken);
        Dictionary<Guid, PartyLabel> labels = await PartiesAsync([.. matches.Select(m => m.PartyId).Distinct()], cancellationToken);
        return ([.. matches.Select(m => View(m, labels))], number, size, total);
    }

    public async Task<SanctionsMatchDetailView> GetMatchAsync(Guid id, CancellationToken cancellationToken)
    {
        SanctionsMatch match = await FindVisibleAsync(id, cancellationToken);
        Dictionary<Guid, PartyLabel> labels = await PartiesAsync([match.PartyId], cancellationToken);
        List<SanctionsDecision> decisions = await db.Set<SanctionsDecision>().AsNoTracking()
            .Where(d => d.MatchId == id)
            .OrderByDescending(d => d.DecidedAt)
            .ToListAsync(cancellationToken);
        Guid[] userIds = [.. decisions.Select(d => d.DecidedByUserId).Distinct()];
        Dictionary<Guid, string> users = await db.Users.AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        DateTimeOffset fetchedAt = await db.Set<SanctionsListVersion>().AsNoTracking()
            .Where(v => v.Id == match.ListVersionId)
            .Select(v => v.FetchedAt)
            .SingleOrDefaultAsync(cancellationToken);
        IReadOnlySet<string> hidden = await fieldAccess.GetHiddenFieldsAsync(RequireTenant(), SharedEntities.Party, cancellationToken);

        return new SanctionsMatchDetailView(
            View(match, labels),
            hidden.Contains("taxNumber") ? null : match.SubjectTaxNumber,
            JsonSerializer.Deserialize<SanctionsEntrySnapshot>(match.EntrySnapshotJson)!,
            fetchedAt,
            [.. decisions.Select(d => new SanctionsDecisionView(d, users.GetValueOrDefault(d.DecidedByUserId, string.Empty)))]);
    }

    public async Task<SanctionsMatchDetailView> DecideAsync(
        Guid id, SanctionsMatchState decision, string? reason, long version, CancellationToken cancellationToken)
    {
        SanctionsMatch match = await FindVisibleAsync(id, cancellationToken);
        reason = reason?.Trim();
        if (decision is not (SanctionsMatchState.Pending or SanctionsMatchState.Confirmed or SanctionsMatchState.FalsePositive))
        {
            throw Invalid("decision", ServerMessages.Sanctions.InvalidDecision);
        }

        if (string.IsNullOrEmpty(reason))
        {
            throw Invalid("reason", ServerMessages.Sanctions.ReasonRequired);
        }

        if (reason.Length > SanctionsDecision.ReasonMaxLength)
        {
            throw Invalid("reason", ServerMessages.Sanctions.ReasonTooLong(SanctionsDecision.ReasonMaxLength));
        }

        if (match.Version != version)
        {
            throw new SanctionsProblemException(409, ServerMessages.Sanctions.VersionConflict, "version-conflict");
        }

        if (match.Status is SanctionsMatchState.Delisted or SanctionsMatchState.Obsolete)
        {
            throw new SanctionsProblemException(409, ServerMessages.Sanctions.MatchClosed, "match-closed");
        }

        TenantContext current = RequireTenant();
        DateTimeOffset now = time.GetUtcNow();
        SanctionsMatchState previous = match.Status;
        match.Status = decision;
        match.UpdatedAt = now;
        match.Version++;
        db.Set<SanctionsDecision>().Add(new SanctionsDecision
        {
            Id = Guid.CreateVersion7(),
            TenantId = current.TenantId,
            MatchId = match.Id,
            Decision = decision,
            Reason = reason,
            DecidedByUserId = current.UserId,
            DecidedAt = now,
            ListVersionId = match.ListVersionId,
            EntrySnapshotJson = match.EntrySnapshotJson,
        });

        // Denetim değerine taraf adı konmaz: denetim okuru tarafı göremiyor olabilir.
        audit.Add(Entry(current, MatchAuditKey, match.Id, AuditAction.Updated, new JsonObject
        {
            ["status"] = new JsonObject { ["old"] = previous.ToString(), ["new"] = decision.ToString() },
            ["reason"] = new JsonObject { ["new"] = reason },
            ["source"] = new JsonObject { ["new"] = match.Source },
            ["entryKey"] = new JsonObject { ["new"] = match.EntryKey },
            ["listVersionId"] = new JsonObject { ["new"] = match.ListVersionId },
        }));

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new SanctionsProblemException(409, ServerMessages.Sanctions.VersionConflict, "version-conflict");
        }

        return await GetMatchAsync(id, cancellationToken);
    }

    /// <summary>Tarafı hemen tarar ve inceleme kuyruğunu günceller. Görünmeyen ya da olmayan taraf "bulunamadı"dır.</summary>
    public async Task<SanctionsScreeningResult> ScreenPartyAsync(Guid partyId, CancellationToken cancellationToken)
    {
        TenantContext current = RequireTenant();
        var party = await db.Set<Party>().AsNoTracking()
            .Where(p => p.Id == partyId)
            .Select(p => new { p.Name, p.TaxNumber })
            .SingleOrDefaultAsync(cancellationToken);
        if (party is null || !await IsPartyVisibleAsync(partyId, cancellationToken))
        {
            throw new SanctionsProblemException(404, ServerMessages.Sanctions.PartyNotFound, "party-not-found");
        }

        SanctionsIndexSnapshot? snapshot = await index.GetAsync(cancellationToken);
        SanctionsScreeningResult result = Unavailable();
        if (snapshot is not null)
        {
            IReadOnlyList<SanctionsCandidate> candidates = snapshot.Matcher.Match(new SanctionsScreeningQuery(party.Name, TaxNumber: party.TaxNumber));
            await store.ApplyAsync(new SanctionsSubject(partyId, party.Name, party.TaxNumber), candidates, snapshot, cancellationToken);
            result = Result(candidates, snapshot);
        }

        audit.Add(Entry(current, ScreeningAuditKey, partyId, AuditAction.Updated, ScreeningChanges(result, null)));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Tarama işi aynı tarafı aynı anda yazdı (sürüm ya da tekillik çakışması).
            throw new SanctionsProblemException(409, ServerMessages.Sanctions.Concurrent, "concurrent");
        }

        return result;
    }

    public async Task<SanctionsScreeningResult> ScreenAsync(SanctionsScreeningQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        TenantContext current = RequireTenant();
        Validate(query);
        SanctionsIndexSnapshot? snapshot = await index.GetAsync(cancellationToken);
        SanctionsScreeningResult result = snapshot is null ? Unavailable() : Result(snapshot.Matcher.Match(query), snapshot);

        // Denetim ayrı kapsamda yazılır: çağıran modülün bekleyen değişiklikleri bu sözleşmeyle kaydedilmemeli.
        await using AsyncServiceScope scope = tenantScopes.Create(current);
        scope.ServiceProvider.GetRequiredService<IAuditWriter>()
            .Add(Entry(current, ScreeningAuditKey, Guid.CreateVersion7(), AuditAction.Created, ScreeningChanges(result, query.Name.Trim())));
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken);
        return result;
    }

    private static void Validate(SanctionsScreeningQuery query)
    {
        if (string.IsNullOrWhiteSpace(query.Name))
        {
            throw Invalid("name", ServerMessages.Sanctions.NameRequired);
        }

        if (query.Name.Length > SanctionsScreeningQuery.MaxNameLength)
        {
            throw Invalid("name", ServerMessages.Sanctions.NameTooLong(SanctionsScreeningQuery.MaxNameLength));
        }

        if (query.TaxNumber?.Length > SanctionsScreeningQuery.MaxIdentifierLength)
        {
            throw Invalid("taxNumber", ServerMessages.Sanctions.IdentifierTooLong(SanctionsScreeningQuery.MaxIdentifierLength));
        }

        if (query.Imo?.Length > SanctionsScreeningQuery.MaxIdentifierLength)
        {
            throw Invalid("imo", ServerMessages.Sanctions.IdentifierTooLong(SanctionsScreeningQuery.MaxIdentifierLength));
        }
    }

    private static RecordValidationException Invalid(string field, ServerMessage message) => new([new RecordFieldError(field, message)]);

    private static SanctionsScreeningResult Unavailable() => new(SanctionsScreeningStatus.Unavailable, [], []);

    private static SanctionsScreeningResult Result(IReadOnlyList<SanctionsCandidate> candidates, SanctionsIndexSnapshot snapshot) => new(
        candidates.Count == 0 ? SanctionsScreeningStatus.Clear : SanctionsScreeningStatus.PossibleMatch,
        [
            .. candidates.Select(c => new SanctionsHit(
                c.Source, c.Entry.ExternalKey, c.Entry.Kind, c.Entry.PrimaryName, c.MatchedName, c.MatchKind, c.Score, c.Entry.Program)),
        ],
        snapshot.Versions);

    private static JsonObject ScreeningChanges(SanctionsScreeningResult result, string? name)
    {
        JsonObject changes = new()
        {
            ["status"] = new JsonObject { ["new"] = result.Status.ToString() },
            ["hits"] = new JsonObject { ["new"] = result.Hits.Count },
            ["lists"] = new JsonObject
            {
                ["new"] = string.Join(", ", result.ListVersions.Select(v => $"{SanctionsSources.Key(v.Source)}:{v.VersionId:N}")),
            },
        };
        if (name is not null)
        {
            changes["name"] = new JsonObject { ["new"] = name };
        }

        return changes;
    }

    private static AuditEntry Entry(TenantContext current, string entityKey, Guid recordId, AuditAction action, JsonObject changes) =>
        new(current.TenantId, current.UserId, entityKey, recordId, action, changes, ExecutionSource.Api, Activity.Current?.TraceId.ToString());

    private TenantContext RequireTenant() =>
        tenantAccessor.Current ?? throw new InvalidOperationException("Yaptırım taraması tenant bağlamı olmadan kullanılamaz.");

    private async Task<SanctionsMatch> FindVisibleAsync(Guid id, CancellationToken cancellationToken)
    {
        IQueryable<SanctionsMatch>? visible = await VisibleAsync(db.Set<SanctionsMatch>().Where(m => m.Id == id), cancellationToken);
        return (visible is null ? null : await visible.SingleOrDefaultAsync(cancellationToken))
            ?? throw new SanctionsProblemException(404, ServerMessages.Sanctions.MatchNotFound, "match-not-found");
    }

    private Task<bool> CanReadPartiesAsync(CancellationToken cancellationToken) =>
        permissions.HasPermissionAsync(RequireTenant(), SharedEntities.Party, RecordOperation.Read, cancellationToken);

    /// <summary>Çağıranın görebildiği tarafların eşleşmeleri; taraf okuma izni yoksa <c>null</c>.</summary>
    private async Task<IQueryable<SanctionsMatch>?> VisibleAsync(IQueryable<SanctionsMatch> query, CancellationToken cancellationToken)
    {
        if (!await CanReadPartiesAsync(cancellationToken))
        {
            return null;
        }

        foreach (ISharedRecordVisibility visibility in visibilities)
        {
            if (await visibility.HiddenAsync(SharedEntities.Party, cancellationToken) is { } hidden)
            {
                query = query.Where(m => !hidden.Contains(m.PartyId));
            }
        }

        List<Guid> ids = await query.Select(m => m.PartyId).Distinct().ToListAsync(cancellationToken);
        HashSet<Guid> restricted = [];
        foreach (ISharedRecordVisibility visibility in visibilities)
        {
            if (ids.Count > 0)
            {
                restricted.UnionWith(await visibility.RestrictedAsync(SharedEntities.Party, ids, cancellationToken));
            }
        }

        return restricted.Count == 0 ? query : query.Where(m => !restricted.Contains(m.PartyId));
    }

    private async Task<bool> IsPartyVisibleAsync(Guid partyId, CancellationToken cancellationToken)
    {
        if (!await CanReadPartiesAsync(cancellationToken))
        {
            return false;
        }

        foreach (ISharedRecordVisibility visibility in visibilities)
        {
            if (await visibility.HiddenAsync(SharedEntities.Party, cancellationToken) is { } hidden
                && await hidden.AnyAsync(id => id == partyId, cancellationToken))
            {
                return false;
            }

            if ((await visibility.RestrictedAsync(SharedEntities.Party, [partyId], cancellationToken)).Contains(partyId))
            {
                return false;
            }
        }

        return true;
    }

    private sealed record PartyLabel(Guid Id, string Name, PartyKind Kind);

    // Silinmiş tarafın adı eşleşmedeki taranan addır; türü bilinmez.
    private static SanctionsMatchView View(SanctionsMatch match, Dictionary<Guid, PartyLabel> parties) =>
        parties.GetValueOrDefault(match.PartyId) is { } party
            ? new SanctionsMatchView(match, party.Name, party.Kind)
            : new SanctionsMatchView(match, match.SubjectName, null);

    private async Task<Dictionary<Guid, PartyLabel>> PartiesAsync(Guid[] ids, CancellationToken cancellationToken) =>
        await db.Set<Party>().AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .Select(p => new PartyLabel(p.Id, p.Name, p.Kind))
            .ToDictionaryAsync(p => p.Id, cancellationToken);
}
