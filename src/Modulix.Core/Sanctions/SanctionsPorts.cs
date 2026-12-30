using Modulix.Core.Contracts.Sanctions;

namespace Modulix.Core.Sanctions;

/// <summary>Liste kaydındaki kimliğin türü. Vergi no eşleşmesi <see cref="TaxNumber"/>, <see cref="NationalId"/> ve <see cref="Registration"/> ile yapılır.</summary>
public enum SanctionsIdentifierType
{
    Other,
    TaxNumber,
    NationalId,
    Registration,
    Passport,
    Imo,
}

public sealed record SanctionsIdentifier(SanctionsIdentifierType Type, string Value);

/// <summary>Ayrıştırılmış liste kaydı. <see cref="ExternalKey"/> kaynak içinde tekildir ve sürümler arasında kararlıdır.</summary>
public sealed record ParsedSanctionsEntry(
    string ExternalKey,
    SanctionsEntryKind Kind,
    string PrimaryName,
    IReadOnlyList<string> Aliases,
    IReadOnlyList<SanctionsIdentifier> Identifiers,
    string? Program);

public sealed record ParsedSanctionsList(DateTimeOffset? PublishedAt, IReadOnlyList<ParsedSanctionsEntry> Entries);

/// <summary>Ayrıştırma hata kodları (<c>SanctionsSources.LastErrorCode</c>).</summary>
public static class SanctionsParseErrors
{
    /// <summary>Bozuk, DTD içeren, boyut sınırını aşan ya da tanınmayan yapıda belge.</summary>
    public const string InvalidFormat = "invalid-format";

    public const string EmptyList = "empty-list";
}

/// <summary>Ayrıştırma sonucu: başarısızlıkta <see cref="List"/> boştur ve mevcut sürüm değiştirilmez.</summary>
public sealed record SanctionsParseResult(ParsedSanctionsList? List, string? ErrorCode)
{
    public static SanctionsParseResult Success(ParsedSanctionsList list) => new(list, null);

    public static SanctionsParseResult Failure(string errorCode) => new(null, errorCode);
}

/// <summary>Kaynak dosyasını indirir (Infrastructure). İndirme veritabanı işlemi dışında yapılır; adres loglanmaz.</summary>
public interface ISanctionsListDownloader
{
    Task<byte[]> DownloadAsync(string url, CancellationToken cancellationToken);
}

/// <summary>Yüklü listelerin eşleme dizini. <see cref="ListStamp"/> güncel sürüm kimlikleri ile algoritma sürümünden oluşur.</summary>
public sealed record SanctionsIndexSnapshot(SanctionsMatcher Matcher, string ListStamp, IReadOnlyList<SanctionsListVersionRef> Versions);

public interface ISanctionsIndexProvider
{
    /// <summary>Hiçbir liste yüklü değilse <c>null</c>.</summary>
    Task<SanctionsIndexSnapshot?> GetAsync(CancellationToken cancellationToken);
}

/// <summary>Taranacak taraf.</summary>
public sealed record SanctionsSubject(Guid PartyId, string Name, string? TaxNumber);

/// <summary>Eşleşmenin inceleme durumu. <see cref="Delisted"/> ve <see cref="Obsolete"/> yalnız bekleyen kayıtların sistemce kapatılmasıdır.</summary>
public enum SanctionsMatchState
{
    Pending,
    Confirmed,
    FalsePositive,

    /// <summary>Bekleyen kayıt listeden çıktı.</summary>
    Delisted,

    /// <summary>Taraf artık eşleşmiyor ya da silindi.</summary>
    Obsolete,
}

/// <summary>Tarama işinin tenant verisi kapısı. Değişiklikleri yalnız bağlama ekler; kaydetmeyi iş zamanlayıcısı yapar.</summary>
public interface ISanctionsScreeningStore
{
    /// <summary>Hiç taranmamış, adı ya da vergi nosu son taramadan farklı ya da liste damgası eski taraflar.</summary>
    Task<IReadOnlyList<SanctionsSubject>> GetPendingAsync(string listStamp, int take, CancellationToken cancellationToken);

    /// <summary>Tarafın eşleşmelerini ve tarama durumunu karar kurallarına göre günceller; incelemeye (yeniden) düşen eşleşme sayısını döner.</summary>
    Task<int> ApplyAsync(
        SanctionsSubject subject, IReadOnlyList<SanctionsCandidate> candidates, SanctionsIndexSnapshot snapshot, CancellationToken cancellationToken);

    /// <summary>Silinmiş tarafların bekleyen eşleşmelerini kapatır; işlenen taraf sayısını döner.</summary>
    Task<int> CloseOrphanedAsync(int take, CancellationToken cancellationToken);
}
