using System.Globalization;
using System.Numerics;

namespace Modulix.Api.Development.Demo.Volume;

/// <summary>
/// Firma tablolarını var olan satırları çoğaltarak hedef satır sayısına tamamlar (bellekte; yazma <see cref="VolumeWriter"/>).
/// Çoğaltma "kuşak" numarasıyla yapılır: bir satırın g. kopyası, başvurduğu satırların g. kopyasına (varsa) bağlanır, yoksa
/// özgün satıra; böylece kopya teklif kopya firmaya, kopya satır kopya teklife gider. Sahibi çoğaltılan alt satırlar (teklif
/// satırı, sipariş olayı) onunla birlikte çoğaltılır. Benzersiz dizine takılan kopyada sırayla metin/numara değiştirilir, boş
/// bırakılabilen alan boşaltılır, başka bir üst kayıt denenir; hiçbiri olmazsa o kopya yazılmaz (tablo doğası gereği sınırlıdır).
/// </summary>
internal sealed class VolumeCloner(IReadOnlyDictionary<string, VolumeTable> tables, Guid tenantId, IReadOnlyList<Guid> memberUserIds, IReadOnlyList<Guid> membershipIds)
{
    private const int MaxGeneration = 400;

    private readonly HashSet<Guid> known = [];
    private readonly Dictionary<Guid, (VolumeTable Table, object?[] Row)> owners = [];
    private readonly Dictionary<(Guid Id, int Generation), Guid> clones = [];
    private readonly Dictionary<(Guid Value, int Generation), Guid> synthetic = [];
    private readonly HashSet<(Guid Id, int Generation)> failed = [];
    private readonly Dictionary<(VolumeTable Table, int Column), Dictionary<Guid, List<object?[]>>> children = [];
    private readonly Random random = new(20261228);

    /// <summary>Tablo başına, kopyayı durduran benzersiz dizinin sütunları (rapor için).</summary>
    public Dictionary<VolumeTable, string> Blocked { get; } = [];

    /// <summary>Bütün tabloların kimliklerini tanıtır (firma dışı tablolar dahil): tanınan kimlik "var olan kayda başvuru" sayılır.</summary>
    public void Register(IEnumerable<Guid> ids)
    {
        foreach (Guid id in ids)
        {
            known.Add(id);
        }
    }

    public void Index()
    {
        foreach (VolumeTable table in tables.Values.Where(t => t.IsTenant && !VolumeRules.Fixed.Contains(t.FullName)))
        {
            foreach (object?[] row in table.Rows)
            {
                if (table.IdColumn >= 0 && row[table.IdColumn] is Guid id)
                {
                    known.Add(id);
                    owners[id] = (table, row);
                }

                foreach (VolumeUnique unique in table.Uniques.Where(u => u.Applies(row)))
                {
                    unique.Seen.Add(unique.KeyOf(row));
                }
            }
        }

        foreach (VolumeTable parent in tables.Values)
        {
            foreach ((VolumeTable child, int column) in parent.Owned)
            {
                Dictionary<Guid, List<object?[]>> byParent = [];
                foreach (object?[] row in child.Rows)
                {
                    if (row[column] is Guid parentId)
                    {
                        (byParent.TryGetValue(parentId, out List<object?[]>? list) ? list : byParent[parentId] = []).Add(row);
                    }
                }

                children[(child, column)] = byParent;
            }
        }
    }

    /// <summary>Tabloyu hedefe tamamlar; eklenebilen satır sayısını döner.</summary>
    public int TopUp(VolumeTable table, int target)
    {
        if (table.Rows.Count == 0 || table.IdColumn < 0)
        {
            return 0;
        }

        int before = table.Count;
        int misses = 0;
        for (int generation = 1; generation <= MaxGeneration && table.Count < target && misses < 3; generation++)
        {
            int made = 0;
            int tried = 0;
            foreach (object?[] row in table.Rows)
            {
                if (table.Count >= target)
                {
                    break;
                }

                Guid id = (Guid)row[table.IdColumn]!;
                if (clones.ContainsKey((id, generation)))
                {
                    continue;
                }

                tried++;
                if (Clone(table, row, generation, top: true) is not null)
                {
                    made++;
                }
            }

            // Sahibiyle birlikte zaten çoğaltılmış kuşak deneme sayılmaz.
            misses = tried > 0 && made == 0 ? misses + 1 : tried > 0 ? 0 : misses;
        }

        return table.Count - before;
    }

    /// <summary>Satırın verilen kuşaktaki kopyası (yoksa üretir); benzersizlik çözülemezse null.</summary>
    private Guid? Clone(VolumeTable table, object?[] source, int generation, bool top)
    {
        Guid sourceId = (Guid)source[table.IdColumn]!;
        if (clones.TryGetValue((sourceId, generation), out Guid existing))
        {
            return existing;
        }

        if (VolumeRules.Fixed.Contains(table.FullName) || !failed.Add((sourceId, generation)))
        {
            return null;
        }

        object?[] row = (object?[])source.Clone();
        Guid id = Guid.NewGuid();
        row[table.IdColumn] = id;
        clones[(sourceId, generation)] = id;

        for (int c = 0; c < row.Length; c++)
        {
            if (c == table.IdColumn || c == table.TenantColumn || row[c] is not Guid value || value == tenantId)
            {
                continue;
            }

            if (clones.TryGetValue((value, generation), out Guid mapped))
            {
                row[c] = mapped;
            }
            else if (!known.Contains(value))
            {
                // Hiçbir tablonun kimliği olmayan değer (satır anahtarı, aile kimliği): kuşak başına tutarlı yeni değer.
                row[c] = synthetic.TryGetValue((value, generation), out Guid made) ? made : synthetic[(value, generation)] = Guid.NewGuid();
            }
        }

        if (top)
        {
            foreach (int c in VolumeRules.DisplayColumns(table))
            {
                if (source[c] is string text)
                {
                    row[c] = VolumeRules.Suffix(text, $" ({generation + 1})", table.Columns[c].MaxLength);
                }
            }
        }

        VolumeRules.Adjust(table, row);

        if (!MakeUnique(table, source, row, generation))
        {
            clones.Remove((sourceId, generation));
            return null;
        }

        failed.Remove((sourceId, generation));
        foreach (VolumeUnique unique in table.Uniques.Where(u => u.Applies(row)))
        {
            unique.Seen.Add(unique.KeyOf(row));
        }

        table.Added.Add(row);
        known.Add(id);

        foreach ((VolumeTable child, int column) in table.Owned)
        {
            if (children[(child, column)].TryGetValue(sourceId, out List<object?[]>? rows))
            {
                foreach (object?[] childRow in rows)
                {
                    Clone(child, childRow, generation, top: false);
                }
            }
        }

        return id;
    }

    private bool MakeUnique(VolumeTable table, object?[] source, object?[] row, int generation)
    {
        // Önce satırın kendi alanlarıyla çözülenler (ad, numara, sıra); başka kayıt arayan adımlar bütün dizinlere birlikte bakar.
        foreach (VolumeUnique unique in table.Uniques.Where(u => Collides(u, row)))
        {
            Resolve(table, unique, source, row, generation, ownFieldsOnly: true);
        }

        foreach (VolumeUnique unique in table.Uniques)
        {
            if (Collides(unique, row) && !Resolve(table, unique, source, row, generation, ownFieldsOnly: false))
            {
                Blocked[table] = unique.Columns.Length == 0 ? "firma başına tek satır" : string.Join(" + ", unique.Columns.Select(c => table.Columns[c].Name));
                return false;
            }
        }

        // Bir dizini çözen değişiklik bir öncekini bozmuş olabilir.
        if (!VolumeRules.IsValid(table, row))
        {
            Blocked[table] = "kendine başvuru";
            return false;
        }

        if (table.Uniques.FirstOrDefault(u => Collides(u, row)) is { } broken)
        {
            Blocked[table] = string.Join(" + ", broken.Columns.Select(c => table.Columns[c].Name)) + " (çözüm başka dizini bozdu)";
            return false;
        }

        return true;
    }

    private static bool Collides(VolumeUnique unique, object?[] row) => unique.Applies(row) && unique.Seen.Contains(unique.KeyOf(row));

    private bool Free(VolumeTable table, VolumeUnique unique, object?[] row) =>
        !Collides(unique, row) && table.Uniques.All(u => !Collides(u, row)) && VolumeRules.IsValid(table, row);

    private bool Resolve(VolumeTable table, VolumeUnique unique, object?[] source, object?[] row, int generation, bool ownFieldsOnly)
    {
        // 1) Değiştirilebilir metin (ad, kod, numara, belirteç).
        foreach (int c in unique.Columns.Where(c => VolumeRules.IsMutableText(table, table.Columns[c])))
        {
            if (source[c] is not string text)
            {
                continue;
            }

            for (int n = generation + 1; n < generation + 400; n++)
            {
                row[c] = VolumeRules.Vary(text, n, table.Columns[c], random);
                if (!Collides(unique, row))
                {
                    return true;
                }
            }

            row[c] = source[c];
        }

        // 2) Sıra numarası, yıl, tarih, miktar.
        foreach (int c in unique.Columns.Where(c => table.ForeignKeyOf(c) is null && VolumeRules.IsMutableValue(table, table.Columns[c])))
        {
            object? original = row[c];
            for (int n = 1; n <= 400 && original is not null; n++)
            {
                row[c] = Shift(original, n);
                if (!Collides(unique, row))
                {
                    return true;
                }
            }

            row[c] = original;
        }

        if (ownFieldsOnly)
        {
            return false;
        }

        // 3) Başka bir üst kayıt: önce aynı kuşağın kopyası (gerekirse üretilir), sonra kullanılmamış başka bir kayıt.
        int[] references = [.. unique.Columns.Where(c => table.Columns[c].IsGuid).OrderByDescending(c => VolumeRules.IsPersonColumn(table.Columns[c]) ? 1 : 0).ThenByDescending(c => c)];
        foreach (int c in references)
        {
            if (source[c] is Guid target && owners.TryGetValue(target, out (VolumeTable Table, object?[] Row) owner) && owner.Table != table
                && Clone(owner.Table, owner.Row, generation, top: true) is { } clone)
            {
                object? original = row[c];
                row[c] = clone;
                if (Free(table, unique, row))
                {
                    return true;
                }

                row[c] = original;
            }
        }

        foreach (int c in references)
        {
            object? original = row[c];
            foreach (Guid candidate in Candidates(table, c))
            {
                row[c] = candidate;
                if (Free(table, unique, row))
                {
                    return true;
                }
            }

            row[c] = original;
        }

        // 4) Dizin yalnızca dolu değerleri kapsıyorsa değeri boşalt.
        foreach ((int c, string term) in unique.FilterColumns)
        {
            if (term == "notnull" && table.Columns[c].Nullable && !VolumeRules.KeepFilled(table, table.Columns[c]))
            {
                object? original = row[c];
                row[c] = null;
                if (Free(table, unique, row))
                {
                    return true;
                }

                row[c] = original;
            }
        }

        // 5) Dizinin süzgecinden çık: "birincil / varsayılan" işaretini kaldır ya da süzgeç dışı bir durum seç.
        foreach ((int c, string term) in unique.FilterColumns)
        {
            object? original = row[c];
            if (original is bool flag && term == "eq")
            {
                row[c] = !flag;
                if (Free(table, unique, row))
                {
                    return true;
                }
            }
            else if (original is null && term == "null" && table.Columns[c].IsGuid && table.ForeignKeyOf(c)?.Principal == table)
            {
                // "Kök tek olur" dizini: kopya kök, özgün kökün altına alınır.
                row[c] = source[table.IdColumn];
                if (Free(table, unique, row))
                {
                    return true;
                }
            }
            else if (original is string && (term is "eq" or "in" or "ne"))
            {
                foreach (object? other in table.Rows.Select(r => r[c]).Where(v => v is string).Distinct())
                {
                    row[c] = other;
                    if (!unique.Applies(row) && Free(table, unique, row))
                    {
                        return true;
                    }
                }
            }

            row[c] = original;
        }

        return false;
    }

    /// <summary>Başvuru sütunu için aday kayıtlar: bu tabloda en az kullanılan önce.</summary>
    private IEnumerable<Guid> Candidates(VolumeTable table, int column)
    {
        VolumeColumn definition = table.Columns[column];
        IEnumerable<Guid> pool;
        if (table.ForeignKeyOf(column) is { } key && key.Principal.FullName == "platform.Memberships")
        {
            pool = membershipIds;
        }
        else if (table.ForeignKeyOf(column) is { } other && other.Principal != table && !VolumeRules.Fixed.Contains(other.Principal.FullName))
        {
            pool = other.Principal.Ids.Concat(other.Principal.Added.Select(r => (Guid)r[other.Principal.IdColumn]!));
        }
        else if (definition.Name.EndsWith("MembershipId", StringComparison.Ordinal))
        {
            pool = membershipIds;
        }
        else if (definition.Name.EndsWith("UserId", StringComparison.Ordinal))
        {
            pool = memberUserIds;
        }
        else
        {
            pool = table.Rows.Select(r => r[column]).OfType<Guid>().Distinct();
        }

        Dictionary<Guid, int> usage = [];
        foreach (object?[] row in table.Rows.Concat(table.Added))
        {
            if (row[column] is Guid used)
            {
                usage[used] = usage.GetValueOrDefault(used) + 1;
            }
        }

        return [.. pool.Distinct().OrderBy(usage.GetValueOrDefault)];
    }

    private static object Shift(object value, int n) => value switch
    {
        int number => number + n,
        long number => number + n,
        byte number => (byte)Math.Min(255, number + n),
        short number => (short)(number + n),
        decimal number => number + (n * 1000m),
        DateTime date => date.AddDays(-n),
        DateTimeOffset date => date.AddMinutes(-n),
        _ => value,
    };
}

/// <summary>Çoğaltma kuralları: hangi tablo sabit, hangi metin değiştirilebilir, kopyada hangi alan nasıl ayarlanır.</summary>
internal static class VolumeRules
{
    /// <summary>
    /// Çoğaltılmayan tablolar: satırları kod anahtarına (ayar, modül, iş, seri) ya da firmaya bire bir bağlı olanlar, günlükler
    /// ve gerçek hesap gerektiren üyelikler. Bunlar raporda "doğası gereği sınırlı" olarak listelenir.
    /// </summary>
    public static readonly HashSet<string> Fixed = new(StringComparer.OrdinalIgnoreCase)
    {
        "platform.Memberships", "platform.ModuleEntitlements", "platform.TenantSubscriptions", "platform.OutboxMessages",
        "platform.TenantEmailSettings", "platform.TenantScopeLimits", "platform.TenantFeatureOverrides", "platform.LimitOverrides",
        "core.AuditLog", "core.AuditArchives", "core.TenantSettings", "core.TenantLogos", "core.NumberSeriesSettings",
        "core.NumberCounters", "core.JobStates", "core.RuleAdaptations", "meta.FormLayouts", "meta.ImportDesigns", "meta.LookupSettings",
    };

    private static readonly string[] DisplayNames = ["Name", "Title", "Subject", "DisplayName", "LegalName", "FullName", "NormalizedName", "NameKey", "LastName"];

    private static readonly string[] MutableSuffixes =
    [
        "Name", "Title", "Code", "Number", "No", "Plate", "Vin", "AssetTag", "Address", "Email", "NationalId", "Reference", "Ref",
        "DedupeKey", "IdempotencyKey", "SourceKey", "ClientKey", "StorageKey", "TokenHash", "Sha256", "ProviderEventId", "MessageId",
        "ChannelId", "CalendarId", "ExternalId", "ExternalSubmissionId", "ExternalMessageId", "ExternalEventId", "FormKey", "ListKey", "Label",
    ];

    /// <summary>Anahtarı serbest metin olan tablolar: "Key" sütunu burada değiştirilebilir.</summary>
    private static readonly HashSet<string> FreeKeyTables = new(StringComparer.OrdinalIgnoreCase)
    {
        "crm.ProductFamilyProperties", "crm.ProductFamilyPropertyOptions", "crm.UnitGroups", "meta.SubProfileRules", "warehouse.LocationLevels", "meta.CustomFields",
        "core.CommunicationTopics",
    };

    public static IEnumerable<int> DisplayColumns(VolumeTable table) =>
        table.Columns.Where(c => c.IsText && DisplayNames.Contains(c.Name)).Select(c => c.Ordinal);

    public static bool IsMutableText(VolumeTable table, VolumeColumn column) =>
        column.IsText && table.ForeignKeyOf(column.Ordinal) is null
        && (MutableSuffixes.Any(s => column.Name.EndsWith(s, StringComparison.Ordinal)) || (column.Name == "Key" && FreeKeyTables.Contains(table.FullName)));

    public static bool IsMutableValue(VolumeTable table, VolumeColumn column) =>
        (column.IsNumber || column.IsDate) && column.Name is not ("Month" or "Operation" or "Kind");

    /// <summary>Boşaltılırsa kaydı anlamsızlaştıran alanlar (belge numarası gibi): bunlar boşaltılmaz, değiştirilir.</summary>
    public static bool KeepFilled(VolumeTable table, VolumeColumn column) => IsMutableText(table, column);

    public static bool IsPersonColumn(VolumeColumn column) =>
        column.Name.EndsWith("MembershipId", StringComparison.Ordinal) || column.Name.EndsWith("UserId", StringComparison.Ordinal);

    /// <summary>
    /// Kopyası etkin kalırsa firmanın davranışını değiştirecek kural ve yapılandırma tabloları: kopya pasif/taslak yazılır
    /// (aynı otomasyon on kez çalışmasın, aynı ek masraf her teklife on kez eklenmesin, aynı webhook elli adrese gitmesin).
    /// </summary>
    private static readonly Dictionary<string, (string Column, object Value)> Passive = new(StringComparer.OrdinalIgnoreCase)
    {
        ["core.ApprovalDefinitions"] = ("IsActive", false),
        ["core.ApprovalDelegations"] = ("IsActive", false),
        ["core.AutomationRules"] = ("Status", "Inactive"),
        ["core.CommunicationTopics"] = ("IsActive", false),
        ["core.ReportSchedules"] = ("Enabled", false),
        ["core.WebhookEndpoints"] = ("IsEnabled", false),
        ["contracts.ContractApprovalDelegations"] = ("IsActive", false),
        ["contracts.ContractApprovalRules"] = ("IsActive", false),
        ["crm.BulkDeleteJobs"] = ("Status", "Cancelled"),
        ["crm.DiscountPolicies"] = ("IsActive", false),
        ["crm.LeadAssignmentRules"] = ("IsActive", false),
        ["crm.LeadForms"] = ("IsActive", false),
        ["crm.LeadScoreRules"] = ("IsActive", false),
        ["crm.QuoteApprovalDelegations"] = ("IsActive", false),
        ["crm.QuoteApprovalRules"] = ("IsActive", false),
        ["crm.SalesSequences"] = ("Status", "Inactive"),
        ["crm.SurchargeRules"] = ("IsActive", false),
        ["crm.TaxRates"] = ("IsActive", false),
        ["marketing.Journeys"] = ("Status", "Draft"),
        ["support.RoutingRules"] = ("IsActive", false),
        ["support.SlaPolicies"] = ("IsActive", false),
    };

    /// <summary>
    /// Bekleyen teslim satırının kopyası bitmiş duruma çekilir: uygulama açılınca kopya e-posta, kampanya iletisi
    /// ya da webhook yeniden gönderilmesin (sütun, bekleyen değer, kopyadaki değer).
    /// </summary>
    private static readonly Dictionary<string, (string Column, string Pending, string Done)> Settled = new(StringComparer.OrdinalIgnoreCase)
    {
        ["platform.EmailMessages"] = ("Status", "1", "2"),
        ["marketing.CampaignDeliveries"] = ("Status", "Queued", "Cancelled"),
        ["core.WebhookDeliveries"] = ("Status", "0", "3"),
    };

    /// <summary>Kopyaya özel ayar: kural tablolarında kopya pasif yazılır; kopya özel alan arşivli doğar (formları kalabalıklaştırmaz).</summary>
    public static void Adjust(VolumeTable table, object?[] row)
    {
        if (Passive.TryGetValue(table.FullName, out (string Column, object Value) rule) && table.Index.TryGetValue(rule.Column, out int c) && row[c] is not null)
        {
            row[c] = rule.Value;
        }

        if (Settled.TryGetValue(table.FullName, out (string Column, string Pending, string Done) settle) && table.Index.TryGetValue(settle.Column, out int s)
            && row[s] is { } status && string.Equals(Convert.ToString(status, CultureInfo.InvariantCulture), settle.Pending, StringComparison.OrdinalIgnoreCase))
        {
            row[s] = Convert.ChangeType(settle.Done, status.GetType(), CultureInfo.InvariantCulture);
        }

        if (table.FullName == "meta.CustomFields" && table.Index.TryGetValue("ArchivedAt", out int archived))
        {
            row[archived] ??= DateTimeOffset.UtcNow;
        }
    }

    /// <summary>Kurala uymayan ama sahibinin parçası olan bağlar ("tablo.sütun").</summary>
    public static readonly HashSet<string> Owners = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Kurala uyan ama sahiplik olmayan bağlar ("tablo.sütun").</summary>
    public static readonly HashSet<string> NotOwners = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>"Kayıt kendine bağlanamaz" denetimi olan sütun çiftleri (yönetici kendisi olamaz, ürün kendisiyle ilişkilenemez).</summary>
    private static readonly Dictionary<string, (string Left, string Right)> Different = new(StringComparer.OrdinalIgnoreCase)
    {
        ["core.MembershipManagers"] = ("MembershipId", "ManagerMembershipId"),
        ["crm.ProductRelationships"] = ("ProductId", "RelatedProductId"),
        ["crm.CompanyRelations"] = ("ParentCompanyId", "ChildCompanyId"),
        ["orders.OperationJobDependencies"] = ("JobId", "DependsOnJobId"),
    };

    public static bool IsValid(VolumeTable table, object?[] row) =>
        !Different.TryGetValue(table.FullName, out (string Left, string Right) pair)
        || !table.Index.TryGetValue(pair.Left, out int left) || !table.Index.TryGetValue(pair.Right, out int right)
        || !Equals(row[left], row[right]);

    public static string Suffix(string text, string suffix, int maxLength)
    {
        if (maxLength > 0 && text.Length + suffix.Length > maxLength)
        {
            text = text[..Math.Max(0, maxLength - suffix.Length)];
        }

        return text + suffix;
    }

    /// <summary>Benzersiz metnin n. çeşidi: rakamsa sayı olarak artar, e-postada yerel bölüme eklenir, özet/belirteçse yeniden üretilir.</summary>
    public static string Vary(string text, int n, VolumeColumn column, Random random)
    {
        string trimmed = text.TrimEnd();
        if (trimmed.Length > 0 && trimmed.All(char.IsAsciiDigit))
        {
            string next = (BigInteger.Parse(trimmed, CultureInfo.InvariantCulture) + n).ToString(CultureInfo.InvariantCulture).PadLeft(trimmed.Length, '0');
            return next.Length > trimmed.Length ? next[^trimmed.Length..] : next;
        }

        if (column.Name.EndsWith("Hash", StringComparison.Ordinal) || column.Name == "Sha256" || (trimmed.Length >= 32 && trimmed.All(char.IsAsciiHexDigit)))
        {
            bool upper = trimmed.Any(char.IsAsciiLetterUpper);
            char[] hex = new char[trimmed.Length];
            for (int i = 0; i < hex.Length; i++)
            {
                hex[i] = (upper ? "0123456789ABCDEF" : "0123456789abcdef")[random.Next(16)];
            }

            return new string(hex);
        }

        int at = trimmed.IndexOf('@', StringComparison.Ordinal);
        if (at > 0)
        {
            return Suffix(trimmed[..at], $"+{n}", Math.Max(1, column.MaxLength - (trimmed.Length - at))) + trimmed[at..];
        }

        bool name = column.Name.EndsWith("Name", StringComparison.Ordinal) || column.Name.EndsWith("Title", StringComparison.Ordinal) || column.Name == "Label";
        return Suffix(trimmed, name ? $" ({n})" : $"-{n}", column.MaxLength);
    }
}
