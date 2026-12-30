using Modulix.Core.Contracts.Modules;

namespace Modulix.Modules.Warehouse;

/// <summary>Rampa ve rampa randevusu formlarının varsayılan düzeni (ADR-0021); firma Form tasarımı ekranından özelleştirir.</summary>
public static class DockForms
{
    private const string General = FormDefinition.DefaultTab;
    private const string Extras = FormDefinition.ExtrasSection;

    public static IReadOnlyList<FormDefinition> All { get; } =
    [
        new(WarehouseModule.Entities.Dock, "Rampa",
        [new(General, "Genel bilgiler"), new("ayrintilar", "Açıklama ve ek bilgiler")],
        [
            new("temel", "Temel bilgiler", "warehouse"),
            new("aciklama", "Açıklama", "message-square", Tab: "ayrintilar"),
            new(Extras, "Ek bilgiler", "square-pen", Tab: "ayrintilar"),
        ],
        [
            new("facilityId", "Tesis", "temel", 6, Required: true, Fixed: true),
            new("isActive", "Etkin", "temel", 6, Fixed: true),
            new("code", "Rampa kodu", "temel", 4, Required: true, Fixed: true),
            new("name", "Rampa adı", "temel", 8, Required: true, Fixed: true),
            new("description", "Açıklama", "aciklama", 12),
        ]),

        new(WarehouseModule.Entities.DockAppointment, "Rampa randevusu",
        [new(General, "Randevu"), new("arac", "Araç ve yük")],
        [
            new("zaman", "Rampa ve zaman", "calendar"),
            new("arac", "Araç ve şoför", "users", Tab: "arac"),
            new("yuk", "Yük ve not", "package", Tab: "arac"),
            new(Extras, "Ek bilgiler", "square-pen", Tab: "arac"),
        ],
        [
            new("direction", "Yön", "zaman", 4, Required: true, Fixed: true),
            new("facilityId", "Tesis", "zaman", 4, Required: true, Fixed: true),
            new("dockId", "Rampa", "zaman", 4, Required: true, Fixed: true),
            new("startsAt", "Başlangıç", "zaman", 6, Required: true, Fixed: true),
            new("durationMinutes", "Süre (dk)", "zaman", 6, Required: true, Fixed: true),
            new("partyId", "Firma", "zaman", 12),
            new("plate", "Plaka", "arac", 4),
            new("driverName", "Şoför", "arac", 4),
            new("driverPhone", "Şoför telefonu", "arac", 4),
            new("palletCount", "Palet", "yuk", 4),
            new("reference", "Referans", "yuk", 8),
            new("note", "Not", "yuk", 12),
        ]),
    ];
}
