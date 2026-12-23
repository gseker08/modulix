using Modulix.Core.Contracts.Modules;

namespace Modulix.Modules.Accounting;

/// <summary>
/// Muhasebe formlarının varsayılan düzeni (ADR-0021 form düzeni). Alan anahtarları kayıt alanlarının teknik adlarıdır; editör her anahtar için
/// kendi girdisini çizer, yer ve genişlik buradan (ya da firmanın düzeninden) gelir. Fatura kalemleri formun altındaki kalem tablosundadır.
/// </summary>
public static class AccountingForms
{
    private const string General = FormDefinition.DefaultTab;
    private const string Extras = FormDefinition.ExtrasSection;

    public static IReadOnlyList<FormDefinition> All { get; } =
    [
        new(AccountingModule.Entities.Account, "Cari hesap",
        [new(General, "Genel bilgiler"), new("kosullar", "Ticari koşullar")],
        [
            new("kimlik", "Cari", "building"),
            new("rol", "Cari türü", "users"),
            new("odeme", "Ödeme ve risk", "wallet", Tab: "kosullar"),
            new(Extras, "Ek bilgiler", "square-pen", Tab: "kosullar"),
        ],
        [
            new("partyId", "Firma", "kimlik", 8, Required: true, Fixed: true),
            new("code", "Cari kodu", "kimlik", 4),
            new("isCustomer", "Müşteri", "rol", 4, Fixed: true),
            new("isSupplier", "Tedarikçi", "rol", 4, Fixed: true),
            new("status", "Durum", "rol", 4, Fixed: true),
            new("currency", "Para birimi", "odeme", 4, Fixed: true),
            new("paymentTermDays", "Vade (gün)", "odeme", 4),
            new("riskLimit", "Risk limiti", "odeme", 4),
            new("notes", "Notlar", Extras, 12),
        ]),

        InvoiceForm(AccountingModule.Entities.SalesInvoice, "Satış faturası", purchase: false),
        InvoiceForm(AccountingModule.Entities.PurchaseInvoice, "Alış faturası", purchase: true),
        ReturnForm(AccountingModule.Entities.SalesReturn, "Satıştan iade", counterpartyDocument: "Müşteri belge no"),
        ReturnForm(AccountingModule.Entities.PurchaseReturn, "Alıştan iade", counterpartyDocument: null),
        PaymentForm(AccountingModule.Entities.Receipt, "Tahsilat"),
        PaymentForm(AccountingModule.Entities.Disbursement, "Ödeme"),
        PaymentForm(AccountingModule.Entities.SalesRefund, "Müşteriye para iadesi"),
        PaymentForm(AccountingModule.Entities.PurchaseRefund, "Tedarikçiden para iadesi"),

        new(AccountingModule.Entities.LedgerAccount, "Hesap planı hesabı",
        [new(General, "Genel bilgiler"), new("ek", "Ek bilgiler")],
        [
            new("hesap", "Hesap", "file-text"),
            new(Extras, "Ek bilgiler", "square-pen", Tab: "ek"),
        ],
        [
            new("code", "Hesap kodu", "hesap", 4, Required: true, Fixed: true),
            new("name", "Hesap adı", "hesap", 8, Required: true, Fixed: true),
            new("allowsPosting", "Hareket görür", "hesap", 4, Fixed: true),
            new("status", "Durum", "hesap", 4, Fixed: true),
        ]),

        // Yevmiye fişi: satırlar formun altındaki satır tablosundadır.
        new(AccountingModule.Entities.JournalEntry, "Yevmiye fişi",
        [new(General, "Genel bilgiler"), new("ek", "Ek bilgiler")],
        [
            new("fis", "Fiş", "file-text"),
            new(Extras, "Ek bilgiler", "square-pen", Tab: "ek"),
        ],
        [
            new("entryDate", "Fiş tarihi", "fis", 4, Required: true, Fixed: true),
            new("description", "Açıklama", "fis", 8),
        ]),
    ];

    // Tahsilat/ödeme: eşlenen faturalar formun altındaki eşleme tablosundadır (yalnızca kayıtta seçilir).
    private static FormDefinition PaymentForm(string entityKey, string displayName) =>
        new(entityKey, displayName,
        [new(General, "Genel bilgiler"), new("notlar", "Notlar")],
        [
            new("belge", "Belge", "wallet"),
            new("odeme", "Tutar ve yöntem", "coins"),
            new(Extras, "Ek bilgiler", "square-pen", Tab: "notlar"),
        ],
        [
            new("accountId", "Cari hesap", "belge", 8, Required: true, Fixed: true),
            new("paymentDate", "Tarih", "belge", 4, Required: true, Fixed: true),
            new("amount", "Tutar", "odeme", 4, Required: true, Fixed: true),
            new("method", "Ödeme yöntemi", "odeme", 4, Fixed: true),
            new("reference", "Referans (dekont, çek no)", "odeme", 4),
            new("ownerId", "Sorumlu", "odeme", 4),
            new("notes", "Notlar", Extras, 12),
        ]);

    // İade: cari ve kalemler asıl faturadan gelir (kalem tablosu formun altındadır); asıl fatura formda seçilmez, "İade oluştur" ile bağlanır.
    private static FormDefinition ReturnForm(string entityKey, string displayName, string? counterpartyDocument) =>
        new(entityKey, displayName,
        [new(General, "Genel bilgiler"), new("notlar", "Notlar")],
        [
            new("belge", "Belge", "file-text"),
            new("tarih", "Tarih ve sorumlu", "calendar"),
            new(Extras, "Ek bilgiler", "square-pen", Tab: "notlar"),
        ],
        [
            .. (counterpartyDocument is null ? [] : new FormFieldDefinition[] { new("supplierDocumentNo", counterpartyDocument, "belge", 12, Fixed: true) }),
            new("invoiceDate", "İade tarihi", "tarih", 6, Required: true, Fixed: true),
            new("ownerId", "Sorumlu", "tarih", 6),
            new("notes", "Notlar", Extras, 12),
        ]);

    private static FormDefinition InvoiceForm(string entityKey, string displayName, bool purchase) =>
        new(entityKey, displayName,
        [new(General, "Genel bilgiler"), new("notlar", "Notlar")],
        [
            new("belge", "Belge", "file-text"),
            new("tarih", "Tarih ve sorumlu", "calendar"),
            new(Extras, "Ek bilgiler", "square-pen", Tab: "notlar"),
        ],
        [
            new("accountId", "Cari hesap", "belge", purchase ? 8 : 12, Required: true, Fixed: true),
            .. (purchase ? new FormFieldDefinition[] { new("supplierDocumentNo", "Tedarikçi belge no", "belge", 4, Fixed: true) } : []),
            new("invoiceDate", "Fatura tarihi", "tarih", 4, Required: true, Fixed: true),
            new("dueDate", "Vade tarihi", "tarih", 4),
            new("ownerId", "Sorumlu", "tarih", 4),
            new("notes", "Notlar", Extras, 12),
        ]);
}
