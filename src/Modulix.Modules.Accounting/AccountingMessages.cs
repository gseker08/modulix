using Modulix.Core.Contracts.Localization;

namespace Modulix.Modules.Accounting;

/// <summary>
/// Muhasebe modülünün sunucu iletileri (ADR-0034 §6). Anahtarlar <c>accounting.server.*</c>; Türkçe metin <c>tr.json</c>'daki kalıpla aynıdır
/// (birim testle denetlenir) ve HTTP sınırında isteğin diline çevrilir. Ortak iletiler <see cref="ServerMessages"/>'tadır.
/// </summary>
internal static class AccountingMessages
{
    /// <summary>Kayıt alanı biçimi.</summary>
    public static class Field
    {
        public static ServerMessage MaxDecimals(int scale) =>
            ServerMessage.Of("accounting.server.field.max-decimals", "En fazla {0} ondalık basamak girilebilir.", scale);
    }

    /// <summary>Siparişten fatura (dilim 5).</summary>
    public static class OrderBilling
    {
        public static ServerMessage SourceOrderChanged =>
            ServerMessage.Of("accounting.server.order-billing.source-order-changed", "Kaynak sipariş iptal edilmiş ya da miktarı azalmış; fatura kesilemez.");

        public static ServerMessage LedgerMismatch =>
            ServerMessage.Of("accounting.server.order-billing.ledger-mismatch", "Sipariş faturalama kaydı bu faturayla tutarsız; işlem yapılmadı. Sistem yöneticinize bildirin.");

        public static ServerMessage ReturnCancelExceeds =>
            ServerMessage.Of("accounting.server.order-billing.return-cancel-exceeds", "İade edilen miktar yeniden faturalanmış ya da sipariş azaltılmış veya iptal edilmiş; iade iptal edilemez.");

        public static ServerMessage OrdersUnavailable =>
            ServerMessage.Of("accounting.server.order-billing.orders-unavailable", "Siparişler modülü kapalı ya da kullanılamıyor; siparişten fatura oluşturulamaz.");

        public static ServerMessage AccountNotFound(string currency) =>
            ServerMessage.Of("accounting.server.order-billing.account-not-found", "Siparişin firması için bu şirkette {0} cari hesabı yok; önce {0} cari açın.", currency);

        public static ServerMessage NoRate(string currency) =>
            ServerMessage.Of("accounting.server.order-billing.no-rate", "{0} için fatura tarihine uygun kur yok; taslak oluşur ama kur girilmeden kesilemez.", currency);

        public static ServerMessage NoBillableLines =>
            ServerMessage.Of("accounting.server.order-billing.no-billable-lines", "Faturalanacak kalan sipariş kalemi yok.");

        public static ServerMessage LineUnknown =>
            ServerMessage.Of("accounting.server.order-billing.line-unknown", "Sipariş kalemi bulunamadı ya da faturalanamaz.");

        public static ServerMessage LineDuplicate =>
            ServerMessage.Of("accounting.server.order-billing.line-duplicate", "Aynı sipariş kalemi bir kez yer alabilir.");

        public static ServerMessage QuantityExceeds(decimal remaining) =>
            ServerMessage.Of("accounting.server.order-billing.quantity-exceeds", "Miktar kalemin kalan faturalanabilir miktarını ({0}) aşıyor.", remaining);

        public static ServerMessage DeliveredExceeds(decimal remaining) =>
            ServerMessage.Of("accounting.server.order-billing.delivered-exceeds", "Miktar kalemin teslim edilmiş ve faturalanmamış miktarını ({0}) aşıyor.", remaining);

        public static ServerMessage NothingDelivered =>
            ServerMessage.Of("accounting.server.order-billing.nothing-delivered", "Teslim edilmiş ve faturalanmamış miktar yok.");

        public static ServerMessage DeliveredNotReached =>
            ServerMessage.Of("accounting.server.order-billing.delivered-not-reached", "Faturalanan miktar (diğer taslaklar dahil) teslim edilen miktarı aşıyor; fatura kesilemez.");

        public static ServerMessage OtherCompany =>
            ServerMessage.Of("accounting.server.order-billing.other-company", "Bu sipariş başka bir şirkette faturalanmış; kalanı da aynı şirkette faturalayın.");

        public static ServerMessage SourceLineForged =>
            ServerMessage.Of("accounting.server.order-billing.source-line-forged", "Kalemin kaynak sipariş kalemi sonradan eklenemez ya da değiştirilemez.");

        public static ServerMessage AccountLocked =>
            ServerMessage.Of("accounting.server.order-billing.account-locked", "Siparişten oluşan taslakta cari hesap değiştirilemez.");

        public static ServerMessage CompanyLocked =>
            ServerMessage.Of("accounting.server.order-billing.company-locked", "Siparişten oluşan taslakta şirket değiştirilemez.");

        public static ServerMessage PriceRounded =>
            ServerMessage.Of("accounting.server.order-billing.price-rounded", "Birim fiyat 4 ondalığa yuvarlandı; fatura tutarı sipariş tutarından kuruş farkla ayrılabilir.");
    }

    /// <summary>Cari hesaplar.</summary>
    public static class Account
    {
        public static ServerMessage NotFound =>
            ServerMessage.Of("accounting.server.account.not-found", "Cari hesap bulunamadı.");

        public static ServerMessage PartyNotFound =>
            ServerMessage.Of("accounting.server.account.party-not-found", "Firma bulunamadı.");

        public static ServerMessage PartyTaken(string currency) =>
            ServerMessage.Of("accounting.server.account.party-taken", "Bu firmanın bu şirkette zaten {0} cari hesabı var.", currency);

        public static ServerMessage CodeTaken =>
            ServerMessage.Of("accounting.server.account.code-taken", "Bu cari kodu başka bir cari hesapta kullanılıyor.");

        public static ServerMessage RoleRequired =>
            ServerMessage.Of("accounting.server.account.role-required", "Cari hesap müşteri, tedarikçi ya da ikisi birden olmalı.");

        public static ServerMessage CurrencyLocked =>
            ServerMessage.Of("accounting.server.account.currency-locked", "Faturası olan cari hesabın para birimi değiştirilemez.");

        public static ServerMessage NoDelete =>
            ServerMessage.Of("accounting.server.account.no-delete", "Faturası olan cari hesap silinmez; kullanılmayan cariyi \"Pasif\" yapın.");

        public static ServerMessage HasPaymentsNoDelete =>
            ServerMessage.Of("accounting.server.account.has-payments-no-delete", "Tahsilatı ya da ödemesi olan cari hesap silinmez; kullanılmayan cariyi \"Pasif\" yapın.");

        public static ServerMessage HasJournalNoDelete =>
            ServerMessage.Of("accounting.server.account.has-journal-no-delete", "Yevmiye fişinde kullanılmış cari hesap silinmez; kullanılmayan cariyi \"Pasif\" yapın.");
    }

    /// <summary>Faturalar.</summary>
    public static class Invoice
    {
        public static ServerMessage NotFound =>
            ServerMessage.Of("accounting.server.invoice.not-found", "Fatura bulunamadı.");

        public static ServerMessage AccountPassive =>
            ServerMessage.Of("accounting.server.invoice.account-passive", "Pasif cari hesaba fatura kesilemez.");

        public static ServerMessage AccountNotCustomer =>
            ServerMessage.Of("accounting.server.invoice.account-not-customer", "Satış faturası yalnızca müşteri olarak işaretli cariye kesilir.");

        public static ServerMessage AccountNotSupplier =>
            ServerMessage.Of("accounting.server.invoice.account-not-supplier", "Alış faturası yalnızca tedarikçi olarak işaretli cariye girilir.");

        public static ServerMessage AccountOtherCompany =>
            ServerMessage.Of("accounting.server.invoice.account-other-company", "Cari hesap faturanın şirketine ait değil.");

        public static ServerMessage Locked =>
            ServerMessage.Of("accounting.server.invoice.locked", "Kesilmiş ya da iptal edilmiş fatura değiştirilemez ve silinemez; yanlış faturayı iptal edin.");

        public static ServerMessage NotDraft =>
            ServerMessage.Of("accounting.server.invoice.not-draft", "Yalnızca taslak fatura kesilebilir.");

        public static ServerMessage NoLines =>
            ServerMessage.Of("accounting.server.invoice.no-lines", "Kalemi olmayan fatura kesilemez.");

        public static ServerMessage TooManyLines(int max) =>
            ServerMessage.Of("accounting.server.invoice.too-many-lines", "Bir faturada en fazla {0} kalem olabilir.", max);

        public static ServerMessage DateInFuture =>
            ServerMessage.Of("accounting.server.invoice.date-in-future", "İleri tarihli fatura kesilemez.");

        public static ServerMessage DateOtherYear =>
            ServerMessage.Of("accounting.server.invoice.date-other-year", "Fatura tarihi bu yılın içinde olmalı; numara serisi yıllıktır.");

        public static ServerMessage DueBeforeInvoice =>
            ServerMessage.Of("accounting.server.invoice.due-before-invoice", "Vade tarihi fatura tarihinden önce olamaz.");

        public static ServerMessage SupplierDocumentRequired =>
            ServerMessage.Of("accounting.server.invoice.supplier-document-required", "Alış faturasında tedarikçinin belge numarası zorunludur.");

        public static ServerMessage SupplierDocumentTaken =>
            ServerMessage.Of("accounting.server.invoice.supplier-document-taken", "Bu tedarikçinin aynı numaralı faturası zaten kayıtlı.");

        public static ServerMessage NoExchangeRate(string currency) =>
            ServerMessage.Of("accounting.server.invoice.no-exchange-rate", "{0} için fatura tarihine uygun kur bulunamadı; önce kuru girin.", currency);

        public static ServerMessage DraftNotCancellable =>
            ServerMessage.Of("accounting.server.invoice.draft-not-cancellable", "Taslak fatura iptal edilmez; gerekmiyorsa silin.");

        public static ServerMessage AlreadyCancelled =>
            ServerMessage.Of("accounting.server.invoice.already-cancelled", "Fatura zaten iptal edilmiş.");

        public static ServerMessage ReasonLength(int min, int max) =>
            ServerMessage.Of("accounting.server.invoice.reason-length", "İptal gerekçesi {0}–{1} karakter olmalı.", min, max);

        public static ServerMessage HasPayments =>
            ServerMessage.Of("accounting.server.invoice.has-payments", "Tahsilatı ya da ödemesi eşlenmiş fatura iptal edilemez; önce eşlenen tahsilatı/ödemeyi iptal edin.");

        public static ServerMessage HasReturns =>
            ServerMessage.Of("accounting.server.invoice.has-returns", "Kesilmiş iadesi olan fatura iptal edilemez; önce iadeyi iptal edin.");

        public static ServerMessage OriginalNotFound =>
            ServerMessage.Of("accounting.server.invoice.original-not-found", "Asıl fatura bulunamadı.");

        public static ServerMessage OriginalNotIssued =>
            ServerMessage.Of("accounting.server.invoice.original-not-issued", "İade yalnızca kesilmiş (kesinleşmiş) faturadan açılır.");

        public static ServerMessage ReturnOtherCompany =>
            ServerMessage.Of("accounting.server.invoice.return-other-company", "İade, asıl faturanın şirketinde açılır.");

        public static ServerMessage ReturnDateBeforeOriginal =>
            ServerMessage.Of("accounting.server.invoice.return-date-before-original", "İade tarihi asıl fatura tarihinden önce olamaz.");

        public static ServerMessage ReturnLineUnknown =>
            ServerMessage.Of("accounting.server.invoice.return-line-unknown", "İade kalemi asıl faturanın bir kalemine bağlı olmalı.");

        public static ServerMessage ReturnLineDuplicate =>
            ServerMessage.Of("accounting.server.invoice.return-line-duplicate", "Asıl faturanın aynı kalemi iadede bir kez yer alabilir.");

        public static ServerMessage ReturnQuantityExceeds(decimal remaining) =>
            ServerMessage.Of("accounting.server.invoice.return-quantity-exceeds", "İade miktarı kalem için iade edilebilir kalan miktarı ({0}) aşıyor.", remaining);

        public static ServerMessage ReturnHasRefunds =>
            ServerMessage.Of("accounting.server.invoice.return-has-refunds", "Para iadesi yapılmış iade faturası iptal edilemez; önce para iadesini iptal edin.");

        public static ServerMessage ReturnSiblingRefunded =>
            ServerMessage.Of("accounting.server.invoice.return-sibling-refunded", "Aynı faturanın diğer iadelerinden yapılan para iadesi bu iadeye dayanıyor; önce para iadesini iptal edin.");

        public static ServerMessage ReturnAmountMismatch =>
            ServerMessage.Of("accounting.server.invoice.return-amount-mismatch", "Asıl faturanın iade edilen tutarı bu iadeyle tutarsız; işlem yapılmadı. Sistem yöneticinize bildirin.");

        public static ServerMessage ReturnExceedsOriginal =>
            ServerMessage.Of("accounting.server.invoice.return-exceeds-original", "Kesilmiş iadelerin toplamı asıl faturanın genel toplamını aşıyor.");

        public static ServerMessage CustomerDocumentRequired =>
            ServerMessage.Of("accounting.server.invoice.customer-document-required", "Satıştan iadede müşterinin belge numarası zorunludur.");

        public static ServerMessage CustomerDocumentTaken =>
            ServerMessage.Of("accounting.server.invoice.customer-document-taken", "Bu müşterinin aynı numaralı iade belgesi zaten kayıtlı.");

        public static ServerMessage ReturnLineFormat =>
            ServerMessage.Of("accounting.server.invoice.return-line-format", "İade kalemleri bir liste olmalı; her kalem asıl kalem kimliği (originalLineId) ve miktar taşır.");

        public static ServerMessage RiskLimitExceeded =>
            ServerMessage.Of("accounting.server.invoice.risk-limit-exceeded", "Bu faturayla carinin açık satış faturaları risk limitini aşıyor.");
    }

    /// <summary>Fatura kalemleri.</summary>
    public static class Line
    {
        public static ServerMessage Format =>
            ServerMessage.Of("accounting.server.line.format", "Kalemler bir liste olmalı; her kalem ad, miktar ve birim fiyat taşır.");

        public static ServerMessage NameRequired =>
            ServerMessage.Of("accounting.server.line.name-required", "Kalem adı zorunludur.");

        public static ServerMessage Quantity =>
            ServerMessage.Of("accounting.server.line.quantity", "Miktar sıfırdan büyük olmalı (en çok 4 ondalık).");

        public static ServerMessage UnitPrice =>
            ServerMessage.Of("accounting.server.line.unit-price", "Birim fiyat sıfır ya da pozitif olmalı (en çok 4 ondalık).");

        public static ServerMessage Discount =>
            ServerMessage.Of("accounting.server.line.discount", "İskonto yüzdesi 0 ile 100 arasında olmalı (en çok 2 ondalık).");

        public static ServerMessage TaxRate =>
            ServerMessage.Of("accounting.server.line.tax-rate", "KDV oranı 0, 1, 10 ya da 20 olmalı.");
    }

    /// <summary>Tahsilat ve ödemeler.</summary>
    public static class Payment
    {
        public static ServerMessage AccountPassive =>
            ServerMessage.Of("accounting.server.payment.account-passive", "Pasif cari hesaba tahsilat ya da ödeme girilemez.");

        public static ServerMessage AccountNotCustomer =>
            ServerMessage.Of("accounting.server.payment.account-not-customer", "Tahsilat yalnızca müşteri olarak işaretli cariden alınır.");

        public static ServerMessage AccountNotSupplier =>
            ServerMessage.Of("accounting.server.payment.account-not-supplier", "Ödeme yalnızca tedarikçi olarak işaretli cariye yapılır.");

        public static ServerMessage AccountOtherCompany =>
            ServerMessage.Of("accounting.server.payment.account-other-company", "Cari hesap kaydın şirketine ait değil.");

        public static ServerMessage DateInFuture =>
            ServerMessage.Of("accounting.server.payment.date-in-future", "İleri tarihli tahsilat ya da ödeme girilemez.");

        public static ServerMessage Locked =>
            ServerMessage.Of("accounting.server.payment.locked", "Kaydedilmiş tahsilat/ödemenin yalnızca referansı, notu ve sorumlusu değişir; yanlış kaydı iptal edip yeniden girin.");

        public static ServerMessage CancelledLocked =>
            ServerMessage.Of("accounting.server.payment.cancelled-locked", "İptal edilmiş tahsilat ya da ödeme değiştirilemez.");

        public static ServerMessage NoDelete =>
            ServerMessage.Of("accounting.server.payment.no-delete", "Tahsilat ve ödeme silinmez; yanlış kaydı gerekçeyle iptal edin.");

        public static ServerMessage AlreadyCancelled =>
            ServerMessage.Of("accounting.server.payment.already-cancelled", "Kayıt zaten iptal edilmiş.");

        public static ServerMessage ReasonLength(int min, int max) =>
            ServerMessage.Of("accounting.server.payment.reason-length", "İptal gerekçesi {0}–{1} karakter olmalı.", min, max);

        public static ServerMessage AllocationFormat =>
            ServerMessage.Of("accounting.server.payment.allocation-format", "Eşlemeler bir liste olmalı; her eşleme fatura ve sıfırdan büyük tutar taşır (en çok 2 ondalık).");

        public static ServerMessage TooManyAllocations(int max) =>
            ServerMessage.Of("accounting.server.payment.too-many-allocations", "Bir kayıtta en fazla {0} fatura eşlenebilir.", max);

        public static ServerMessage AllocationDuplicate =>
            ServerMessage.Of("accounting.server.payment.allocation-duplicate", "Aynı fatura birden fazla kez eşlenemez.");

        public static ServerMessage AllocationInvoiceInvalid =>
            ServerMessage.Of("accounting.server.payment.allocation-invoice-invalid", "Eşlenen fatura bulunamadı ya da bu cariye ait kesilmiş, uygun türde bir fatura değil.");

        public static ServerMessage AllocationCurrency =>
            ServerMessage.Of("accounting.server.payment.allocation-currency", "Eşlenen faturanın para birimi tahsilat/ödemeninkiyle aynı olmalı.");

        public static ServerMessage AllocationExceedsInvoice =>
            ServerMessage.Of("accounting.server.payment.allocation-exceeds-invoice", "Eşlenen tutar faturanın açık tutarını aşıyor.");

        public static ServerMessage AllocationExceedsAmount =>
            ServerMessage.Of("accounting.server.payment.allocation-exceeds-amount", "Eşlenen tutarların toplamı kaydın tutarını aşıyor.");

        public static ServerMessage RefundAllocationRequired =>
            ServerMessage.Of("accounting.server.payment.refund-allocation-required", "Para iadesi en az bir iade faturasına bağlanmalı.");

        public static ServerMessage RefundAllocationMismatch =>
            ServerMessage.Of("accounting.server.payment.refund-allocation-mismatch", "İadelere bağlanan tutarların toplamı para iadesi tutarına eşit olmalı.");

        public static ServerMessage RefundReturnInvalid =>
            ServerMessage.Of("accounting.server.payment.refund-return-invalid", "Bağlanan iade bulunamadı ya da bu cariye ait kesilmiş, uygun türde bir iade faturası değil.");

        public static ServerMessage RefundExceeds =>
            ServerMessage.Of("accounting.server.payment.refund-exceeds", "Tutar bu iadeden geri ödenebilecek tutarı aşıyor.");

        public static ServerMessage RefundBeforeReturn =>
            ServerMessage.Of("accounting.server.payment.refund-before-return", "Para iadesinin tarihi iade faturasının tarihinden önce olamaz.");

        public static ServerMessage RefundDependsOnPayment =>
            ServerMessage.Of("accounting.server.payment.refund-depends-on-payment", "Bu kayda dayanan para iadesi var; önce para iadesini iptal edin.");
    }

    /// <summary>Hesap planı (dilim 3).</summary>
    public static class Ledger
    {
        public static ServerMessage CodeFormat =>
            ServerMessage.Of("accounting.server.ledger.code-format", "Hesap kodu üç haneli ana hesapla başlar; alt düzeyler noktayla ayrılır (ör. 120 ya da 120.01).");

        public static ServerMessage CodeTaken =>
            ServerMessage.Of("accounting.server.ledger.code-taken", "Bu hesap kodu bu şirketin hesap planında zaten var.");

        public static ServerMessage InUseNoDelete =>
            ServerMessage.Of("accounting.server.ledger.in-use-no-delete", "Fişte kullanılmış hesap silinmez; kullanılmayan hesabı \"Pasif\" yapın.");
    }

    /// <summary>Yevmiye fişleri (dilim 3).</summary>
    /// <summary>Dönem sonu kur değerlemesi.</summary>
    public static class FxRevaluation
    {
        public static ServerMessage DateNotPast =>
            ServerMessage.Of("accounting.server.fx-revaluation.date-not-past", "Değerleme tarihi zorunludur ve bugünden önce olmalı.");

        public static ServerMessage RateRequired(string currency) =>
            ServerMessage.Of("accounting.server.fx-revaluation.rate-required", "{0} için sıfırdan büyük bir kur girin (en çok 8 ondalık).", currency);

        public static ServerMessage AccountMissing(string codes) =>
            ServerMessage.Of("accounting.server.fx-revaluation.account-missing", "Değerleme için {0} kodlu hesap şirketin hesap planında yok, pasif ya da grup hesabı. Hesabı açın ya da hesap eşlemesini değiştirin.", codes);

        public static ServerMessage NoDifference =>
            ServerMessage.Of("accounting.server.fx-revaluation.no-difference", "Değerlenecek kur farkı yok; fiş yazılmadı.");

        public static ServerMessage AlreadyExists =>
            ServerMessage.Of("accounting.server.fx-revaluation.already-exists", "Bu tarih için etkin bir kur değerlemesi var; önce iptal edin.");

        public static ServerMessage AlreadyCancelled =>
            ServerMessage.Of("accounting.server.fx-revaluation.already-cancelled", "Kur değerlemesi zaten iptal edilmiş.");

        public static ServerMessage ManualReverse =>
            ServerMessage.Of("accounting.server.fx-revaluation.manual-reverse", "Kur değerlemesi fişinin ters kaydı elle alınmaz; değerlemeyi iptal edin.");
    }

    public static class Journal
    {
        public static ServerMessage NotDraft =>
            ServerMessage.Of("accounting.server.journal.not-draft", "Yalnızca taslak fiş kesinleştirilebilir.");

        public static ServerMessage NotPosted =>
            ServerMessage.Of("accounting.server.journal.not-posted", "Yalnızca kesinleşmiş fişin ters kaydı alınabilir.");

        public static ServerMessage ReversalNotReversible =>
            ServerMessage.Of("accounting.server.journal.reversal-not-reversible", "Ters kayıt fişinin ters kaydı alınmaz.");

        public static ServerMessage Locked =>
            ServerMessage.Of("accounting.server.journal.locked", "Kesinleşmiş fiş değiştirilemez ve silinemez; yanlış fişin ters kaydını alın.");

        public static ServerMessage TooFewLines =>
            ServerMessage.Of("accounting.server.journal.too-few-lines", "Fişte en az iki satır olmalı.");

        public static ServerMessage TooManyLines(int max) =>
            ServerMessage.Of("accounting.server.journal.too-many-lines", "Bir fişte en fazla {0} satır olabilir.", max);

        public static ServerMessage LineSide =>
            ServerMessage.Of("accounting.server.journal.line-side", "Her satırda yalnızca borç ya da yalnızca alacak tutarı olmalı.");

        public static ServerMessage LineFormat =>
            ServerMessage.Of("accounting.server.journal.line-format", "Fiş satırları bir liste olmalı; her satır hesap ve borç ya da alacak tutarı taşır (en çok 2 ondalık).");

        public static ServerMessage LineAccountInvalid =>
            ServerMessage.Of("accounting.server.journal.line-account-invalid", "Satırdaki hesap bu şirketin hesap planında yok.");

        public static ServerMessage LineAccountNotPostable =>
            ServerMessage.Of("accounting.server.journal.line-account-not-postable", "Satırdaki hesap pasif ya da hareket görmeyen bir grup hesabı.");

        public static ServerMessage LineCariInvalid =>
            ServerMessage.Of("accounting.server.journal.line-cari-invalid", "Satırdaki cari hesap bu şirkete ait değil.");

        public static ServerMessage Unbalanced(decimal debit, decimal credit) =>
            ServerMessage.Of("accounting.server.journal.unbalanced", "Borç ({0}) ve alacak ({1}) toplamı eşit olmalı.", debit, credit);

        public static ServerMessage DateInFuture =>
            ServerMessage.Of("accounting.server.journal.date-in-future", "İleri tarihli fiş kesinleştirilemez.");

        public static ServerMessage ReasonRequired(int min, int max) =>
            ServerMessage.Of("accounting.server.journal.reason-required", "Ters kayıt gerekçesi {0}–{1} karakter olmalı.", min, max);

        public static ServerMessage AutoAccountMissing(string code) =>
            ServerMessage.Of("accounting.server.journal.auto-account-missing", "Otomatik fiş için {0} kodlu hesap şirketin hesap planında yok, pasif ya da grup hesabı. Hesabı açın ya da hesap eşlemesini değiştirin.", code);

        public static ServerMessage AutoNoExchangeRate(string currency) =>
            ServerMessage.Of("accounting.server.journal.auto-no-exchange-rate", "Otomatik fiş için {0} kuru bulunamadı; önce kur girin.", currency);

        public static ServerMessage ExpenseSkippedModule =>
            ServerMessage.Of("accounting.server.journal.expense-skipped-module", "Muhasebe modülü kapalı ya da salt okunur.");

        public static ServerMessage ExpenseSkippedLedgerClosed =>
            ServerMessage.Of("accounting.server.journal.expense-skipped-ledger-closed", "Genel muhasebe bölümü kapalı.");

        public static ServerMessage ExpenseSkippedAutoPostOff =>
            ServerMessage.Of("accounting.server.journal.expense-skipped-auto-post-off", "Otomatik yevmiye fişi ayarı kapalı.");

        public static ServerMessage ExpenseSkippedSourceOff =>
            ServerMessage.Of("accounting.server.journal.expense-skipped-source-off", "Bu masraf türü için fiş ayarı kapalı.");

        public static ServerMessage ExpenseSkippedCurrency =>
            ServerMessage.Of("accounting.server.journal.expense-skipped-currency", "Yalnızca TRY tutarlar için fiş yazılır.");

        public static ServerMessage ExpenseSkippedZero =>
            ServerMessage.Of("accounting.server.journal.expense-skipped-zero", "Tutar olmadığı için fiş yazılmadı.");

        public static ServerMessage ExpenseSkippedNoChart =>
            ServerMessage.Of("accounting.server.journal.expense-skipped-no-chart", "Şirkette hesap planı yüklü değil.");

        public static ServerMessage ExpenseSkippedNoCompany =>
            ServerMessage.Of("accounting.server.journal.expense-skipped-no-company", "Fişin yazılacağı şirket belirlenemedi. Muhasebe ayarlarından masraf fişi şirketini seçin.");

        public static ServerMessage ExpenseSkippedNoPrior =>
            ServerMessage.Of("accounting.server.journal.expense-skipped-no-prior", "Kayıt için daha önce fiş yazılmadığından yeni fiş yazılmadı.");

        public static ServerMessage ExpenseNothingToReverse =>
            ServerMessage.Of("accounting.server.journal.expense-nothing-to-reverse", "Kayıt için ters kaydı alınacak fiş yok.");

        public static ServerMessage ExpenseReplaced =>
            ServerMessage.Of("accounting.server.journal.expense-replaced", "Masraf kaydı değişti.");

        public static ServerMessage ExpenseAmountInvalid =>
            ServerMessage.Of("accounting.server.journal.expense-amount-invalid", "Masraf fişi yazılamadı: tutar ya da KDV geçersiz.");

        public static ServerMessage ExpensePaymentDescription =>
            ServerMessage.Of("accounting.server.journal.expense-payment-description", "Masraf ödemesi");

        public static ServerMessage ExpenseSkippedNoAccrual =>
            ServerMessage.Of("accounting.server.journal.expense-skipped-no-accrual", "Masrafın tahakkuk fişi olmadığından ödeme fişi yazılmadı.");

        public static ServerMessage PayrollDescription =>
            ServerMessage.Of("accounting.server.journal.payroll-description", "Bordro tahakkuku");

        public static ServerMessage PayrollSkippedModule =>
            ServerMessage.Of("accounting.server.journal.payroll-skipped-module", "Muhasebe modülü kapalı ya da salt okunur.");

        public static ServerMessage PayrollSkippedLedgerClosed =>
            ServerMessage.Of("accounting.server.journal.payroll-skipped-ledger-closed", "Genel muhasebe bölümü kapalı.");

        public static ServerMessage PayrollSkippedAutoPostOff =>
            ServerMessage.Of("accounting.server.journal.payroll-skipped-auto-post-off", "Otomatik yevmiye fişi ayarı kapalı.");

        public static ServerMessage PayrollSkippedNoChart =>
            ServerMessage.Of("accounting.server.journal.payroll-skipped-no-chart", "Şirkette hesap planı yüklü değil.");

        public static ServerMessage PayrollSkippedZero =>
            ServerMessage.Of("accounting.server.journal.payroll-skipped-zero", "Dönemin tutarı sıfır olduğu için fiş yazılmadı.");

        public static ServerMessage PayrollNothingToReverse =>
            ServerMessage.Of("accounting.server.journal.payroll-nothing-to-reverse", "Dönem için ters kaydı alınacak fiş yok.");
    }
}
