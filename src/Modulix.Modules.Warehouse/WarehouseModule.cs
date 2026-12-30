using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Hosting;
using Modulix.Modules.Warehouse.Contracts.Customs;
using Modulix.Modules.Warehouse.Customs;
using Modulix.Modules.Warehouse.Domain;
using Modulix.Modules.Warehouse.Endpoints;
using Modulix.Modules.Warehouse.Lifecycle;
using Modulix.Modules.Warehouse.Records;
using Modulix.Shared.Orders;

namespace Modulix.Modules.Warehouse;

/// <summary>
/// Depo: tesis, alan, lokasyon, stok kartı, parti, hareket defteri ve gümrük uzantısı (ADR-0032). Bu ilk adım yalnızca modülü
/// kaydeder (anahtar, izinler, rol önerisi); varlıklar, ayarlar, seçim listeleri ve formlar kullanıcılarıyla birlikte dilimlerle
/// gelir (tesis ve lokasyon: dilim 2). Gümrük uzantısı (<c>warehouse.customs.*</c> izinleri) dilim 4'ten itibaren eklenir.
/// </summary>
public sealed partial class WarehouseModule : IModule, IModuleEndpoints
{
    public const string ModuleKey = "warehouse";

    public static partial class Permissions
    {
        public const string FacilitiesRead = "warehouse.facilities.read";
        public const string FacilitiesWrite = "warehouse.facilities.write";
        public const string ZonesRead = "warehouse.zones.read";
        public const string ZonesWrite = "warehouse.zones.write";
        public const string LocationLevelsRead = "warehouse.locationlevels.read";
        public const string LocationLevelsWrite = "warehouse.locationlevels.write";
        public const string LocationsRead = "warehouse.locations.read";
        public const string LocationsWrite = "warehouse.locations.write";
        public const string AttorneysRead = "warehouse.attorneys.read";
        public const string AttorneysWrite = "warehouse.attorneys.write";
        public const string StockItemsRead = "warehouse.stockitems.read";
        public const string StockItemsWrite = "warehouse.stockitems.write";
        public const string DeclarationsRead = "warehouse.customs.declarations.read";
        public const string DeclarationsWrite = "warehouse.customs.declarations.write";
        public const string RegimesRead = "warehouse.customs.regimes.read";
        public const string RegimesWrite = "warehouse.customs.regimes.write";
        public const string LotsRead = "warehouse.lots.read";
        public const string LotsWrite = "warehouse.lots.write";
        public const string MovementsRead = "warehouse.movements.read";
        public const string MovementsWrite = "warehouse.movements.write";
    }

    /// <summary>Kayıt türleri (boru hattındaki EntityKey).</summary>
    public static partial class Entities
    {
        public const string Facility = "warehouse.facility";
        public const string Zone = "warehouse.zone";
        public const string LocationLevel = "warehouse.location-level";
        public const string Location = "warehouse.location";
        public const string PowerOfAttorney = "warehouse.power-of-attorney";
        public const string StockItem = "warehouse.stock-item";
        public const string CustomsDeclaration = "warehouse.customs-declaration";
        public const string CustomsDeclarationLine = "warehouse.customs-declaration-line";
        public const string RegimeBinding = "warehouse.regime-binding";
        public const string Lot = "warehouse.lot";
        public const string StockMovement = "warehouse.stock-movement";
        public const string StockBalance = "warehouse.stock-balance";
    }

    /// <summary>Firma ilişki rolü kodları (platform kataloğu, ADR-0029 K9; K2): vekâletin tarafları bu rollere sahip firmalardır.</summary>
    public static class RelationshipRoles
    {
        public const string Importer = "ithalatci-malik";
        public const string Broker = "gumruk-musaviri";
    }

    /// <summary>Düzenlenebilir seçim listeleri (Y9b).</summary>
    public static class Lists
    {
        public const string ZoneKind = "warehouse.zone-kind";
        public const string StockUnit = "warehouse.stock-unit";
        public const string CustomsRegime = "warehouse.customs-regime";
        public const string DeclarationStatus = "warehouse.declaration-status";
        public const string ContainerType = "warehouse.container-type";
        public const string OriginCountry = "warehouse.origin-country";
        public const string DeclarationLineUnit = "warehouse.declaration-line-unit";
        public const string MovementType = "warehouse.movement-type";
        public const string MovementReason = "warehouse.movement-reason";
    }

    /// <summary>Beyanname durumu listesinin kategorileri: kodun anladığı anlam. Tenant durumları adlandırır, kategoriyi seçer (K18).</summary>
    public static class DeclarationStatusCategories
    {
        public const string Draft = "draft";
        public const string Registered = "registered";
        public const string Cancelled = "cancelled";
    }

    /// <summary>Alan türü listesinin kategorileri: kodun anladığı anlam. Tenant türleri adlandırır, kategoriyi seçer.</summary>
    public static class ZoneKindCategories
    {
        public const string Controlled = "controlled";
        public const string Free = "free";
    }

    /// <summary>İş olayı türleri ve payload alanları (ADR-0039); yayıncı aynı listeyi kullanır. Fiyat ve tutar yoktur.</summary>
    public static class Events
    {
        public const string StockOrderIssued = "warehouse.stock.order-issued";
        public const string StockOrderIssueReversed = "warehouse.stock.order-issue-reversed";

        public static IReadOnlyList<string> StockOrderIssueFields { get; } =
            ["orderId", "deliveryId", "orderLineId", "movementId", "stockItemCode", "stockItemName", "quantity", "unitName", "lotNo"];
    }

    /// <summary>Siparişe bağlı depo çıkışı ve ters kaydı (Sipariş modülü tarihçeye bilgi satırı yazar).</summary>
    IReadOnlyList<BusinessEventDefinition> IModule.BusinessEvents { get; } =
    [
        new(Events.StockOrderIssued, 1, Entities.StockMovement, "Siparişe depodan çıkış yapıldı", Events.StockOrderIssueFields),
        new(Events.StockOrderIssueReversed, 1, Entities.StockMovement, "Siparişin depo çıkışı geri alındı", Events.StockOrderIssueFields),
    ];

    public string Key => ModuleKey;

    /// <summary>Modüle özel uç noktalar (ADR-0046); genel kayıt uçları host'ta <c>OwnedRecords</c>'tan üretilir.</summary>
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        WarehouseDashboardEndpoints.MapEndpoints(routes);
        CustomsEndpoints.MapEndpoints(routes);
        WarehouseOrderIssueEndpoints.MapEndpoints(routes);
        DockAppointmentEndpoints.MapEndpoints(routes);
    }

    public string DisplayName => "Depo";

    /// <summary>CRM olmadan Depo çalışır; firma kartının zaman çizelgesi beyannameleri ve partileri gösterir (ADR-0053).</summary>
    public IReadOnlyList<ModuleDependency> Dependencies { get; } =
    [
        new ModuleDependency("crm", ModuleDependencyKind.Optional, "Müşteri kartındaki zaman çizelgesinde gümrük beyannameleri ve partiler; stok kartında isteğe bağlı CRM ürün bağı"),
        new ModuleDependency("orders", ModuleDependencyKind.Optional, "Sipariş teslimatından depodan çıkış ve sipariş ekranında çıkış bilgisi"),
    ];

    /// <summary>Dış yapay zekâ asistanına okunabilir Antrepo kayıt türleri (ADR-0047 Ek A).</summary>
    IReadOnlyList<AiReadableRecord> IModule.AiReadableRecords { get; } =
    [
        new(Entities.StockItem, "Stok kalemi: depoda takip edilen mal tanımı (miktar içermez)"),
        new(Entities.Facility, "Depo tesisi: antrepo ya da depo tanımı"),
    ];

    IReadOnlyList<PermissionDefinition> IModule.Permissions { get; } =
    [
        new(Permissions.FacilitiesRead, "Tesisleri görüntüler", "Tesisler"),
        new(Permissions.FacilitiesWrite, "Tesis ekler ve düzenler", "Tesisler"),
        new(Permissions.ZonesRead, "Alanları görüntüler", "Alanlar"),
        new(Permissions.ZonesWrite, "Alan ekler ve düzenler", "Alanlar"),
        new(Permissions.LocationLevelsRead, "Lokasyon seviye tanımlarını görüntüler", "Lokasyon seviyeleri"),
        new(Permissions.LocationLevelsWrite, "Lokasyon seviye tanımı ekler ve düzenler", "Lokasyon seviyeleri"),
        new(Permissions.LocationsRead, "Lokasyonları görüntüler", "Lokasyonlar"),
        new(Permissions.LocationsWrite, "Lokasyon ekler ve düzenler", "Lokasyonlar"),
        new(Permissions.AttorneysRead, "Vekâletleri görüntüler", "Vekâletler"),
        new(Permissions.AttorneysWrite, "Vekâlet ekler, düzenler ve iptal eder", "Vekâletler"),
        new(Permissions.StockItemsRead, "Stok kartlarını görüntüler", "Stok kartları"),
        new(Permissions.StockItemsWrite, "Stok kartı ekler ve düzenler", "Stok kartları"),
        new(Permissions.DeclarationsRead, "Gümrük beyannamelerini ve satırlarını görüntüler", "Gümrük beyannameleri"),
        new(Permissions.DeclarationsWrite, "Gümrük beyannamesi ve satırı ekler, düzenler ve siler", "Gümrük beyannameleri"),
        new(Permissions.RegimesRead, "Rejim–profil bağlamalarını görüntüler", "Rejim profilleri"),
        new(Permissions.RegimesWrite, "Rejimi bir rejim profiline bağlar, düzeyi sıkılaştırır ve bağlamayı kaldırır", "Rejim profilleri"),
        new(Permissions.LotsRead, "Partileri görüntüler", "Partiler"),
        new(Permissions.LotsWrite, "Parti ekler ve düzenler", "Partiler"),
        new(Permissions.MovementsRead, "Stok hareketlerini ve bakiyeleri görüntüler", "Stok hareketleri"),
        new(Permissions.MovementsWrite, "Stok hareketi kaydeder (giriş, çıkış, transfer, düzeltme); defter yalnızca eklenir", "Stok hareketleri"),
        .. DockDefinitions.Permissions,
    ];

    /// <summary>Kişiye atanan kayıtlar (ADR-0083): yalnız taslak beyannameler devredilir; satırlar beyannameyi izler.</summary>
    IReadOnlyList<OwnedRecordType> IModule.OwnedRecords { get; } =
    [
        new(Entities.CustomsDeclaration, "taslak beyanname", new Dictionary<string, string> { ["open"] = "true" })
        {
            Path = "depo/beyannameler?ac={id}",
        },
    ];

    /// <summary>Denetim kaydında görünen kayıt türleri (Y5): tesis değişiklikleri kim, ne zaman, neyi değiştirdi olarak izlenir.</summary>
    IReadOnlyList<AuditedEntity> IModule.AuditedEntities { get; } =
    [
        new(Entities.Facility, "Tesis", Permissions.FacilitiesRead, new Dictionary<string, string>
        {
            ["code"] = "Kod", ["name"] = "Ad", ["description"] = "Açıklama", ["countryCode"] = "Ülke",
            ["customsEnabled"] = "Gümrük uzantısı", ["allowMixedZones"] = "Karma alanlara izin", ["isActive"] = "Etkin",
        }, "name"),
        new(Entities.Zone, "Alan", Permissions.ZonesRead, new Dictionary<string, string>
        {
            ["facilityId"] = "Tesis", ["code"] = "Kod", ["name"] = "Ad", ["kindKey"] = "Alan türü", ["description"] = "Açıklama", ["isActive"] = "Etkin",
        }, "name")
        {
            References = new Dictionary<string, string> { ["facilityId"] = Entities.Facility },
        },
        new(Entities.Location, "Lokasyon", Permissions.LocationsRead, new Dictionary<string, string>
        {
            ["facilityId"] = "Tesis", ["parentId"] = "Üst lokasyon", ["zoneId"] = "Alan", ["value"] = "Değer", ["depth"] = "Derinlik",
            ["code"] = "Kod", ["name"] = "Ad", ["isActive"] = "Etkin",
        }, "code")
        {
            References = new Dictionary<string, string>
            {
                ["facilityId"] = Entities.Facility, ["parentId"] = Entities.Location, ["zoneId"] = Entities.Zone,
            },
        },
        new(Entities.LocationLevel, "Lokasyon seviyesi", Permissions.LocationLevelsRead, new Dictionary<string, string>
        {
            ["facilityId"] = "Tesis", ["position"] = "Sıra", ["key"] = "Anahtar", ["name"] = "Ad", ["characterSet"] = "Karakterler",
            ["minLength"] = "En az uzunluk", ["maxLength"] = "En çok uzunluk", ["separator"] = "Ayraç",
        }, "name")
        {
            References = new Dictionary<string, string> { ["facilityId"] = Entities.Facility },
        },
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
        new(Entities.StockItem, "Stok kartı", Permissions.StockItemsRead, new Dictionary<string, string>
        {
            ["code"] = "Stok kodu", ["name"] = "Ad", ["unitKey"] = "Birim", ["gtip"] = "GTİP", ["description"] = "Açıklama", ["isActive"] = "Etkin",
            ["productId"] = "CRM ürünü",
        }, "code"),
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
        new(Entities.Lot, "Parti", Permissions.LotsRead, new Dictionary<string, string>
        {
            ["lotNo"] = "Parti no", ["stockItemId"] = "Stok kartı", ["ownerPartyId"] = "Malik", ["billToPartyId"] = "Faturalanan taraf",
            ["declarationLineId"] = "Beyanname satırı", ["description"] = "Açıklama", ["isActive"] = "Etkin",
        }, "lotNo")
        {
            References = new Dictionary<string, string>
            {
                ["stockItemId"] = Entities.StockItem, ["ownerPartyId"] = SharedEntities.Party, ["billToPartyId"] = SharedEntities.Party,
                ["declarationLineId"] = Entities.CustomsDeclarationLine,
            },
        },
        // Defter satırı: oluşturma denetim kaydına yazılır (kim, ne zaman, hangi işlem grubuyla); değiştirme ve silme zaten yoktur.
        new(Entities.StockMovement, "Stok hareketi", Permissions.MovementsRead, new Dictionary<string, string>
        {
            ["typeKey"] = "Hareket türü", ["lotId"] = "Parti", ["fromLocationId"] = "Kaynak lokasyon", ["toLocationId"] = "Hedef lokasyon",
            ["quantity"] = "Miktar", ["reasonKey"] = "Neden", ["documentReference"] = "Belge", ["idempotencyKey"] = "Tekrar anahtarı",
            ["reversesMovementId"] = "Geri alınan hareket", ["occurredAt"] = "Zaman", ["userId"] = "Kullanıcı", ["membershipId"] = "Üyelik",
            ["correlationId"] = "İşlem kimliği", ["orderId"] = "Sipariş", ["deliveryId"] = "Teslimat", ["orderLineId"] = "Sipariş kalemi",
        }, "typeKey")
        {
            References = new Dictionary<string, string>
            {
                ["lotId"] = Entities.Lot, ["fromLocationId"] = Entities.Location, ["toLocationId"] = Entities.Location,
                ["reversesMovementId"] = Entities.StockMovement,
            },
        },
        .. DockDefinitions.AuditedEntities,
    ];

    /// <summary>Firmanın özel alan ekleyebildiği kayıt türleri (Y9a).</summary>
    IReadOnlyList<CustomizableEntity> IModule.CustomizableEntities { get; } =
    [
        new(Entities.Facility, "Tesis"),
        new(Entities.Zone, "Alan"),
        new(Entities.Location, "Lokasyon"),
        new(Entities.PowerOfAttorney, "Vekâlet"),
        new(Entities.StockItem, "Stok kartı"),
        new(Entities.CustomsDeclaration, "Gümrük beyannamesi"),
        new(Entities.CustomsDeclarationLine, "Beyanname satırı"),
        new(Entities.Lot, "Parti"),
        .. DockDefinitions.CustomizableEntities,
    ];

    /// <summary>Antrepo, Core'un ortak yer türü listesine bu modülden eklenir (H2): sektör sözlüğü Core'da değil, sahibi modüldedir.</summary>
    IReadOnlyList<ChoiceValueContribution> IModule.ChoiceValueContributions { get; } =
    [
        new(Place.KindList, [new("BondedWarehouse", "Antrepo", PlaceKindCategories.Site)]),
    ];

    /// <summary>
    /// Alan türü (Y9b): hazır değerler örnektir; tenant kendi türlerini ekler. Kod türün adına bakmaz, <see cref="ZoneKindCategories">kategorisine</see>
    /// bakar (gümrük denetimli / serbest); yeni türde kategori seçilir (K18).
    /// </summary>
    IReadOnlyList<ChoiceListDefinition> IModule.ChoiceLists { get; } =
    [
        new(
            Lists.ZoneKind,
            "Alan türü",
            Entities.Zone,
            "kindKey",
            Required: true,
            [new(ZoneKindCategories.Controlled, "Gümrük denetimli"), new(ZoneKindCategories.Free, "Serbest")],
            [
                new("Controlled", "Gümrük denetimli alan", ZoneKindCategories.Controlled),
                new("Free", "Serbest alan", ZoneKindCategories.Free),
            ])
        {
            Default = "Free",
        },

        // Ölçü birimi (Y9b): hazır değerler örnektir, kategorisizdir (kod birimin adına bakmaz); tenant kendi birimlerini yönetir.
        new(
            Lists.StockUnit,
            "Stok birimi",
            Entities.StockItem,
            "unitKey",
            Required: true,
            [],
            [
                new("Piece", "Adet"),
                new("Kilogram", "Kilogram"),
                new("Box", "Koli"),
                new("Pallet", "Palet"),
            ])
        {
            Default = "Piece",
        },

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
        // Hareket türü (K18): kod kategoriye bakar. Giriş, çıkış ve transfer doğrudan; düzeltme önceki bir hareketin ters kaydıdır (özgün hareketten türer).
        // Tür her harekette açıkça seçilir. Rezervasyon ve serbest bırakma kategorileri ayrı kullanılabilirlik bakiyesi ister, sonraki dilimdedir.
        new(
            Lists.MovementType,
            "Hareket türü",
            Entities.StockMovement,
            "typeKey",
            Required: true,
            [
                new(MovementCategories.Inbound, "Giriş"),
                new(MovementCategories.Outbound, "Çıkış"),
                new(MovementCategories.Transfer, "Transfer"),
                new(MovementCategories.Adjustment, "Düzeltme (ters kayıt)"),
            ],
            [
                new("Receipt", "Giriş", MovementCategories.Inbound),
                new("Issue", "Çıkış", MovementCategories.Outbound),
                new("Transfer", "Transfer", MovementCategories.Transfer),
                new("Correction", "Düzeltme", MovementCategories.Adjustment),
            ])
        {
            Default = "Receipt",
        },

        // Hareket nedeni: isteğe bağlı, kategorisiz; hazır değerler örnektir, tenant yönetir.
        new(
            Lists.MovementReason,
            "Hareket nedeni",
            Entities.StockMovement,
            "reasonKey",
            Required: false,
            [],
            [
                new("Count", "Sayım farkı"),
                new("Damage", "Hasar"),
                new("Return", "İade"),
                new("Other", "Diğer"),
            ]),
        new(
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
            ]),
    ];

    IReadOnlyList<LookupDefinition> IModule.Lookups => [.. WarehouseLookupDefinitions.All, .. DockDefinitions.Lookups];

    /// <summary>Ortak kayıtlar (ADR-0006): vekâletin tarafları firmadır; vekâlet okuma izniyle okunur. Depo modülü firma oluşturmaz.</summary>
    IReadOnlyList<SharedRecordAccess> IModule.SharedRecordAccess { get; } =
    [
        new(SharedEntities.Party, Permissions.AttorneysRead),
        new(SharedEntities.Party, Permissions.DeclarationsRead),
        new(SharedEntities.Party, Permissions.LotsRead),
        new(SharedEntities.Party, Permissions.AppointmentsRead),
    ];

    /// <summary>Firmanın nerede kullanıldığı (silme ve birleştirme koruması).</summary>
    IReadOnlyList<SharedRecordReference> IModule.SharedRecordReferences { get; } =
    [
        new(SharedEntities.Party, Entities.PowerOfAttorney, "importerPartyId", "vekâlet (ithalatçı)"),
        new(SharedEntities.Party, Entities.PowerOfAttorney, "brokerPartyId", "vekâlet (müşavir)"),
        new(SharedEntities.Party, Entities.Lot, "ownerPartyId", "parti (malik)"),
        new(SharedEntities.Party, Entities.Lot, "billToPartyId", "parti (faturalanan taraf)"),
        new(SharedEntities.Party, Entities.CustomsDeclaration, "importerPartyId", "gümrük beyannamesi (ithalatçı)"),
        new(SharedEntities.Party, Entities.CustomsDeclaration, "brokerPartyId", "gümrük beyannamesi (müşavir)"),
        new(SharedEntities.Party, Entities.DockAppointment, "partyId", "rampa randevusu"),
    ];

    /// <summary>Tesis formunun varsayılan düzeni; firma Form tasarımı ekranından özelleştirir (ADR-0021).</summary>
    IReadOnlyList<FormDefinition> IModule.Forms => [.. WarehouseForms.All, .. DockForms.All];

    IReadOnlyList<RoleTemplate> IModule.RoleTemplates { get; } =
    [
        new(
            "warehouse.manager",
            "Depo sorumlusu",
            "Tesisleri, alanları, lokasyonları, vekâletleri ve stok kartlarını görüntüler ve düzenler. Sipariş açıksa siparişleri görüntüler (tutarlar hariç).",
            [
                Permissions.FacilitiesRead, Permissions.FacilitiesWrite,
                Permissions.ZonesRead, Permissions.ZonesWrite,
                Permissions.LocationLevelsRead, Permissions.LocationLevelsWrite,
                Permissions.LocationsRead, Permissions.LocationsWrite,
                Permissions.AttorneysRead, Permissions.AttorneysWrite,
                Permissions.StockItemsRead, Permissions.StockItemsWrite,
                Permissions.LotsRead, Permissions.LotsWrite,
                Permissions.MovementsRead, Permissions.MovementsWrite,
                .. DockDefinitions.ManagerPermissions,
            ])
        {
            // Teslimattan depo çıkışı siparişi okur (tutarlar ayrı izindedir).
            DependencyPermissions = [OrdersAccess.OrdersRead],
        },
        new(
            "warehouse.customs",
            "Gümrük sorumlusu",
            "Gümrük beyannamelerini ve satırlarını yönetir; vekâletleri ve stok kartlarını görüntüler.",
            [
                Permissions.DeclarationsRead, Permissions.DeclarationsWrite,
                Permissions.RegimesRead, Permissions.RegimesWrite,
                Permissions.AttorneysRead,
                Permissions.StockItemsRead,
            ]),
    ];

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddScoped<WarehouseStoreContext>();
        services.AddScoped<IRecordStore, FacilityRecordStore>();
        services.AddScoped<IRecordStore, ZoneRecordStore>();
        services.AddScoped<IRecordStore, LocationLevelRecordStore>();
        services.AddScoped<IRecordStore, LocationRecordStore>();
        services.AddScoped<IRecordStore, PowerOfAttorneyRecordStore>();
        services.AddScoped<IRecordStore, StockItemRecordStore>();
        services.AddScoped<IRecordStore, CustomsDeclarationRecordStore>();
        services.AddScoped<IRecordStore, CustomsDeclarationLineRecordStore>();
        services.AddScoped<IRecordStore, RegimeBindingRecordStore>();
        services.AddScoped<IRecordStore, LotRecordStore>();
        services.AddScoped<IRecordStore, StockMovementRecordStore>();
        services.AddScoped<IRecordStore, StockBalanceRecordStore>();
        services.AddScoped<IRecordStore, DockRecordStore>();
        services.AddScoped<IRecordStore, DockAppointmentRecordStore>();
        services.AddScoped<DockAppointmentGate>();
        services.AddScoped<Modulix.Modules.Crm.Contracts.Timeline.ICustomerTimelineSource, CustomsDeclarationTimelineSource>();
        services.AddScoped<Modulix.Modules.Crm.Contracts.Timeline.ICustomerTimelineSource, LotTimelineSource>();
        services.AddScoped<IRegistrationNoCheck, RegistrationNoCheck>();
        services.AddScoped<Dashboard.IWarehouseDashboard, WarehouseDashboard>();
        services.AddScoped<OrderIssueGate>();
        services.AddScoped<OrderIssueQueries>();
        services.AddScoped<Lifecycle.IOrderStockIssue, Lifecycle.OrderStockIssue>();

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
