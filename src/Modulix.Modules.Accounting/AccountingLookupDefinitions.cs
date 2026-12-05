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

    private static readonly string[] PartyLabel = ["name"];
    private static readonly string[] PartySecondary = ["city", "taxNumber"];
    private static readonly string[] AccountLabel = ["name"];
    private static readonly string[] AccountSecondary = ["code", "currency"];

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
    ];
}
