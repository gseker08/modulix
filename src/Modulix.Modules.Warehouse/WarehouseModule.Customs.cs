using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Warehouse.Contracts.Customs;
using Modulix.Modules.Warehouse.Customs;
using Modulix.Modules.Warehouse.Records;

namespace Modulix.Modules.Warehouse;

/// <summary>
/// Depo modülünün gümrük parçaları (beyanname ve satır, vekâlet, rejim bağı, GTİP ve rejim profili). Ayrı dosyada tutulur:
/// Gümrük modülüne (<c>Modulix.Modules.Customs</c>) taşınacak bölüm budur.
/// </summary>
public sealed partial class WarehouseModule
{
    public static partial class Permissions
    {
        public const string AttorneysRead = "warehouse.attorneys.read";
        public const string AttorneysWrite = "warehouse.attorneys.write";
        public const string DeclarationsRead = "warehouse.customs.declarations.read";
        public const string DeclarationsWrite = "warehouse.customs.declarations.write";
        public const string RegimesRead = "warehouse.customs.regimes.read";
        public const string RegimesWrite = "warehouse.customs.regimes.write";
    }

    /// <summary>Gümrük kayıt türleri.</summary>
    public static partial class Entities
    {
        public const string PowerOfAttorney = "warehouse.power-of-attorney";
        public const string CustomsDeclaration = "warehouse.customs-declaration";
        public const string CustomsDeclarationLine = "warehouse.customs-declaration-line";
        public const string RegimeBinding = "warehouse.regime-binding";
    }

    /// <summary>Firma ilişki rolü kodları (platform kataloğu, ADR-0029 K9; K2): vekâletin tarafları bu rollere sahip firmalardır.</summary>
    public static class RelationshipRoles
    {
        public const string Importer = "ithalatci-malik";
        public const string Broker = "gumruk-musaviri";
    }

    /// <summary>Gümrük seçim listeleri.</summary>
    public static partial class Lists
    {
        public const string CustomsRegime = "warehouse.customs-regime";
        public const string DeclarationStatus = "warehouse.declaration-status";
        public const string ContainerType = "warehouse.container-type";
        public const string OriginCountry = "warehouse.origin-country";
        public const string DeclarationLineUnit = "warehouse.declaration-line-unit";
    }

    /// <summary>Beyanname durumu listesinin kategorileri: kodun anladığı anlam. Tenant durumları adlandırır, kategoriyi seçer (K18).</summary>
    public static class DeclarationStatusCategories
    {
        public const string Draft = "draft";
        public const string Registered = "registered";
        public const string Cancelled = "cancelled";
    }

    /// <summary>Kişiye atanan kayıtlar (ADR-0083): yalnız taslak beyannameler devredilir; satırlar beyannameyi izler.</summary>
    IReadOnlyList<OwnedRecordType> IModule.OwnedRecords { get; } =
    [
        new(Entities.CustomsDeclaration, "taslak beyanname", new Dictionary<string, string> { ["open"] = "true" })
        {
            Path = "depo/beyannameler?ac={id}",
        },
    ];

    private static IReadOnlyList<PermissionDefinition> AttorneyPermissions =>
    [
        new(Permissions.AttorneysRead, "Vekâletleri görüntüler", "Vekâletler"),
        new(Permissions.AttorneysWrite, "Vekâlet ekler, düzenler ve iptal eder", "Vekâletler"),
    ];

    private static IReadOnlyList<PermissionDefinition> CustomsPermissions =>
    [
        new(Permissions.DeclarationsRead, "Gümrük beyannamelerini ve satırlarını görüntüler", "Gümrük beyannameleri"),
        new(Permissions.DeclarationsWrite, "Gümrük beyannamesi ve satırı ekler, düzenler ve siler", "Gümrük beyannameleri"),
        new(Permissions.RegimesRead, "Rejim–profil bağlamalarını görüntüler", "Rejim profilleri"),
        new(Permissions.RegimesWrite, "Rejimi bir rejim profiline bağlar, düzeyi sıkılaştırır ve bağlamayı kaldırır", "Rejim profilleri"),
    ];

    private static IReadOnlyList<AuditedEntity> AttorneyAudited =>
    [
        new(Entities.PowerOfAttorney, "Vekâlet", Permissions.AttorneysRead, new Dictionary<string, string>
        {
            ["importerPartyId"] = "İthalatçı", ["brokerPartyId"] = "Gümrük müşaviri", ["validFrom"] = "Başlangıç", ["validTo"] = "Bitiş",
            ["scope"] = "Kapsam", ["documentReference"] = "Belge", ["isActive"] = "Etkin",
        }, "documentReference")
        {
            References = new Dictionary<string, string>
            {
                ["importerPartyId"] = SharedEntities.Party, ["brokerPartyId"] = SharedEntities.Party,
            },
        },
    ];

    private static IReadOnlyList<AuditedEntity> CustomsAudited =>
    [
        new(Entities.CustomsDeclaration, "Gümrük beyannamesi", Permissions.DeclarationsRead, new Dictionary<string, string>
        {
            ["registrationNo"] = "Tescil no", ["registrationDate"] = "Tescil tarihi", ["customsOffice"] = "Gümrük idaresi", ["regimeKey"] = "Rejim",
            ["statusKey"] = "Durum", ["importerPartyId"] = "İthalatçı", ["brokerPartyId"] = "Gümrük müşaviri",
            ["externalReference"] = "Dış referans", ["description"] = "Açıklama", ["ownerId"] = "Sorumlu",
        }, "registrationNo")
        {
            References = new Dictionary<string, string>
            {
                ["importerPartyId"] = SharedEntities.Party, ["brokerPartyId"] = SharedEntities.Party,
            },
        },
        new(Entities.CustomsDeclarationLine, "Beyanname satırı", Permissions.DeclarationsRead, new Dictionary<string, string>
        {
            ["declarationId"] = "Beyanname", ["lineNo"] = "Satır no", ["gtip"] = "GTİP", ["description"] = "Eşya tanımı",
            ["containerTypeKey"] = "Kap cinsi", ["containerCount"] = "Kap adedi", ["grossKg"] = "Brüt kg", ["netKg"] = "Net kg",
            ["originCountryKey"] = "Menşe", ["quantity"] = "Miktar", ["unitKey"] = "Birim",
        }, "lineNo")
        {
            References = new Dictionary<string, string> { ["declarationId"] = Entities.CustomsDeclaration },
        },
        new(Entities.RegimeBinding, "Rejim profili bağlaması", Permissions.RegimesRead, new Dictionary<string, string>
        {
            ["regimeKey"] = "Rejim", ["profileId"] = "Rejim profili", ["enforcement"] = "İhlalde düzey",
        }, "regimeKey"),
    ];

    private static IReadOnlyList<CustomizableEntity> AttorneyCustomizable =>
    [
        new(Entities.PowerOfAttorney, "Vekâlet"),
    ];

    private static IReadOnlyList<CustomizableEntity> CustomsCustomizable =>
    [
        new(Entities.CustomsDeclaration, "Gümrük beyannamesi"),
        new(Entities.CustomsDeclarationLine, "Beyanname satırı"),
    ];

    private static IReadOnlyList<ChoiceListDefinition> CustomsDeclarationChoiceLists =>
    [
        // Rejim kodu (K6): hazır değer yalnızca örnektir ve uzman doğrulaması bekler (ADR bölüm 9); tenant kendi rejimlerini yönetir.
        new(
            Lists.CustomsRegime,
            "Gümrük rejimi",
            Entities.CustomsDeclaration,
            "regimeKey",
            Required: true,
            [],
            [new("R7100", "7100 — Antrepo rejimi")])
        {
            Default = "R7100",
        },

        // Beyanname durumu (K18): kod kategoriye bakar (taslak, tescilli, iptal); iptal kategorisindeki beyannamenin satırları değiştirilemez.
        new(
            Lists.DeclarationStatus,
            "Beyanname durumu",
            Entities.CustomsDeclaration,
            "statusKey",
            Required: true,
            [
                new(DeclarationStatusCategories.Draft, "Taslak"),
                new(DeclarationStatusCategories.Registered, "Tescilli"),
                new(DeclarationStatusCategories.Cancelled, "İptal"),
            ],
            [
                new("Draft", "Taslak", DeclarationStatusCategories.Draft),
                new("Registered", "Tescilli", DeclarationStatusCategories.Registered),
                new("Cancelled", "İptal edildi", DeclarationStatusCategories.Cancelled),
            ])
        {
            Default = "Draft",
        },

        // Kap cinsi ve menşe (K10): yasal çekirdek alanlar; hazır değerler örnektir, kategorisizdir, tenant yönetir. Satırda açıkça seçilir.
        new(
            Lists.ContainerType,
            "Kap cinsi",
            Entities.CustomsDeclarationLine,
            "containerTypeKey",
            Required: true,
            [],
            [
                new("Pallet", "Palet"),
                new("Box", "Koli"),
                new("Sack", "Çuval"),
                new("Drum", "Varil"),
                new("Bulk", "Dökme"),
            ]),
        new(
            Lists.OriginCountry,
            "Menşe ülke",
            Entities.CustomsDeclarationLine,
            "originCountryKey",
            Required: true,
            [],
            [
                new("TR", "Türkiye"), new("CN", "Çin"), new("DE", "Almanya"), new("IT", "İtalya"), new("FR", "Fransa"),
                new("ES", "İspanya"), new("US", "ABD"), new("GB", "Birleşik Krallık"), new("IN", "Hindistan"), new("JP", "Japonya"),
                new("KR", "Güney Kore"), new("NL", "Hollanda"), new("RU", "Rusya"), new("EG", "Mısır"), new("BR", "Brezilya"),
            ]),
    ];

    private static ChoiceListDefinition CustomsLineUnitChoiceList => new(
            Lists.DeclarationLineUnit,
            "Beyanname satırı birimi",
            Entities.CustomsDeclarationLine,
            "unitKey",
            Required: true,
            [],
            [
                new("Piece", "Adet"),
                new("Kilogram", "Kilogram"),
                new("Box", "Koli"),
                new("Pallet", "Palet"),
            ]);

    private static IReadOnlyList<SharedRecordAccess> CustomsSharedRecordAccess =>
    [
        new(SharedEntities.Party, Permissions.AttorneysRead),
        new(SharedEntities.Party, Permissions.DeclarationsRead),
    ];

    private static IReadOnlyList<SharedRecordReference> AttorneySharedRecordReferences =>
    [
        new(SharedEntities.Party, Entities.PowerOfAttorney, "importerPartyId", "vekâlet (ithalatçı)"),
        new(SharedEntities.Party, Entities.PowerOfAttorney, "brokerPartyId", "vekâlet (müşavir)"),
    ];

    private static IReadOnlyList<SharedRecordReference> CustomsSharedRecordReferences =>
    [
        new(SharedEntities.Party, Entities.CustomsDeclaration, "importerPartyId", "gümrük beyannamesi (ithalatçı)"),
        new(SharedEntities.Party, Entities.CustomsDeclaration, "brokerPartyId", "gümrük beyannamesi (müşavir)"),
    ];

    private static IReadOnlyList<string> AttorneyManagerPermissions =>
    [
        Permissions.AttorneysRead, Permissions.AttorneysWrite,
    ];

    private static RoleTemplate CustomsRoleTemplate => new(
            "warehouse.customs",
            "Gümrük sorumlusu",
            "Gümrük beyannamelerini ve satırlarını yönetir; vekâletleri ve stok kartlarını görüntüler.",
            [
                Permissions.DeclarationsRead, Permissions.DeclarationsWrite,
                Permissions.RegimesRead, Permissions.RegimesWrite,
                Permissions.AttorneysRead,
                Permissions.StockItemsRead,
            ]);

    private static void AddAttorneyRecordStore(IServiceCollection services)
    {
        services.AddScoped<IRecordStore, PowerOfAttorneyRecordStore>();
    }

    private static void AddCustomsRecordStores(IServiceCollection services)
    {
        services.AddScoped<IRecordStore, CustomsDeclarationRecordStore>();
        services.AddScoped<IRecordStore, CustomsDeclarationLineRecordStore>();
        services.AddScoped<IRecordStore, RegimeBindingRecordStore>();
    }

    private static void AddCustomsTimelineSource(IServiceCollection services)
    {
        services.AddScoped<Modulix.Modules.Crm.Contracts.Timeline.ICustomerTimelineSource, CustomsDeclarationTimelineSource>();
    }

    private static void AddCustomsSources(IServiceCollection services)
    {
        services.AddScoped<IRegistrationNoCheck, RegistrationNoCheck>();
        services.AddScoped<ICustomsDashboardSource, CustomsDashboardSource>();
        services.AddScoped<ICustomsLineReference, CustomsLineReference>();
    }

    private static void AddCustomsReferenceData(IServiceCollection services)
    {
        // Gümrük başvuru verisi (ADR-0046 bölüm 6): tenant okur, platform yönetir (yönetim uçları host'ta, /api/platform).
        services.AddScoped<GtipCatalogService>();
        services.AddScoped<IGtipCatalog>(sp => sp.GetRequiredService<GtipCatalogService>());
        services.AddScoped<IGtipCatalogAdmin>(sp => sp.GetRequiredService<GtipCatalogService>());
        services.AddScoped<RegimeProfileService>();
        services.AddScoped<IRegimeProfileCatalog>(sp => sp.GetRequiredService<RegimeProfileService>());
        services.AddScoped<IRegimeProfileAdmin>(sp => sp.GetRequiredService<RegimeProfileService>());
        services.AddSingleton<IGtipFileReader, GtipFileReader>();
    }
}
