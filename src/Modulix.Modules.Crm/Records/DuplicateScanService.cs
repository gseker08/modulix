using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Hosting;
using Modulix.Modules.Crm.Domain;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Records;

/// <summary>Taramanın dışarı verilen CSV dosyası.</summary>
internal sealed record DuplicateScanExport(string EntityType, int Rows, byte[] Content);

/// <summary>
/// Toplu mükerrer taraması (ADR-0013 eki). Tarama, kullanıcının isteği içinde senkron çalışır (zamanlanmış iş kullanıcı kimliği taşımaz): kayıtlar
/// <b>çağıranın izin, veri kapsamı ve alan yetkisiyle</b> kayıt boru hattından okunur (<see cref="QuickCampaignRunner"/> kalıbı), yayınlı kurallar
/// <see cref="DuplicateBulkScanner"/> ile çalıştırılır. Tarama kayıt değiştirmez; sonuçta yalnızca kayıt kimlikleri saklanır, adlar okurken çağıranın
/// kapsamıyla çözülür. Tarama ve "mükerrer değil" kayıtları boru hattından yazılır (başlat/tamamla/sil denetim kaydına tür ve sayılarla düşer);
/// grup satırları günlük olarak yazılır (<see cref="IJournalWriter"/>).
/// Tür başına aynı anda tek tarama: kilit (<see cref="ITransactionLock"/>) altında Running sayımı ve satır ekleme tek işlemdedir; 10 dakikadan eski
/// Running satır Failed (zaman aşımı) sayılır. Sınırlar: en çok <see cref="DuplicateScanTypes.MaxRecords"/> kayıt okunur, okuma 60 sn ile sınırlıdır;
/// aşılırsa sonuç "kısmi" (Partial) olur.
/// </summary>
internal sealed class DuplicateScanService(
    IRecordPipeline pipeline, IModuleData data, IJournalWriter journal, ITransactionLock locks, ITenantContextAccessor tenant,
    DuplicateRuleEngine engine, DuplicateScanGate gate, DuplicateRecordDirectory directory, TimeProvider time)
{
    private static readonly TimeSpan ReadBudget = TimeSpan.FromSeconds(60);

    private readonly Dictionary<string, HashSet<(Guid Low, Guid High)>> dismissedCache = [];

    private sealed record RunningScan(Guid Id, DateTimeOffset StartedAt);

    private sealed record ScanRun(IReadOnlyList<ScanGroupResult> Groups, int ReadCount, IReadOnlyList<string> Reasons, RecordError? Error);

    private sealed record VisibleGroup(int Position, string Strength, IReadOnlyList<string> RuleNames, IReadOnlyList<DuplicateScanMemberDto> Members);

    // ---------------------------------------------------------------- Başlatma

    public async Task<RecordResult<DuplicateScanDto>> RunAsync(RunDuplicateScanRequest request, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } me)
        {
            return RecordResult<DuplicateScanDto>.Fail(RecordErrorCode.NoActiveTenant, ServerMessages.Record.NoActiveTenant);
        }

        string type = request.EntityType?.Trim() ?? string.Empty;
        if (!DuplicateRuleTypes.All.Contains(type))
        {
            return RecordResult<DuplicateScanDto>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed,
                [new RecordFieldError("entityType", CrmMessages.DuplicateScans.InvalidType)]);
        }

        IReadOnlyList<ScanRule> rules = await engine.LoadScanRulesAsync(type, cancellationToken);
        if (rules.Count == 0)
        {
            return RecordResult<DuplicateScanDto>.Fail(RecordErrorCode.ValidationFailed, CrmMessages.DuplicateScans.NoPublishedRule);
        }

        DateTimeOffset startedAt = time.GetUtcNow();
        RecordResult<RecordData> started = await pipeline.RunAtomicAsync(
            token => StartAsync(me, type, rules, startedAt, token), cancellationToken);
        if (!started.IsSuccess)
        {
            return RecordResult<DuplicateScanDto>.Fail(started.Error!);
        }

        Guid scanId = started.Value!.Id;
        try
        {
            ScanRun run = await ExecuteAsync(type, rules, cancellationToken);
            if (run.Error is not null)
            {
                await TryFailAsync(me, type, scanId, "read-failed");
                return RecordResult<DuplicateScanDto>.Fail(run.Error);
            }

            // Sonuç yazımı istek iptal edilse bile tamamlanır (grup satırları ve özet birlikte, tek işlemde).
            RecordResult<RecordData> finished = await pipeline.RunAtomicAsync(token => FinishAsync(scanId, run, token), CancellationToken.None);
            if (!finished.IsSuccess)
            {
                await TryFailAsync(me, type, scanId, "write-failed");
                return RecordResult<DuplicateScanDto>.Fail(finished.Error!);
            }

            return RecordResult<DuplicateScanDto>.Ok(await ToDtoAsync(finished.Value!, me.MembershipId, cancellationToken));
        }
        catch
        {
            // İstemci iptali ya da beklenmeyen hata: satır Running kalıp tür kilidini 10 dakika tutmasın.
            await TryFailAsync(me, type, scanId, "error");
            throw;
        }
    }

    private async Task<RecordResult<RecordData>> StartAsync(
        TenantContext me, string type, IReadOnlyList<ScanRule> rules, DateTimeOffset startedAt, CancellationToken token)
    {
        // Kilit kayıt yüklenmeden önce alınır (kilit izleyiciyi temizler); kilidi bekleyen istek öncekinin yazdığını görerek sayar.
        await locks.AcquireAsync(LockName(me.TenantId, type), token);

        List<RunningScan> running = await data.Set<DuplicateScan>().AsNoTracking()
            .Where(s => s.EntityType == type && s.Status == DuplicateScanStatus.Running)
            .Select(s => new RunningScan(s.Id, s.StartedAt))
            .ToListAsync(token);
        bool busy = false;
        foreach (RunningScan scan in running)
        {
            if (startedAt - scan.StartedAt > DuplicateScanLimits.RunningTimeout)
            {
                await MarkFailedAsync(scan.Id, "timeout", token);
            }
            else
            {
                busy = true;
            }
        }

        if (busy)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, CrmMessages.DuplicateScans.AlreadyRunning);
        }

        RecordResult<RecordData> created;
        using (gate.Open(CrmModule.Permissions.DuplicateScansRun))
        {
            created = await pipeline.CreateAsync(new RecordCommand(CrmModule.Entities.DuplicateScan, null, new JsonObject
            {
                ["entityType"] = type,
                ["status"] = DuplicateScanStatus.Running,
                ["startedBy"] = me.MembershipId.ToString(),
                ["startedAt"] = startedAt.ToString("O", CultureInfo.InvariantCulture),
                ["readCount"] = 0,
                ["groupCount"] = 0,
                ["ruleSnapshot"] = Snapshot(rules),
                ["isPartial"] = false,
            }), token);
        }

        if (!created.IsSuccess)
        {
            return created;
        }

        // Son N tarama sınırı (tür başına): fazlası, gruplarıyla (yabancı anahtar zinciri) birlikte silinir.
        List<Guid> surplus = await data.Set<DuplicateScan>().AsNoTracking()
            .Where(s => s.EntityType == type)
            .OrderByDescending(s => s.StartedAt).ThenBy(s => s.Id)
            .Skip(DuplicateScanLimits.KeepPerType)
            .Select(s => s.Id)
            .ToListAsync(token);
        if (surplus.Count > 0)
        {
            // Saklama sınırı: fazla taramalar (başka kullanıcılarınki dahil) kayıt boru hattı ve denetim kaydı olmadan silinir; sonuçlar türetilmiş veridir, kayıt değildir.
            await data.Set<DuplicateScan>().Where(s => surplus.Contains(s.Id)).ExecuteDeleteAsync(token);
        }

        return created;
    }

    private static string LockName(Guid tenantId, string type) => $"crm.duplicate-scan:{tenantId:N}:{type}";

    private async Task MarkFailedAsync(Guid scanId, string reason, CancellationToken token)
    {
        using IDisposable open = gate.Open(CrmModule.Permissions.DuplicateScansRun);
        await pipeline.UpdateAsync(new RecordCommand(CrmModule.Entities.DuplicateScan, scanId, new JsonObject
        {
            ["status"] = DuplicateScanStatus.Failed,
            ["finishedAt"] = time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture),
            ["partialReason"] = reason,
        }), token);
    }

    // Başarısızlık işaretlemesi asıl hatayı gizlemez; kilit alınarak yapılır (izleyici temizlenir, yarım kalmış değişiklik yeniden yazılmaz).
    private async Task TryFailAsync(TenantContext me, string type, Guid scanId, string reason)
    {
        try
        {
            await pipeline.RunAtomicAsync(async token =>
            {
                await locks.AcquireAsync(LockName(me.TenantId, type), token);
                await MarkFailedAsync(scanId, reason, token);
                return RecordResult<bool>.Ok(true);
            }, CancellationToken.None);
        }
        catch (Exception)
        {
            // Satır Running kalırsa 10 dakika sonra bir sonraki başlatma onu Failed sayar.
        }
    }

    // ---------------------------------------------------------------- Tarama

    private async Task<ScanRun> ExecuteAsync(string type, IReadOnlyList<ScanRule> rules, CancellationToken cancellationToken)
    {
        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(ReadBudget);
        List<string> reasons = [];
        List<RecordData> items = [];
        bool timedOut = false;
        bool truncated = false;
        RecordError? error = null;
        Dictionary<string, Dictionary<Guid, HashSet<string>>> points = [];
        List<ScanRule> usable = [];

        try
        {
            string entity = DuplicateScanTypes.EntityKey(type);
            for (int page = 1; ; page++)
            {
                RecordResult<RecordPage> result = await pipeline.QueryAsync(
                    new RecordQuery(entity, page, RecordQuery.MaxBulkPageSize) { Bulk = true }, budget.Token);
                if (!result.IsSuccess)
                {
                    return new ScanRun([], items.Count, reasons, result.Error);
                }

                items.AddRange(result.Value!.Items);
                if (result.Value.Items.Count == 0 || items.Count >= result.Value.TotalCount)
                {
                    break;
                }

                if (items.Count >= DuplicateScanTypes.MaxRecords)
                {
                    truncated = true;
                    break;
                }
            }

            // Alan yetkisiyle gizli alan kayıt değerinde yoktur: o alanı kullanan kural çalışmaz (gizli alandan çıkarım yapılmaz).
            HashSet<string> visible = items.Count > 0 ? [.. items[0].Values.Select(v => v.Key)] : [];
            foreach (ScanRule rule in rules)
            {
                if (rule.Conditions.Any(c => !DuplicateFieldCatalog.IsContactField(type, c.Field) && !visible.Contains(c.Field)) && items.Count > 0)
                {
                    reasons.Add(ScanPartialReasons.FieldHidden);
                }
                else
                {
                    usable.Add(rule);
                }
            }

            // Firma/kişide e-posta ve telefon iletişim noktalarında aranır; okunamazsa o alanı kullanan kural atlanır.
            foreach (string field in usable.SelectMany(r => r.Conditions).Select(c => c.Field)
                .Where(f => DuplicateFieldCatalog.IsContactField(type, f)).Distinct().ToList())
            {
                Dictionary<Guid, HashSet<string>>? read = await ReadPointsAsync(type, field, budget.Token);
                if (read is null)
                {
                    reasons.Add(ScanPartialReasons.ContactPointsUnavailable);
                    usable.RemoveAll(r => r.Conditions.Any(c => c.Field == field));
                }
                else
                {
                    points[field] = read;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && budget.IsCancellationRequested)
        {
            // Süre doldu: okunan kayıtlarla devam edilir. Kısmi okunan iletişim noktası güvenilmez, o kurallar çalışmaz.
            timedOut = true;
            reasons.Add(ScanPartialReasons.TimeLimit);
            usable = [.. usable.Where(r => !r.Conditions.Any(c => DuplicateFieldCatalog.IsContactField(type, c.Field) && !points.ContainsKey(c.Field)))];
            if (usable.Count == 0 && items.Count > 0 && rules.Count > 0 && reasons.Count == 1)
            {
                usable = [.. rules.Where(r => r.Conditions.All(c => !DuplicateFieldCatalog.IsContactField(type, c.Field)))];
            }
        }

        if (truncated)
        {
            reasons.Add(ScanPartialReasons.RecordLimit);
        }

        HashSet<(Guid Low, Guid High)> dismissed = await DismissedAsync(type, cancellationToken);
        List<ScanRecord> records = BuildRecords(type, usable, items, points);
        ScanOutput output = DuplicateBulkScanner.Scan(type, usable, records, dismissed, null, timedOut ? CancellationToken.None : budget.Token);
        reasons.AddRange(output.PartialReasons);
        return new ScanRun(output.Groups, items.Count, [.. reasons.Distinct()], null);
    }

    private static List<ScanRecord> BuildRecords(
        string type, IReadOnlyList<ScanRule> rules, List<RecordData> items, Dictionary<string, Dictionary<Guid, HashSet<string>>> points)
    {
        string[] fields = [.. rules.SelectMany(r => r.Conditions).Select(c => c.Field).Where(f => !DuplicateFieldCatalog.IsContactField(type, f)).Distinct()];
        List<ScanRecord> records = new(items.Count);
        foreach (RecordData item in items)
        {
            Dictionary<string, string?> values = [];
            foreach (string field in fields)
            {
                values[field] = item.Values[field] is JsonValue node && node.TryGetValue(out string? text) ? text : null;
            }

            Dictionary<string, IReadOnlyCollection<string>> own = [];
            foreach ((string field, Dictionary<Guid, HashSet<string>> byOwner) in points)
            {
                if (byOwner.TryGetValue(item.Id, out HashSet<string>? set))
                {
                    own[field] = set;
                }
            }

            records.Add(new ScanRecord(item.Id, values, own));
        }

        return records;
    }

    // Aktif ve paylaşılmayan iletişim noktalarının kimlik değerleri (kayıt başına); okunamazsa ya da sınır aşılırsa null.
    private async Task<Dictionary<Guid, HashSet<string>>?> ReadPointsAsync(string type, string field, CancellationToken token)
    {
        string? entity = DuplicateScanTypes.PointEntityKey(type);
        if (entity is null)
        {
            return null;
        }

        string ownerField = DuplicateScanTypes.PointOwnerField(type);
        Dictionary<string, string> filters = new()
        {
            ["channel"] = field == "email" ? ContactNormalization.Email : ContactNormalization.Phone,
            ["active"] = "true",
        };
        Dictionary<Guid, HashSet<string>> byOwner = [];
        int read = 0;
        for (int page = 1; ; page++)
        {
            RecordResult<RecordPage> result = await pipeline.QueryAsync(
                new RecordQuery(entity, page, RecordQuery.MaxBulkPageSize, null, filters) { Bulk = true }, token);
            if (!result.IsSuccess)
            {
                return null;
            }

            foreach (RecordData point in result.Value!.Items)
            {
                read++;
                bool shared = point.Values["isShared"] is JsonValue flag && flag.TryGetValue(out bool isShared) && isShared;
                string? value = point.Values["normalizedValue"] is JsonValue node && node.TryGetValue(out string? text) ? text : null;
                if (shared || string.IsNullOrEmpty(value) || point.Values[ownerField] is not JsonValue owner
                    || !owner.TryGetValue(out string? ownerText) || !Guid.TryParse(ownerText, out Guid ownerId))
                {
                    continue;
                }

                if (!byOwner.TryGetValue(ownerId, out HashSet<string>? set))
                {
                    set = [];
                    byOwner[ownerId] = set;
                }

                set.Add(value);
            }

            if (result.Value.Items.Count == 0 || read >= result.Value.TotalCount)
            {
                return byOwner;
            }

            if (read >= DuplicateScanTypes.MaxRecords)
            {
                return null;
            }
        }
    }

    private async Task<RecordResult<RecordData>> FinishAsync(Guid scanId, ScanRun run, CancellationToken token)
    {
        int position = 0;
        foreach (ScanGroupResult group in run.Groups)
        {
            journal.Add(new DuplicateScanGroup
            {
                ScanId = scanId,
                Position = ++position,
                Strength = group.Strength,
                RuleNames = JsonSerializer.Serialize(group.RuleNames),
                MemberIds = JsonSerializer.Serialize(group.MemberIds),
            });
        }

        if (position > 0)
        {
            await journal.SaveAsync(token);
        }

        bool partial = run.Reasons.Count > 0;
        string reason = string.Join(',', run.Reasons);
        using IDisposable open = gate.Open(CrmModule.Permissions.DuplicateScansRun);
        return await pipeline.UpdateAsync(new RecordCommand(CrmModule.Entities.DuplicateScan, scanId, new JsonObject
        {
            ["status"] = partial ? DuplicateScanStatus.Partial : DuplicateScanStatus.Completed,
            ["finishedAt"] = time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture),
            ["readCount"] = run.ReadCount,
            ["groupCount"] = position,
            ["isPartial"] = partial,
            ["partialReason"] = reason.Length == 0 ? null : reason.Length > DuplicateScan.PartialReasonMaxLength ? reason[..DuplicateScan.PartialReasonMaxLength] : reason,
        }), token);
    }

    // Tarama anındaki yayınlı kurallar: ad ve koşullar (alan:biçim[:N]); sınıra sığmazsa yalnızca adlar, o da sığmazsa ilk kurallar.
    private static string Snapshot(IReadOnlyList<ScanRule> rules)
    {
        string full = JsonSerializer.Serialize(rules.Select(r => new
        {
            name = r.Name,
            ignoreEmpty = r.IgnoreEmpty,
            conditions = r.Conditions.Select(c => c.Length is { } n ? $"{c.Field}:{c.Mode}:{n}" : $"{c.Field}:{c.Mode}"),
        }));
        if (full.Length <= DuplicateScan.RuleSnapshotMaxLength)
        {
            return full;
        }

        List<object> kept = [];
        foreach (ScanRule rule in rules)
        {
            kept.Add(new { name = rule.Name });
            if (JsonSerializer.Serialize(kept).Length > DuplicateScan.RuleSnapshotMaxLength)
            {
                kept.RemoveAt(kept.Count - 1);
                break;
            }
        }

        return JsonSerializer.Serialize(kept);
    }

    // ---------------------------------------------------------------- Okuma

    public async Task<RecordResult<IReadOnlyList<DuplicateScanDto>>> ListAsync(string? entityType, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } me)
        {
            return RecordResult<IReadOnlyList<DuplicateScanDto>>.Fail(RecordErrorCode.NoActiveTenant, ServerMessages.Record.NoActiveTenant);
        }

        Dictionary<string, string>? filters = null;
        if (!string.IsNullOrWhiteSpace(entityType))
        {
            if (!DuplicateRuleTypes.All.Contains(entityType.Trim()))
            {
                return RecordResult<IReadOnlyList<DuplicateScanDto>>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed,
                    [new RecordFieldError("entityType", CrmMessages.DuplicateScans.InvalidType)]);
            }

            filters = new Dictionary<string, string> { ["entityType"] = entityType.Trim() };
        }

        RecordResult<RecordPage> page = await pipeline.QueryAsync(
            new RecordQuery(CrmModule.Entities.DuplicateScan, 1, RecordQuery.MaxPageSize, null, filters), cancellationToken);
        if (!page.IsSuccess)
        {
            return RecordResult<IReadOnlyList<DuplicateScanDto>>.Fail(page.Error!);
        }

        List<DuplicateScanDto> list = [];
        foreach (RecordData item in page.Value!.Items)
        {
            list.Add(await ToDtoAsync(item, me.MembershipId, cancellationToken));
        }

        return RecordResult<IReadOnlyList<DuplicateScanDto>>.Ok(list);
    }

    public async Task<RecordResult<DuplicateScanDetailDto>> GetAsync(Guid id, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } me)
        {
            return RecordResult<DuplicateScanDetailDto>.Fail(RecordErrorCode.NoActiveTenant, ServerMessages.Record.NoActiveTenant);
        }

        RecordResult<RecordData> scan = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.DuplicateScan, id), cancellationToken);
        if (!scan.IsSuccess)
        {
            return RecordResult<DuplicateScanDetailDto>.Fail(scan.Error!);
        }

        string type = Text(scan.Value!, "entityType");
        List<VisibleGroup> groups = await VisibleGroupsAsync(id, type, cancellationToken);
        int size = Math.Clamp(pageSize ?? 25, 1, 100);
        int number = Math.Max(page ?? 1, 1);
        List<DuplicateScanGroupDto> slice =
        [
            .. groups.Skip((number - 1) * size).Take(size).Select(g => new DuplicateScanGroupDto(g.Position, g.Strength, g.RuleNames, g.Members)),
        ];
        return RecordResult<DuplicateScanDetailDto>.Ok(new DuplicateScanDetailDto(
            ToDto(scan.Value!, me.MembershipId, groups.Count), slice, number, size, groups.Count));
    }

    public async Task<RecordResult<DuplicateScanExport>> ExportAsync(Guid id, CancellationToken cancellationToken)
    {
        RecordResult<RecordData> scan = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.DuplicateScan, id), cancellationToken);
        if (!scan.IsSuccess)
        {
            return RecordResult<DuplicateScanExport>.Fail(scan.Error!);
        }

        string type = Text(scan.Value!, "entityType");
        List<VisibleGroup> groups = await VisibleGroupsAsync(id, type, cancellationToken);
        StringBuilder csv = new();
        csv.AppendLine("group,strength,rules,recordId,name");
        int rows = 0;
        foreach (VisibleGroup group in groups)
        {
            foreach (DuplicateScanMemberDto member in group.Members)
            {
                csv.AppendLine(string.Join(',',
                    group.Position.ToString(CultureInfo.InvariantCulture), group.Strength, CsvText.Escape(string.Join("; ", group.RuleNames)),
                    member.Id.ToString(), CsvText.Escape(member.Name)));
                rows++;
            }
        }

        byte[] content = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(csv.ToString())];
        return RecordResult<DuplicateScanExport>.Ok(new DuplicateScanExport(type, rows, content));
    }

    // Çağıranın görebildiği gruplar: üyeler çağıranın kapsamıyla çözülür (kapsam dışı ve silinmiş kayıt düşer), "mükerrer değil" çiftleri sayılmaz,
    // en az iki üyesi kalan grup görünür.
    private async Task<List<VisibleGroup>> VisibleGroupsAsync(Guid scanId, string type, CancellationToken cancellationToken)
    {
        List<DuplicateScanGroup> groups = await data.Set<DuplicateScanGroup>().AsNoTracking()
            .Where(g => g.ScanId == scanId).OrderBy(g => g.Position).ToListAsync(cancellationToken);
        HashSet<(Guid Low, Guid High)> dismissed = await DismissedAsync(type, cancellationToken);
        List<VisibleGroup> visible = [];
        foreach (DuplicateScanGroup group in groups)
        {
            List<Guid> ids = Deserialize<Guid>(group.MemberIds);
            List<(Guid Id, string Name)> resolved = [];
            foreach (Guid id in ids)
            {
                if (await directory.NameAsync(type, id, cancellationToken) is { } name)
                {
                    resolved.Add((id, name));
                }
            }

            List<DuplicateScanMemberDto> members =
            [
                .. resolved
                    .Where(m => resolved.Any(o => o.Id != m.Id && !dismissed.Contains(DuplicateDismissal.Order(m.Id, o.Id))))
                    .Select(m => new DuplicateScanMemberDto(m.Id, m.Name)),
            ];
            if (members.Count >= 2)
            {
                visible.Add(new VisibleGroup(group.Position, group.Strength, Deserialize<string>(group.RuleNames), members));
            }
        }

        return visible;
    }

    private async Task<DuplicateScanDto> ToDtoAsync(RecordData scan, Guid membershipId, CancellationToken cancellationToken)
    {
        string status = Text(scan, "status");
        int visibleGroups = status is DuplicateScanStatus.Completed or DuplicateScanStatus.Partial
            ? (await VisibleGroupsAsync(scan.Id, Text(scan, "entityType"), cancellationToken)).Count
            : 0;
        return ToDto(scan, membershipId, visibleGroups);
    }

    private static DuplicateScanDto ToDto(RecordData scan, Guid membershipId, int visibleGroups)
    {
        string reason = Text(scan, "partialReason");
        bool partial = scan.Values["isPartial"] is JsonValue flag && flag.TryGetValue(out bool isPartial) && isPartial;
        return new DuplicateScanDto(
            scan.Id, Text(scan, "entityType"), Text(scan, "status"), Time(scan, "startedAt") ?? default, Time(scan, "finishedAt"),
            Count(scan, "readCount"), visibleGroups, partial, partial ? [.. reason.Split(',', StringSplitOptions.RemoveEmptyEntries)] : [],
            RuleNames(Text(scan, "ruleSnapshot")), Text(scan, "startedBy") == membershipId.ToString());
    }

    private static List<string> RuleNames(string snapshot)
    {
        try
        {
            return [.. (JsonNode.Parse(snapshot) as JsonArray ?? []).Select(n => n?["name"]?.GetValue<string>()).OfType<string>()];
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return [];
        }
    }

    // ---------------------------------------------------------------- Silme

    public async Task<RecordResult<bool>> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        RecordResult<RecordData> scan = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.DuplicateScan, id), cancellationToken);
        if (!scan.IsSuccess)
        {
            return RecordResult<bool>.Fail(scan.Error!);
        }

        // Çalışan tarama silinmez (bitişini yazamaz); 10 dakikadan eski Running satır takılı sayılır ve silinebilir.
        if (Text(scan.Value!, "status") == DuplicateScanStatus.Running
            && time.GetUtcNow() - (Time(scan.Value!, "startedAt") ?? default) <= DuplicateScanLimits.RunningTimeout)
        {
            return RecordResult<bool>.Fail(RecordErrorCode.Conflict, CrmMessages.DuplicateScans.AlreadyRunning);
        }

        using IDisposable open = gate.Open(CrmModule.Permissions.DuplicateScansRun);
        return await pipeline.DeleteAsync(new RecordRef(CrmModule.Entities.DuplicateScan, id), null, cancellationToken);
    }

    // ---------------------------------------------------------------- Mükerrer değil

    /// <summary>Gruptaki çağıranın görebildiği üyelerin bütün çiftlerini "mükerrer değil" işaretler; tek işlemdir. Yeni yazılan çift sayısı döner.</summary>
    public async Task<RecordResult<DuplicateDismissResultDto>> DismissGroupAsync(Guid scanId, int position, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } me)
        {
            return RecordResult<DuplicateDismissResultDto>.Fail(RecordErrorCode.NoActiveTenant, ServerMessages.Record.NoActiveTenant);
        }

        RecordResult<RecordData> scan = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.DuplicateScan, scanId), cancellationToken);
        if (!scan.IsSuccess)
        {
            return RecordResult<DuplicateDismissResultDto>.Fail(scan.Error!);
        }

        string type = Text(scan.Value!, "entityType");
        VisibleGroup? group = (await VisibleGroupsAsync(scanId, type, cancellationToken)).FirstOrDefault(g => g.Position == position);
        if (group is null)
        {
            return RecordResult<DuplicateDismissResultDto>.Fail(RecordErrorCode.NotFound, CrmMessages.DuplicateScans.GroupNotFound);
        }

        // Çift, iki kayıt da çağıranın kapsamındayken işaretlenir (VisibleGroups yalnızca görünen üyeleri verir).
        List<Guid> ids = [.. group.Members.Select(m => m.Id)];
        RecordResult<int> written = await pipeline.RunAtomicAsync(async token =>
        {
            await locks.AcquireAsync(DismissLockName(me.TenantId, type), token);
            HashSet<(Guid Low, Guid High)> existing = await LoadDismissedAsync(type, token);
            int count = 0;
            for (int i = 0; i < ids.Count; i++)
            {
                for (int j = i + 1; j < ids.Count; j++)
                {
                    (Guid low, Guid high) = DuplicateDismissal.Order(ids[i], ids[j]);
                    if (existing.Contains((low, high)))
                    {
                        continue;
                    }

                    RecordResult<RecordData> created;
                    using (gate.Open(CrmModule.Permissions.DuplicateScansRun))
                    {
                        created = await pipeline.CreateAsync(new RecordCommand(CrmModule.Entities.DuplicateDismissal, null, new JsonObject
                        {
                            ["entityType"] = type,
                            ["lowId"] = low.ToString(),
                            ["highId"] = high.ToString(),
                            ["dismissedBy"] = me.MembershipId.ToString(),
                        }), token);
                    }

                    if (!created.IsSuccess)
                    {
                        return RecordResult<int>.Fail(created.Error!);
                    }

                    count++;
                }
            }

            return RecordResult<int>.Ok(count);
        }, cancellationToken);
        if (written.IsSuccess)
        {
            dismissedCache.Remove(type);
        }

        return written.IsSuccess
            ? RecordResult<DuplicateDismissResultDto>.Ok(new DuplicateDismissResultDto(written.Value))
            : RecordResult<DuplicateDismissResultDto>.Fail(written.Error!);
    }

    private static string DismissLockName(Guid tenantId, string type) => $"crm.duplicate-dismissal:{tenantId:N}:{type}";

    /// <summary>Türün "mükerrer değil" işaretleri; yalnızca iki kaydı da çağıranın göremediği çift gösterilmez.</summary>
    public async Task<RecordResult<IReadOnlyList<DuplicateDismissalDto>>> ListDismissalsAsync(string? entityType, CancellationToken cancellationToken)
    {
        string type = entityType?.Trim() ?? string.Empty;
        if (!DuplicateRuleTypes.All.Contains(type))
        {
            return RecordResult<IReadOnlyList<DuplicateDismissalDto>>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed,
                [new RecordFieldError("entityType", CrmMessages.DuplicateScans.InvalidType)]);
        }

        RecordResult<RecordPage> page = await pipeline.QueryAsync(new RecordQuery(
            CrmModule.Entities.DuplicateDismissal, 1, RecordQuery.MaxBulkPageSize, null, new Dictionary<string, string> { ["entityType"] = type })
        { Bulk = true }, cancellationToken);
        if (!page.IsSuccess)
        {
            return RecordResult<IReadOnlyList<DuplicateDismissalDto>>.Fail(page.Error!);
        }

        List<DuplicateDismissalDto> list = [];
        foreach (RecordData item in page.Value!.Items)
        {
            if (Id(item, "lowId") is not { } low || Id(item, "highId") is not { } high)
            {
                continue;
            }

            string? lowName = await directory.NameAsync(type, low, cancellationToken);
            string? highName = await directory.NameAsync(type, high, cancellationToken);
            if (lowName is null || highName is null)
            {
                continue;
            }

            list.Add(new DuplicateDismissalDto(item.Id, type, low, lowName, high, highName, Time(item, "createdAt") ?? default));
        }

        return RecordResult<IReadOnlyList<DuplicateDismissalDto>>.Ok(list);
    }

    /// <summary>"Mükerrer değil" işaretini kaldırır; iki kayıt da çağıranın kapsamında olmalıdır, değilse "bulunamadı".</summary>
    public async Task<RecordResult<bool>> UndoDismissalAsync(Guid id, CancellationToken cancellationToken)
    {
        RecordResult<RecordData> found = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.DuplicateDismissal, id), cancellationToken);
        if (!found.IsSuccess)
        {
            return RecordResult<bool>.Fail(found.Error!);
        }

        string type = Text(found.Value!, "entityType");
        if (Id(found.Value!, "lowId") is not { } low || Id(found.Value!, "highId") is not { } high
            || await directory.NameAsync(type, low, cancellationToken) is null || await directory.NameAsync(type, high, cancellationToken) is null)
        {
            return RecordResult<bool>.Fail(RecordErrorCode.NotFound, CrmMessages.DuplicateScans.DismissalNotFound);
        }

        using IDisposable open = gate.Open(CrmModule.Permissions.DuplicateScansRun);
        return await pipeline.DeleteAsync(new RecordRef(CrmModule.Entities.DuplicateDismissal, id), null, cancellationToken);
    }

    // ---------------------------------------------------------------- Yardımcılar

    private async Task<HashSet<(Guid Low, Guid High)>> DismissedAsync(string type, CancellationToken cancellationToken)
    {
        if (!dismissedCache.TryGetValue(type, out HashSet<(Guid Low, Guid High)>? set))
        {
            set = await LoadDismissedAsync(type, cancellationToken);
            dismissedCache[type] = set;
        }

        return set;
    }

    // Tenant genelindeki işaretler (kapsamdan bağımsız): kapsam dışı kayıtlar zaten çağırana hiç gösterilmez; tarama kenarı düşürmek için hepsi gerekir.
    private async Task<HashSet<(Guid Low, Guid High)>> LoadDismissedAsync(string type, CancellationToken cancellationToken) =>
        [.. (await data.Set<DuplicateDismissal>().AsNoTracking().Where(d => d.EntityType == type)
            .Select(d => new { d.LowId, d.HighId }).ToListAsync(cancellationToken)).Select(d => (d.LowId, d.HighId))];

    private static List<T> Deserialize<T>(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<T>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string Text(RecordData record, string field) =>
        record.Values[field] is JsonValue node && node.TryGetValue(out string? text) ? text ?? string.Empty : string.Empty;

    private static int Count(RecordData record, string field) =>
        record.Values[field] is JsonValue node && node.TryGetValue(out int count) ? count : 0;

    private static DateTimeOffset? Time(RecordData record, string field) =>
        DateTimeOffset.TryParse(Text(record, field), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset value) ? value : null;

    private static Guid? Id(RecordData record, string field) => Guid.TryParse(Text(record, field), out Guid value) ? value : null;
}
