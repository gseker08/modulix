using System.Globalization;

namespace Modulix.Modules.Accounting.Domain;

/// <summary>Gönderim öncesi denetimde bulunan eksik: hangi alan (istek alanı ya da fatura alanı) ve neden.</summary>
public sealed record EDocumentIssue(string Field, string Code, int? Line = null);

/// <summary>Gönderim öncesi denetimin girdisi (faturanın dondurulmuş verisinden).</summary>
public sealed record EDocumentCandidate(
    string InvoiceKind, string InvoiceStatus, string? ReceiverName, string? ReceiverTaxNumber, string Currency, decimal? ExchangeRate,
    IReadOnlyList<decimal> LineTaxRates);

/// <summary>e-belge kuralları (saf; veritabanı ve ağ gerekmez, birim testle denetlenir).</summary>
public static class EDocumentRules
{
    public const int PrefixLength = 3;
    public const int SequenceDigits = 9;
    public const long MaxSequence = 999_999_999;

    public static class IssueCodes
    {
        public const string NotSalesInvoice = "not-sales-invoice";
        public const string NotIssued = "not-issued";
        public const string ReceiverNameMissing = "receiver-name-missing";
        public const string ReceiverTaxNumberInvalid = "receiver-tax-number-invalid";
        public const string ExchangeRateMissing = "exchange-rate-missing";
        public const string ZeroTaxLine = "zero-tax-line";
    }

    private static readonly Dictionary<string, string[]> Moves = new(StringComparer.Ordinal)
    {
        [EDocument.Statuses.Queued] = [EDocument.Statuses.Sending, EDocument.Statuses.Failed, EDocument.Statuses.Cancelled],
        [EDocument.Statuses.Sending] =
        [
            EDocument.Statuses.Sent, EDocument.Statuses.Delivered, EDocument.Statuses.Accepted, EDocument.Statuses.Rejected, EDocument.Statuses.Failed,
            EDocument.Statuses.Queued,
        ],
        [EDocument.Statuses.Sent] = [EDocument.Statuses.Delivered, EDocument.Statuses.Accepted, EDocument.Statuses.Rejected, EDocument.Statuses.Cancelled],
        [EDocument.Statuses.Delivered] = [EDocument.Statuses.Accepted, EDocument.Statuses.Rejected, EDocument.Statuses.Cancelled],
        [EDocument.Statuses.Accepted] = [EDocument.Statuses.Cancelled],
        [EDocument.Statuses.Failed] = [EDocument.Statuses.Sending, EDocument.Statuses.Cancelled],
        [EDocument.Statuses.Rejected] = [],
        [EDocument.Statuses.Cancelled] = [],
    };

    /// <summary>Durum geçişi geçerli mi? Aynı duruma geçiş geçiş değildir.</summary>
    public static bool CanMove(string from, string to) => Moves.TryGetValue(from, out string[]? targets) && targets.Contains(to, StringComparer.Ordinal);

    /// <summary>Etkin belge: reddedilmemiş ve iptal edilmemiş. Etkin belgesi olan faturaya yeni belge açılmaz ve fatura iptal edilemez.</summary>
    public static bool IsActive(string status) => status is not (EDocument.Statuses.Rejected or EDocument.Statuses.Cancelled);

    /// <summary>Gönderim işinin ilgilendiği durumlar: gönderilecek ya da sonucu beklenen belgeler.</summary>
    public static bool IsInFlight(string status) =>
        status is EDocument.Statuses.Queued or EDocument.Statuses.Sending or EDocument.Statuses.Sent or EDocument.Statuses.Delivered;

    /// <summary>Sağlayıcıya ulaşmış sayılan durumlar: geri çekilemez, yalnızca (e-Arşiv ise) sağlayıcıda iptal edilir.</summary>
    public static bool HasReachedProvider(string status) =>
        status is EDocument.Statuses.Sent or EDocument.Statuses.Delivered or EDocument.Statuses.Accepted;

    /// <summary>Ön ek 3 karakterdir; yalnızca büyük harf (A-Z) ve rakam içerir.</summary>
    public static bool IsValidPrefix(string? prefix) =>
        prefix is { Length: PrefixLength } && prefix.All(c => c is (>= 'A' and <= 'Z') or (>= '0' and <= '9'));

    /// <summary>16 haneli belge numarası: ön ek + yıl + 9 haneli sıra.</summary>
    public static string FormatNumber(string prefix, int year, long sequence)
    {
        if (!IsValidPrefix(prefix))
        {
            throw new ArgumentException("Ön ek 3 karakter (A-Z, 0-9) olmalı.", nameof(prefix));
        }

        if (year is < 2000 or > 9999 || sequence is < 1 or > MaxSequence)
        {
            throw new ArgumentOutOfRangeException(nameof(sequence), "Belge numarası yılı ya da sırası aralık dışında.");
        }

        return prefix + year.ToString("D4", CultureInfo.InvariantCulture) + sequence.ToString("D9", CultureInfo.InvariantCulture);
    }

    /// <summary>VKN (10 hane) ya da TCKN (11 hane): yalnızca rakam. Sağlama basamağı denetlenmez (sağlayıcı denetler).</summary>
    public static bool IsTaxNumber(string? value) => value is { Length: 10 or 11 } && value.All(c => c is >= '0' and <= '9');

    /// <summary>10 haneli numara VKN'dir (tüzel kişi); 11 haneli TCKN'dir (gerçek kişi).</summary>
    public static bool IsPersonTaxNumber(string value) => value.Length == 11;

    /// <summary>Belge türü: satıcı e-Fatura mükellefi ve alıcı da kayıtlıysa e-Fatura, değilse e-Arşiv.</summary>
    public static string KindFor(bool sellerEInvoiceEnabled, bool receiverIsEInvoiceUser) =>
        sellerEInvoiceEnabled && receiverIsEInvoiceUser ? EDocument.Kinds.EInvoice : EDocument.Kinds.EArchive;

    /// <summary>UBL-TR <c>ProfileID</c> değeri.</summary>
    public static string ProfileId(string kind, string? scenario) =>
        kind == EDocument.Kinds.EArchive ? "EARSIVFATURA" : scenario == EDocument.Scenarios.Commercial ? "TICARIFATURA" : "TEMELFATURA";

    /// <summary>
    /// Fatura e-belgeye çevrilebilir mi? Yalnızca kesilmiş satış faturası; alıcının ünvanı ve geçerli VKN/TCKN'si olmalı; dövizli belgede kur
    /// olmalı; KDV'si %0 olan kalem gönderilemez (istisna kodu sonraki dilim).
    /// </summary>
    public static IReadOnlyList<EDocumentIssue> Check(EDocumentCandidate candidate)
    {
        List<EDocumentIssue> issues = [];
        if (candidate.InvoiceKind != Invoice.Kinds.Sales)
        {
            issues.Add(new EDocumentIssue("invoiceId", IssueCodes.NotSalesInvoice));
            return issues;
        }

        if (candidate.InvoiceStatus != Invoice.Statuses.Issued)
        {
            issues.Add(new EDocumentIssue("invoiceId", IssueCodes.NotIssued));
            return issues;
        }

        if (string.IsNullOrWhiteSpace(candidate.ReceiverName))
        {
            issues.Add(new EDocumentIssue("accountName", IssueCodes.ReceiverNameMissing));
        }

        if (!IsTaxNumber(candidate.ReceiverTaxNumber))
        {
            issues.Add(new EDocumentIssue("taxNumber", IssueCodes.ReceiverTaxNumberInvalid));
        }

        if (candidate.Currency != "TRY" && candidate.ExchangeRate is not > 0m)
        {
            issues.Add(new EDocumentIssue("exchangeRate", IssueCodes.ExchangeRateMissing));
        }

        for (int i = 0; i < candidate.LineTaxRates.Count; i++)
        {
            if (candidate.LineTaxRates[i] <= 0m)
            {
                issues.Add(new EDocumentIssue("lines", IssueCodes.ZeroTaxLine, i + 1));
            }
        }

        return issues;
    }
}
