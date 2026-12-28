using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.SharedRecords;

namespace Modulix.Modules.Orders;

/// <summary>
/// Sipariş modülünün lookup alanları (ADR-0016). Müşteri ve kişi ortak kayıttır (<c>core.party</c>, <c>core.person</c>); erişim ortak
/// kaydı kullanan modüllerin bildirdiği izinlerle, CRM kapsam kısıtı varsa onunla belirlenir. Kişi lookup'ı müşteri tarafına bağımlıdır.
/// </summary>
public static class OrdersLookupDefinitions
{
    public const string OrderParty = "orders.order.party";
    public const string OrderPerson = "orders.order.person";
    public const string OrderOwner = "orders.order.owner";
    public const string HandoverResponsible = "orders.handover.responsible";
    public const string JobResponsible = "orders.operation-job.responsible";

    private static readonly string[] PersonLabel = ["firstName", "lastName"];
    private static readonly string[] PersonSecondary = ["title", "email"];

    private static readonly string[] PartyLabel = ["name"];
    private static readonly string[] PartySecondary = ["city", "taxNumber"];

    public static IReadOnlyList<LookupDefinition> All { get; } =
    [
        new(OrderParty, OrdersModule.Entities.Order, "partyId", "Müşteri", LookupTargetKind.Record, SharedEntities.Party)
        {
            LabelFields = PartyLabel,
            SecondaryFields = PartySecondary,
            SearchDescription = "Ünvan, vergi numarası, e-posta, telefon ve şehir",
        },
        new(OrderPerson, OrdersModule.Entities.Order, "personId", "İlgili kişi", LookupTargetKind.Record, SharedEntities.Person)
        {
            LabelFields = PersonLabel,
            SecondaryFields = PersonSecondary,
            SearchDescription = "Ad, soyad ve e-posta",
            DependsOnField = "partyId",
            DependsOnFilter = "partyId",
            DependsOnHint = "Kişiler siparişin müşterisiyle sınırlanır.",
        },
        new(HandoverResponsible, OrdersModule.Entities.Handover, "responsibleUserId", "Sorumlu operasyon kullanıcısı", LookupTargetKind.Member)
        {
            SearchDescription = "Üyenin görünen adı",
            PageSize = 20,
        },
        new(JobResponsible, OrdersModule.Entities.Job, "responsibleUserId", "Sorumlu", LookupTargetKind.Member)
        {
            SearchDescription = "Üyenin görünen adı",
            PageSize = 20,
        },
        new(OrderOwner, OrdersModule.Entities.Order, "ownerId", "Satış sorumlusu", LookupTargetKind.Member)
        {
            SearchDescription = "Üyenin görünen adı",
            PageSize = 20,
        },
    ];
}
