using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.SharedRecords;

namespace Modulix.Modules.Warehouse;

/// <summary>Rampa ve rampa randevusu tanımları (izinler, kayıt türleri, denetim alanları).</summary>
public sealed partial class WarehouseModule
{
    public static partial class Permissions
    {
        public const string DocksRead = "warehouse.docks.read";
        public const string DocksWrite = "warehouse.docks.write";
        public const string AppointmentsRead = "warehouse.appointments.read";
        public const string AppointmentsWrite = "warehouse.appointments.write";
    }

    public static partial class Entities
    {
        public const string Dock = "warehouse.dock";
        public const string DockAppointment = "warehouse.dock-appointment";
    }

    /// <summary>Randevu yönü.</summary>
    public static class AppointmentDirections
    {
        public const string Inbound = "inbound";
        public const string Outbound = "outbound";
    }

    /// <summary>Randevu durumu. Planlandı, Kapıda ve Rampada rampanın aralığını tutar; diğerleri serbest bırakır.</summary>
    public static class AppointmentStatuses
    {
        public const string Planned = "planned";
        public const string AtGate = "at-gate";
        public const string AtDock = "at-dock";
        public const string Completed = "completed";
        public const string Cancelled = "cancelled";
        public const string NoShow = "no-show";

        public static IReadOnlyList<string> Open { get; } = [Planned, AtGate, AtDock];
    }
}

internal static class DockDefinitions
{
    public static IReadOnlyList<PermissionDefinition> Permissions { get; } =
    [
        new(WarehouseModule.Permissions.DocksRead, "Rampaları görüntüler", "Rampalar"),
        new(WarehouseModule.Permissions.DocksWrite, "Rampa ekler, düzenler ve siler", "Rampalar"),
        new(WarehouseModule.Permissions.AppointmentsRead, "Rampa randevularını görüntüler", "Rampa randevuları"),
        new(WarehouseModule.Permissions.AppointmentsWrite, "Rampa randevusu oluşturur, düzenler ve durumunu ilerletir", "Rampa randevuları"),
    ];

    /// <summary>Depo sorumlusu rol şablonuna eklenen izinler.</summary>
    public static IReadOnlyList<string> ManagerPermissions { get; } = [.. Permissions.Select(p => p.Key)];

    public static IReadOnlyList<CustomizableEntity> CustomizableEntities { get; } =
    [
        new(WarehouseModule.Entities.Dock, "Rampa"),
        new(WarehouseModule.Entities.DockAppointment, "Rampa randevusu"),
    ];

    private const string DockFacility = "warehouse.dock.facility";
    private const string AppointmentFacility = "warehouse.dock-appointment.facility";
    private const string AppointmentDock = "warehouse.dock-appointment.dock";
    private const string AppointmentParty = "warehouse.dock-appointment.party";

    /// <summary>Tesis, rampa (tesise bağlı) ve firma seçimleri.</summary>
    public static IReadOnlyList<LookupDefinition> Lookups { get; } =
    [
        Facility(DockFacility, WarehouseModule.Entities.Dock),
        Facility(AppointmentFacility, WarehouseModule.Entities.DockAppointment),
        new(AppointmentDock, WarehouseModule.Entities.DockAppointment, "dockId", "Rampa", LookupTargetKind.Record, WarehouseModule.Entities.Dock)
        {
            LabelFields = ["code", "name"],
            SearchDescription = "Rampa kodu ve adı",
            DependsOnField = "facilityId",
            DependsOnFilter = "facilityId",
            DependsOnHint = "Önce tesisi seçin; rampa o tesisin rampalarıyla sınırlanır.",
        },
        new(AppointmentParty, WarehouseModule.Entities.DockAppointment, "partyId", "Firma", LookupTargetKind.Record, SharedEntities.Party)
        {
            LabelFields = ["name"],
            SecondaryFields = ["city", "taxNumber"],
            SearchDescription = "Ünvan, vergi numarası, e-posta, telefon ve şehir",
        },
    ];

    private static LookupDefinition Facility(string key, string source) =>
        new(key, source, "facilityId", "Tesis", LookupTargetKind.Record, WarehouseModule.Entities.Facility)
        {
            LabelFields = ["code", "name"],
            SearchDescription = "Tesis kodu ve adı",
        };

    public static IReadOnlyList<AuditedEntity> AuditedEntities { get; } =
    [
        new(WarehouseModule.Entities.Dock, "Rampa", WarehouseModule.Permissions.DocksRead, new Dictionary<string, string>
        {
            ["facilityId"] = "Tesis", ["code"] = "Kod", ["name"] = "Ad", ["description"] = "Açıklama", ["isActive"] = "Etkin",
        }, "name")
        {
            References = new Dictionary<string, string> { ["facilityId"] = WarehouseModule.Entities.Facility },
        },
        new(WarehouseModule.Entities.DockAppointment, "Rampa randevusu", WarehouseModule.Permissions.AppointmentsRead, new Dictionary<string, string>
        {
            ["direction"] = "Yön", ["facilityId"] = "Tesis", ["dockId"] = "Rampa", ["startsAt"] = "Başlangıç", ["durationMinutes"] = "Süre (dk)",
            ["endsAt"] = "Bitiş", ["partyId"] = "Firma", ["plate"] = "Plaka", ["driverName"] = "Şoför", ["driverPhone"] = "Şoför telefonu",
            ["palletCount"] = "Palet", ["reference"] = "Referans", ["note"] = "Not", ["status"] = "Durum", ["arrivedAt"] = "Varış",
            ["dockedAt"] = "Rampaya alınma", ["completedAt"] = "Tamamlanma",
        }, "plate")
        {
            References = new Dictionary<string, string>
            {
                ["facilityId"] = WarehouseModule.Entities.Facility, ["dockId"] = WarehouseModule.Entities.Dock, ["partyId"] = SharedEntities.Party,
            },
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["direction"] = new Dictionary<string, string>
                {
                    [WarehouseModule.AppointmentDirections.Inbound] = "Giriş", [WarehouseModule.AppointmentDirections.Outbound] = "Çıkış",
                },
                ["status"] = new Dictionary<string, string>
                {
                    [WarehouseModule.AppointmentStatuses.Planned] = "Planlandı", [WarehouseModule.AppointmentStatuses.AtGate] = "Kapıda",
                    [WarehouseModule.AppointmentStatuses.AtDock] = "Rampada", [WarehouseModule.AppointmentStatuses.Completed] = "Tamamlandı",
                    [WarehouseModule.AppointmentStatuses.Cancelled] = "İptal edildi", [WarehouseModule.AppointmentStatuses.NoShow] = "Gelmedi",
                },
            },
        },
    ];
}
