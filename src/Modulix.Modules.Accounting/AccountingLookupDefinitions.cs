using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.SharedRecords;

namespace Modulix.Modules.Accounting;

/// <summary>
/// Muhasebe modülünün lookup alanları (ADR-0016): carinin firması, faturanın carisi ve sorumlusu. Satış faturasında yalnızca müşteri, alışta
/// yalnızca tedarikçi cariler listelenir (sabit süzgeç); rol ve şirket denetimi kayıt sırasında ayrıca yapılır.
/// </summary>
public static class AccountingLookupDefinitions
{
    public const string AccountParty = "accounting.account.party";
    public const string SalesInvoiceAccount = "accounting.sales-invoice.account";
    public const string SalesInvoiceOwner = "accounting.sales-invoice.owner";
    public const string PurchaseInvoiceAccount = "accounting.purchase-invoice.account";
    public const string PurchaseInvoiceOwner = "accounting.purchase-invoice.owner";
    public const string SalesReturnAccount = "accounting.sales-return.account";
    public const string SalesReturnOwner = "accounting.sales-return.owner";
    public const string PurchaseReturnAccount = "accounting.purchase-return.account";
    public const string PurchaseReturnOwner = "accounting.purchase-return.owner";
    public const string ReceiptAccount = "accounting.receipt.account";
    public const string ReceiptOwner = "accounting.receipt.owner";
    public const string DisbursementAccount = "accounting.disbursement.account";
    public const string DisbursementOwner = "accounting.disbursement.owner";
    public const string SalesRefundAccount = "accounting.sales-refund.account";
    public const string SalesRefundOwner = "accounting.sales-refund.owner";
    public const string PurchaseRefundAccount = "accounting.purchase-refund.account";
    public const string PurchaseRefundOwner = "accounting.purchase-refund.owner";

    private static readonly string[] PartyLabel = ["name"];
    private static readonly string[] PartySecondary = ["city", "taxNumber"];
    private static readonly string[] AccountLabel = ["name", "currency"];
    private static readonly string[] AccountSecondary = ["code"];

    public static IReadOnlyList<LookupDefinition> All { get; } =
    [
        new(AccountParty, AccountingModule.Entities.Account, "partyId", "Firma", LookupTargetKind.Record, SharedEntities.Party)
        {
            LabelFields = PartyLabel,
            SecondaryFields = PartySecondary,
            SearchDescription = "Ünvan, vergi numarası, e-posta, telefon ve şehir",
        },
        new(SalesInvoiceAccount, AccountingModule.Entities.SalesInvoice, "accountId", "Cari hesap", LookupTargetKind.Record, AccountingModule.Entities.Account)
        {
            LabelFields = AccountLabel,
            SecondaryFields = AccountSecondary,
            SearchDescription = "Firma ünvanı, vergi numarası ve cari kodu (yalnızca müşteri cariler)",
            FixedFilterName = "role",
            FixedFilterValue = "customer",
        },
        new(SalesInvoiceOwner, AccountingModule.Entities.SalesInvoice, "ownerId", "Sorumlu", LookupTargetKind.Member)
        {
            SearchDescription = "Üyenin görünen adı",
        },
        new(PurchaseInvoiceAccount, AccountingModule.Entities.PurchaseInvoice, "accountId", "Cari hesap", LookupTargetKind.Record, AccountingModule.Entities.Account)
        {
            LabelFields = AccountLabel,
            SecondaryFields = AccountSecondary,
            SearchDescription = "Firma ünvanı, vergi numarası ve cari kodu (yalnızca tedarikçi cariler)",
            FixedFilterName = "role",
            FixedFilterValue = "supplier",
        },
        new(PurchaseInvoiceOwner, AccountingModule.Entities.PurchaseInvoice, "ownerId", "Sorumlu", LookupTargetKind.Member)
        {
            SearchDescription = "Üyenin görünen adı",
        },
        new(SalesReturnAccount, AccountingModule.Entities.SalesReturn, "accountId", "Cari hesap", LookupTargetKind.Record, AccountingModule.Entities.Account)
        {
            LabelFields = AccountLabel,
            SecondaryFields = AccountSecondary,
            SearchDescription = "Firma ünvanı, vergi numarası ve cari kodu (iade asıl faturanın carisine yapılır)",
        },
        new(SalesReturnOwner, AccountingModule.Entities.SalesReturn, "ownerId", "Sorumlu", LookupTargetKind.Member)
        {
            SearchDescription = "Üyenin görünen adı",
        },
        new(PurchaseReturnAccount, AccountingModule.Entities.PurchaseReturn, "accountId", "Cari hesap", LookupTargetKind.Record, AccountingModule.Entities.Account)
        {
            LabelFields = AccountLabel,
            SecondaryFields = AccountSecondary,
            SearchDescription = "Firma ünvanı, vergi numarası ve cari kodu (iade asıl faturanın carisine yapılır)",
        },
        new(PurchaseReturnOwner, AccountingModule.Entities.PurchaseReturn, "ownerId", "Sorumlu", LookupTargetKind.Member)
        {
            SearchDescription = "Üyenin görünen adı",
        },
        new(ReceiptAccount, AccountingModule.Entities.Receipt, "accountId", "Cari hesap", LookupTargetKind.Record, AccountingModule.Entities.Account)
        {
            LabelFields = AccountLabel,
            SecondaryFields = AccountSecondary,
            SearchDescription = "Firma ünvanı, vergi numarası ve cari kodu (yalnızca müşteri cariler)",
            FixedFilterName = "role",
            FixedFilterValue = "customer",
        },
        new(ReceiptOwner, AccountingModule.Entities.Receipt, "ownerId", "Sorumlu", LookupTargetKind.Member)
        {
            SearchDescription = "Üyenin görünen adı",
        },
        new(DisbursementAccount, AccountingModule.Entities.Disbursement, "accountId", "Cari hesap", LookupTargetKind.Record, AccountingModule.Entities.Account)
        {
            LabelFields = AccountLabel,
            SecondaryFields = AccountSecondary,
            SearchDescription = "Firma ünvanı, vergi numarası ve cari kodu (yalnızca tedarikçi cariler)",
            FixedFilterName = "role",
            FixedFilterValue = "supplier",
        },
        new(DisbursementOwner, AccountingModule.Entities.Disbursement, "ownerId", "Sorumlu", LookupTargetKind.Member)
        {
            SearchDescription = "Üyenin görünen adı",
        },
        new(SalesRefundAccount, AccountingModule.Entities.SalesRefund, "accountId", "Cari hesap", LookupTargetKind.Record, AccountingModule.Entities.Account)
        {
            LabelFields = AccountLabel,
            SecondaryFields = AccountSecondary,
            SearchDescription = "Firma ünvanı, vergi numarası ve cari kodu (yalnızca müşteri cariler)",
            FixedFilterName = "role",
            FixedFilterValue = "customer",
        },
        new(SalesRefundOwner, AccountingModule.Entities.SalesRefund, "ownerId", "Sorumlu", LookupTargetKind.Member)
        {
            SearchDescription = "Üyenin görünen adı",
        },
        new(PurchaseRefundAccount, AccountingModule.Entities.PurchaseRefund, "accountId", "Cari hesap", LookupTargetKind.Record, AccountingModule.Entities.Account)
        {
            LabelFields = AccountLabel,
            SecondaryFields = AccountSecondary,
            SearchDescription = "Firma ünvanı, vergi numarası ve cari kodu (yalnızca tedarikçi cariler)",
            FixedFilterName = "role",
            FixedFilterValue = "supplier",
        },
        new(PurchaseRefundOwner, AccountingModule.Entities.PurchaseRefund, "ownerId", "Sorumlu", LookupTargetKind.Member)
        {
            SearchDescription = "Üyenin görünen adı",
        },
    ];
}
