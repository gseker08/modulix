using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.SharedRecords;

namespace Modulix.Modules.Warehouse;

/// <summary>Gümrük lookup alanları (vekâlet tarafları, beyanname tarafları ve sorumlusu); <see cref="All"/> içindeki yerlerine eklenir.</summary>
public static partial class WarehouseLookupDefinitions
{
    public const string AttorneyImporter = "warehouse.power-of-attorney.importer";
    public const string AttorneyBroker = "warehouse.power-of-attorney.broker";
    public const string DeclarationImporter = "warehouse.customs-declaration.importer";
    public const string DeclarationBroker = "warehouse.customs-declaration.broker";
    public const string DeclarationOwner = "warehouse.customs-declaration.owner";

    private static IReadOnlyList<LookupDefinition> CustomsPartyLookups =>
    [
        // Firma seçimi ilişki rolüne göre süzülür (sabit süzgeç); rol denetimi kayıt sırasında ayrıca yapılır (PowerOfAttorneyRecordStore).
        new(AttorneyImporter, WarehouseModule.Entities.PowerOfAttorney, "importerPartyId", "İthalatçı", LookupTargetKind.Record, SharedEntities.Party)
        {
            LabelFields = PartyLabel,
            SecondaryFields = PartySecondary,
            SearchDescription = "Ünvan, vergi numarası, e-posta, telefon ve şehir (yalnızca \"İthalatçı / malik\" rolündeki firmalar)",
            FixedFilterName = "relationshipRole",
            FixedFilterValue = WarehouseModule.RelationshipRoles.Importer,
        },
        new(AttorneyBroker, WarehouseModule.Entities.PowerOfAttorney, "brokerPartyId", "Gümrük müşaviri", LookupTargetKind.Record, SharedEntities.Party)
        {
            LabelFields = PartyLabel,
            SecondaryFields = PartySecondary,
            SearchDescription = "Ünvan, vergi numarası, e-posta, telefon ve şehir (yalnızca \"Gümrük müşaviri\" rolündeki firmalar)",
            FixedFilterName = "relationshipRole",
            FixedFilterValue = WarehouseModule.RelationshipRoles.Broker,
        },
        new(DeclarationImporter, WarehouseModule.Entities.CustomsDeclaration, "importerPartyId", "İthalatçı", LookupTargetKind.Record, SharedEntities.Party)
        {
            LabelFields = PartyLabel,
            SecondaryFields = PartySecondary,
            SearchDescription = "Ünvan, vergi numarası, e-posta, telefon ve şehir (yalnızca \"İthalatçı / malik\" rolündeki firmalar)",
            FixedFilterName = "relationshipRole",
            FixedFilterValue = WarehouseModule.RelationshipRoles.Importer,
        },
        new(DeclarationBroker, WarehouseModule.Entities.CustomsDeclaration, "brokerPartyId", "Gümrük müşaviri", LookupTargetKind.Record, SharedEntities.Party)
        {
            LabelFields = PartyLabel,
            SecondaryFields = PartySecondary,
            SearchDescription = "Ünvan, vergi numarası, e-posta, telefon ve şehir (yalnızca \"Gümrük müşaviri\" rolündeki firmalar)",
            FixedFilterName = "relationshipRole",
            FixedFilterValue = WarehouseModule.RelationshipRoles.Broker,
        },
    ];

    private static LookupDefinition DeclarationOwnerLookup =>
        new(DeclarationOwner, WarehouseModule.Entities.CustomsDeclaration, "ownerId", "Sorumlu", LookupTargetKind.Member);
}
