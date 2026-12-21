using Modulix.Core.Contracts.Persistence;

namespace Modulix.Modules.Crm.Domain;

/// <summary>Toplu mükerrer taramasının durumu: Running → Completed | Partial | Failed (ADR-0013 eki, toplu tarama).</summary>
public static class DuplicateScanStatus
{
    public const string Running = "Running";
    public const string Completed = "Completed";
    public const string Partial = "Partial";
    public const string Failed = "Failed";

    public static IReadOnlyList<string> All { get; } = [Running, Completed, Partial, Failed];
}

/// <summary>Bulunan grubun gücü: Exact tam eşleşme kuralından, Possible benzerlik (Similar) koşulu içeren kuraldan gelir.</summary>
public static class DuplicateGroupStrength
{
    public const string Exact = "Exact";
    public const string Possible = "Possible";

    public static IReadOnlyList<string> All { get; } = [Exact, Possible];
}

/// <summary>Toplu mükerrer taramasının sınırları ve saklama süreleri.</summary>
public static class DuplicateScanLimits
{
    /// <summary>Tarama sonuçları bu kadar gün saklanır; günlük temizleme işi daha eskisini siler.</summary>
    public const int RetentionDays = 30;

    /// <summary>Bir kayıt türü için saklanan en çok tarama sayısı (yeni tarama açılırken fazlası silinir).</summary>
    public const int KeepPerType = 10;

    /// <summary>Bir taramada saklanan en çok grup sayısı (Exact önce).</summary>
    public const int MaxGroups = 500;

    /// <summary>Bir grupta saklanan en çok üye sayısı.</summary>
    public const int MaxMembersPerGroup = 20;

    /// <summary>Bu süreden uzun süredir Running olan tarama Failed (zaman aşımı) sayılır.</summary>
    public static readonly TimeSpan RunningTimeout = TimeSpan.FromMinutes(10);
}

/// <summary>
/// Toplu mükerrer taramasının çalışma kaydı (ADR-0013 eki). Tarama kullanıcının isteği içinde senkron çalışır (zamanlanmış iş kullanıcı kimliği
/// taşımaz); kayıt boru hattına girmeyen salt sistem tablosudur. <see cref="StartedByMembershipId"/> modülden <c>platform.Memberships</c>'e
/// yabancı anahtar kurulamadığı için (Core iç türü) yalnızca değer olarak tutulur; sahiplik denetimi serviste yapılır.
/// </summary>
public sealed class DuplicateScan : CrmEntity
{
    public const int EntityTypeMaxLength = 20;
    public const int StatusMaxLength = 20;
    public const int PartialReasonMaxLength = 200;
    public const int RuleSnapshotMaxLength = 4000;

    public string EntityType { get; internal set; } = DuplicateRuleTypes.Company;

    public string Status { get; internal set; } = DuplicateScanStatus.Running;

    public Guid StartedByMembershipId { get; internal set; }

    public DateTimeOffset StartedAt { get; internal set; }

    public DateTimeOffset? FinishedAt { get; internal set; }

    /// <summary>Okunan kayıt sayısı.</summary>
    public int ReadCount { get; internal set; }

    /// <summary>Saklanan grup sayısı.</summary>
    public int GroupCount { get; internal set; }

    /// <summary>Tarama anında yayında olan kuralların özeti (JSON); kural sonradan değişse de sonuç yorumlanabilsin.</summary>
    public string? RuleSnapshot { get; internal set; }

    public bool IsPartial { get; internal set; }

    public string? PartialReason { get; internal set; }
}

/// <summary>
/// Taramada bulunan bir mükerrer grubu: yalnızca kimlikler saklanır, adlar okurken çağıranın kapsamıyla çözülür. Günlük satırıdır (<see cref="IJournalEntity"/>):
/// grup başına denetim kaydı yazılmaz, taramanın kendisi (tür ve sayılar) denetlenir.
/// </summary>
public sealed class DuplicateScanGroup : CrmEntity, IJournalEntity
{
    public const int StrengthMaxLength = 20;

    public Guid ScanId { get; internal set; }

    public int Position { get; internal set; }

    public string Strength { get; internal set; } = DuplicateGroupStrength.Exact;

    /// <summary>Grubu üreten kuralların adları (JSON dizisi).</summary>
    public string RuleNames { get; internal set; } = "[]";

    /// <summary>Üye kayıt kimlikleri (JSON Guid dizisi, en çok <see cref="DuplicateScanLimits.MaxMembersPerGroup"/>).</summary>
    public string MemberIds { get; internal set; } = "[]";
}

/// <summary>
/// "Mükerrer değil" işareti: sıralı kayıt çifti (<see cref="LowId"/> &lt; <see cref="HighId"/>) sonraki taramalarda aynı grupta sayılmaz.
/// Tenant başına çift tektir. Sıra uygulamada <c>Guid.CompareTo</c> ile kurulur (SQL Server uniqueidentifier sırası farklıdır, bu yüzden veritabanında sıra denetimi yoktur).
/// </summary>
public sealed class DuplicateDismissal : CrmEntity
{
    public const int EntityTypeMaxLength = 20;

    public string EntityType { get; internal set; } = DuplicateRuleTypes.Company;

    public Guid LowId { get; internal set; }

    public Guid HighId { get; internal set; }

    public Guid DismissedByMembershipId { get; internal set; }

    /// <summary>İki kayıt kimliğini (küçük, büyük) sıralı çifte çevirir. Çifti yazan ve okuyan her yer bunu kullanır: (A,B) ve (B,A) aynı satırdır.</summary>
    public static (Guid Low, Guid High) Order(Guid a, Guid b) => a.CompareTo(b) <= 0 ? (a, b) : (b, a);
}
