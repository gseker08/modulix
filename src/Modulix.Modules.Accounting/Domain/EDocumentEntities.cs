using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Modules.Accounting.Domain;

/// <summary>
/// Şirketin e-belge ayarı (dilim 7, ADR-0065): e-Fatura/e-Arşiv belgesinde satıcı olarak yer alan bilgiler, seri ön ekleri, varsayılan senaryo ve
/// seçili sağlayıcı. Bir şirketin tek ayarı vardır. Belge numarası sayaçları da bu satırdadır (ön ek + yıl başına); yalnızca gönderim iş akışı,
/// şirket kilidi altında artırır. Sağlayıcının erişim bilgileri (kullanıcı, şifre, anahtar) burada tutulmaz.
/// </summary>
public sealed class EDocumentProfile : AccountingEntity
{
    public const int SellerNameMaxLength = 200;
    public const int TaxOfficeMaxLength = 100;
    public const int AddressMaxLength = 500;
    public const int CityMaxLength = 100;
    public const int AliasMaxLength = 200;
    public const int ProviderMaxLength = 50;

    /// <summary>Satıcı ünvanı (belgede görünen).</summary>
    public string SellerName { get; internal set; } = string.Empty;

    /// <summary>Satıcının VKN'si (10 hane) ya da TCKN'si (11 hane).</summary>
    public string TaxNumber { get; internal set; } = string.Empty;

    public string? TaxOffice { get; internal set; }

    public string Address { get; internal set; } = string.Empty;

    public string District { get; internal set; } = string.Empty;

    public string City { get; internal set; } = string.Empty;

    /// <summary>Şirket e-Fatura mükellefi mi? Değilse yalnızca e-Arşiv düzenlenir.</summary>
    public bool EInvoiceEnabled { get; internal set; }

    /// <summary>e-Fatura gönderici birim etiketi (ör. <c>urn:mail:defaultgb@firma.com.tr</c>); e-Fatura açıkken zorunlu.</summary>
    public string? SenderAlias { get; internal set; }

    /// <summary>e-Fatura belge numarasının 3 karakterlik ön eki.</summary>
    public string InvoicePrefix { get; internal set; } = string.Empty;

    /// <summary>e-Arşiv belge numarasının 3 karakterlik ön eki; e-Fatura ön ekinden farklıdır.</summary>
    public string ArchivePrefix { get; internal set; } = string.Empty;

    /// <summary>e-Fatura varsayılan senaryosu (<see cref="EDocument.Scenarios"/>); gönderimde değiştirilebilir.</summary>
    public string DefaultScenario { get; internal set; } = EDocument.Scenarios.Basic;

    /// <summary>Seçili sağlayıcının adı (ör. "simulation").</summary>
    public string Provider { get; internal set; } = string.Empty;

    public int InvoiceCounterYear { get; internal set; }

    public long InvoiceLastSequence { get; internal set; }

    public int ArchiveCounterYear { get; internal set; }

    public long ArchiveLastSequence { get; internal set; }

    /// <summary>
    /// Sıradaki belge numarasını verir ve sayacı ilerletir. Yıl değişince sayaç 1'den başlar. Çağıran şirket kilidini almış olmalıdır; numara
    /// işlemle birlikte kalıcı olur (işlem geri alınırsa numara da geri döner, seri boşluksuz kalır).
    /// </summary>
    internal string TakeNumber(string kind, int year)
    {
        // Sayaç geri alınmaz: önceki yılın numarası sayaçtan değil, o yılın verilmiş son numarasından bulunur (e-belge deposu).
        if (year < (kind == EDocument.Kinds.EInvoice ? InvoiceCounterYear : ArchiveCounterYear))
        {
            throw new InvalidOperationException("e-belge sayacı önceki yıla geri alınamaz.");
        }

        if (kind == EDocument.Kinds.EInvoice)
        {
            InvoiceLastSequence = InvoiceCounterYear == year ? InvoiceLastSequence + 1 : 1;
            InvoiceCounterYear = year;
            return EDocumentRules.FormatNumber(InvoicePrefix, year, InvoiceLastSequence);
        }

        ArchiveLastSequence = ArchiveCounterYear == year ? ArchiveLastSequence + 1 : 1;
        ArchiveCounterYear = year;
        return EDocumentRules.FormatNumber(ArchivePrefix, year, ArchiveLastSequence);
    }
}

/// <summary>
/// Kesilmiş satış faturasının e-belgesi (e-Fatura ya da e-Arşiv; dilim 7, ADR-0065). Yalnızca gönderim iş akışı oluşturur: ETTN ve belge
/// numarası oluştururken verilir ve bir daha değişmez; UBL-TR içeriği faturanın dondurulmuş verisinden üretilir ve özetiyle saklanır. Durum
/// yalnızca iş akışı ve gönderim işi tarafından, <see cref="EDocumentRules"/> geçişleriyle değişir; her geçiş <see cref="Events"/>'e yazılır.
/// Bir faturanın aynı anda tek etkin e-belgesi olur (reddedilen ya da iptal edilenin yerine yenisi açılabilir).
/// </summary>
public sealed class EDocument : AccountingEntity
{
    public const int NumberLength = 16;
    public const int ErrorMaxLength = 1000;
    public const int ReasonMinLength = 3;
    public const int ReasonMaxLength = 500;
    public const int ProviderReferenceMaxLength = 200;

    public static class Kinds
    {
        public const string EInvoice = "e-invoice";
        public const string EArchive = "e-archive";

        public static IReadOnlyList<string> All { get; } = [EInvoice, EArchive];
    }

    /// <summary>e-Fatura senaryosu; e-Arşiv'de boştur.</summary>
    public static class Scenarios
    {
        /// <summary>TEMELFATURA: alıcı sistem üzerinden reddedemez.</summary>
        public const string Basic = "basic";

        /// <summary>TICARIFATURA: alıcı kabul ya da ret yanıtı verebilir.</summary>
        public const string Commercial = "commercial";

        public static IReadOnlyList<string> All { get; } = [Basic, Commercial];
    }

    public static class Statuses
    {
        /// <summary>Kuyrukta: gönderim işi bekleniyor.</summary>
        public const string Queued = "queued";

        /// <summary>Gönderiliyor: sağlayıcıya gönderim başladı, sonucu henüz kesin değil. Bu durumda kör yeniden gönderim yapılmaz; önce durum sorulur.</summary>
        public const string Sending = "sending";

        /// <summary>Gönderildi: sağlayıcı belgeyi aldı.</summary>
        public const string Sent = "sent";

        /// <summary>GİB'e ulaştı.</summary>
        public const string Delivered = "delivered";

        /// <summary>Kabul edildi (e-Arşiv'de raporlandı).</summary>
        public const string Accepted = "accepted";

        public const string Rejected = "rejected";

        /// <summary>Hata: gönderim başarısız ya da sonuç öğrenilemedi; kullanıcı yeniden dener ya da geri çeker.</summary>
        public const string Failed = "failed";

        public const string Cancelled = "cancelled";

        public static IReadOnlyList<string> All { get; } = [Queued, Sending, Sent, Delivered, Accepted, Rejected, Failed, Cancelled];
    }

    public Guid InvoiceId { get; internal set; }

    /// <summary>Faturanın ön muhasebe numarası (oluşturma anındaki anlık görüntü; listede gösterim).</summary>
    public string? InvoiceNumber { get; internal set; }

    public string Kind { get; internal set; } = Kinds.EArchive;

    public string? Scenario { get; internal set; }

    /// <summary>Evrensel tekil tanımlayıcı (ETTN); sağlayıcıda tekrar göndermeyi önleyen anahtardır.</summary>
    public Guid Ettn { get; internal set; }

    /// <summary>16 haneli belge numarası (ön ek + yıl + 9 hane).</summary>
    public string Number { get; internal set; } = string.Empty;

    public string Status { get; internal set; } = Statuses.Queued;

    public string Provider { get; internal set; } = string.Empty;

    /// <summary>Belge test simülasyonuyla mı üretildi? Doğruysa hiçbir hukuki değeri yoktur.</summary>
    public bool IsSimulation { get; internal set; }

    public string? ProviderReference { get; internal set; }

    public DateOnly IssueDate { get; internal set; }

    public string Currency { get; internal set; } = "TRY";

    public decimal GrossTotal { get; internal set; }

    public string? ReceiverName { get; internal set; }

    public string? ReceiverTaxNumber { get; internal set; }

    /// <summary>e-Fatura alıcısının posta kutusu etiketi; e-Arşiv'de boştur.</summary>
    public string? ReceiverAlias { get; internal set; }

    /// <summary>UBL-TR belgesi (imzasız; imzayı ve GİB'e iletimi sağlayıcı yapar).</summary>
    public string Xml { get; internal set; } = string.Empty;

    /// <summary><see cref="Xml"/> içeriğinin (UTF-8) SHA-256 özeti, onaltılık.</summary>
    public string XmlSha256 { get; internal set; } = string.Empty;

    /// <summary>Sonucu belirsiz kalan gönderim ve durum sorgusu denemeleri; kesin sonuçta sıfırlanır.</summary>
    public int Attempts { get; internal set; }

    public string? LastError { get; internal set; }

    public DateTimeOffset? SentAt { get; internal set; }

    public DateTimeOffset? CompletedAt { get; internal set; }

    public DateTimeOffset? CancelledAt { get; internal set; }

    public Guid? CancelledBy { get; internal set; }

    public string? CancelReason { get; internal set; }

    public List<EDocumentEvent> Events { get; } = [];

    /// <summary>Durumu değiştirir ve geçişi geçmişe yazar. Geçişin geçerliliğini çağıran denetler (<see cref="EDocumentRules.CanMove"/>).</summary>
    internal void MoveTo(string status, string? message, Guid? actorId)
    {
        Events.Add(new EDocumentEvent
        {
            CompanyId = CompanyId,
            EDocumentId = Id,
            FromStatus = Events.Count == 0 && Status == status ? null : Status,
            ToStatus = status,
            Message = Truncate(message),
            ActorId = actorId,
        });
        Status = status;
    }

    internal static string? Truncate(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Length <= ErrorMaxLength ? text : text[..ErrorMaxLength];
}

/// <summary>e-belgenin durum geçmişi satırı. Eklenir, değişmez ve silinmez.</summary>
public sealed class EDocumentEvent : ITenantEntity, ICompanyScoped
{
    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public Guid TenantId { get; private set; }

    public Guid CompanyId { get; internal set; }

    public Guid EDocumentId { get; internal set; }

    /// <summary>Önceki durum; ilk satırda boştur.</summary>
    public string? FromStatus { get; internal set; }

    public string ToStatus { get; internal set; } = string.Empty;

    /// <summary>Sağlayıcının açıklaması, hata metni ya da iptal gerekçesi.</summary>
    public string? Message { get; internal set; }

    public DateTimeOffset OccurredAt { get; internal set; } = DateTimeOffset.UtcNow;

    /// <summary>Geçişi başlatan kullanıcı; gönderim işinin yaptığı geçişte boştur.</summary>
    public Guid? ActorId { get; internal set; }
}
