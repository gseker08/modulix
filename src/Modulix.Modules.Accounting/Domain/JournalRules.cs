using Modulix.Core.Contracts.Localization;

namespace Modulix.Modules.Accounting.Domain;

/// <summary>Yevmiye fişi kuralları (saf; birim testle denetlenir).</summary>
public static class JournalRules
{
    /// <summary>Kesinleştirme: taslak, en az iki satır, her satır tek tarafta pozitif tutar, borç = alacak ve ileri tarih değil.</summary>
    public static (string Field, ServerMessage Message)? CanPost(
        string status, IReadOnlyCollection<(decimal Debit, decimal Credit)> lines, DateOnly entryDate, DateOnly today)
    {
        if (status != JournalEntry.Statuses.Draft)
        {
            return ("status", AccountingMessages.Journal.NotDraft);
        }

        if (lines.Count < 2)
        {
            return ("lines", AccountingMessages.Journal.TooFewLines);
        }

        if (lines.Any(l => !IsOneSided(l.Debit, l.Credit)))
        {
            return ("lines", AccountingMessages.Journal.LineSide);
        }

        decimal debit = lines.Sum(l => l.Debit);
        decimal credit = lines.Sum(l => l.Credit);
        if (debit != credit)
        {
            return ("lines", AccountingMessages.Journal.Unbalanced(debit, credit));
        }

        return entryDate > today ? ("entryDate", AccountingMessages.Journal.DateInFuture) : null;
    }

    /// <summary>Ters kayıt: yalnızca kesinleşmiş (ve kendisi ters kayıt olmayan) fiş, gerekçeyle.</summary>
    public static (string Field, ServerMessage Message)? CanReverse(string status, Guid? reversalOfId, string? reason)
    {
        if (status != JournalEntry.Statuses.Posted)
        {
            return ("status", AccountingMessages.Journal.NotPosted);
        }

        if (reversalOfId is not null)
        {
            return ("status", AccountingMessages.Journal.ReversalNotReversible);
        }

        return string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < JournalEntry.ReasonMinLength || reason.Trim().Length > JournalEntry.ReasonMaxLength
            ? ("reason", AccountingMessages.Journal.ReasonRequired(JournalEntry.ReasonMinLength, JournalEntry.ReasonMaxLength))
            : null;
    }

    /// <summary>Satır tek tarafta mı (borç ya da alacak, ikisi birden değil) ve pozitif mi?</summary>
    public static bool IsOneSided(decimal debit, decimal credit) =>
        debit >= 0m && credit >= 0m && (debit > 0m) != (credit > 0m);
}

/// <summary>
/// Tekdüzen Hesap Planı (TDHP) şablonu: küçük ve orta işletmelerin sık kullandığı ana hesaplar. Şablon yüklenirken şirkette olmayan kodlar eklenir,
/// var olanlara dokunulmaz (tekrar yüklemek güvenlidir). Firma alt hesapları kendisi açar.
/// </summary>
public static class LedgerTemplate
{
    public static IReadOnlyList<(string Code, string Name)> Tdhp { get; } =
    [
        ("100", "Kasa"),
        ("101", "Alınan Çekler"),
        ("102", "Bankalar"),
        ("103", "Verilen Çekler ve Ödeme Emirleri (-)"),
        ("108", "Diğer Hazır Değerler"),
        ("120", "Alıcılar"),
        ("121", "Alacak Senetleri"),
        ("126", "Verilen Depozito ve Teminatlar"),
        ("136", "Diğer Çeşitli Alacaklar"),
        ("150", "İlk Madde ve Malzeme"),
        ("153", "Ticari Mallar"),
        ("159", "Verilen Sipariş Avansları"),
        ("180", "Gelecek Aylara Ait Giderler"),
        ("190", "Devreden KDV"),
        ("191", "İndirilecek KDV"),
        ("193", "Peşin Ödenen Vergiler ve Fonlar"),
        ("195", "İş Avansları"),
        ("196", "Personel Avansları"),
        ("253", "Tesis, Makine ve Cihazlar"),
        ("254", "Taşıtlar"),
        ("255", "Demirbaşlar"),
        ("257", "Birikmiş Amortismanlar (-)"),
        ("300", "Banka Kredileri"),
        ("320", "Satıcılar"),
        ("321", "Borç Senetleri"),
        ("335", "Personele Borçlar"),
        ("336", "Diğer Çeşitli Borçlar"),
        ("340", "Alınan Sipariş Avansları"),
        ("360", "Ödenecek Vergi ve Fonlar"),
        ("361", "Ödenecek Sosyal Güvenlik Kesintileri"),
        ("391", "Hesaplanan KDV"),
        ("500", "Sermaye"),
        ("570", "Geçmiş Yıllar Kârları"),
        ("580", "Geçmiş Yıllar Zararları (-)"),
        ("590", "Dönem Net Kârı"),
        ("591", "Dönem Net Zararı (-)"),
        ("600", "Yurt İçi Satışlar"),
        ("601", "Yurt Dışı Satışlar"),
        ("602", "Diğer Gelirler"),
        ("610", "Satıştan İadeler (-)"),
        ("611", "Satış İskontoları (-)"),
        ("620", "Satılan Mamuller Maliyeti (-)"),
        ("621", "Satılan Ticari Mallar Maliyeti (-)"),
        ("622", "Satılan Hizmet Maliyeti (-)"),
        ("631", "Pazarlama, Satış ve Dağıtım Giderleri (-)"),
        ("632", "Genel Yönetim Giderleri (-)"),
        ("642", "Faiz Gelirleri"),
        ("646", "Kambiyo Kârları"),
        ("649", "Diğer Olağan Gelir ve Kârlar"),
        ("656", "Kambiyo Zararları (-)"),
        ("659", "Diğer Olağan Gider ve Zararlar (-)"),
        ("660", "Kısa Vadeli Borçlanma Giderleri (-)"),
        ("689", "Diğer Olağan Dışı Gider ve Zararlar (-)"),
        ("690", "Dönem Kârı veya Zararı"),
        ("691", "Dönem Kârı Vergi ve Diğer Yasal Yükümlülük Karşılıkları (-)"),
        ("692", "Dönem Net Kârı veya Zararı"),
        ("740", "Hizmet Üretim Maliyeti"),
        ("760", "Pazarlama, Satış ve Dağıtım Giderleri"),
        ("770", "Genel Yönetim Giderleri"),
        ("780", "Finansman Giderleri"),
    ];
}

/// <summary>
/// Otomatik fiş hesap eşlemeleri (firma ayarlarından; boşsa Tekdüzen varsayılanı). Kodlar belgenin şirketinin hesap planında aranır.
/// </summary>
public sealed record JournalMapping(
    string Receivable, string Sales, string SalesTax, string Payable, string Purchase, string PurchaseTax,
    string Cash, string Bank, string Card, string CheckReceived, string CheckGiven, string Other)
{
    public static JournalMapping Default { get; } = new("120", "600", "391", "320", "153", "191", "100", "102", "108", "101", "103", "102");

    /// <summary>Tahsilat ya da ödemenin hazır değer hesabı (yönteme göre; çek tahsilatta alınan, ödemede verilen çektir).</summary>
    public string CashAccountFor(string method, bool disbursement) => method switch
    {
        Payment.Methods.Cash => Cash,
        Payment.Methods.Bank => Bank,
        Payment.Methods.Card => Card,
        Payment.Methods.Check => disbursement ? CheckGiven : CheckReceived,
        _ => Other,
    };
}
