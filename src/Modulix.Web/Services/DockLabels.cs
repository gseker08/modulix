using Modulix.Shared.Lookups;
using Modulix.Shared.Warehouse;

namespace Modulix.Web.Services;

/// <summary>Rampa ve rampa randevusu ekranlarının etiket, rozet ve durum kuralları. Rozet tonları yalnızca mevcut tasarım sınıflarıdır.</summary>
public static class DockLabels
{
    public static IReadOnlyList<string> Statuses { get; } =
    [
        WarehouseAccess.AppointmentPlanned, WarehouseAccess.AppointmentAtGate, WarehouseAccess.AppointmentAtDock,
        WarehouseAccess.AppointmentCompleted, WarehouseAccess.AppointmentCancelled, WarehouseAccess.AppointmentNoShow,
    ];

    /// <summary>Randevu henüz sonuçlanmadı mı (düzenlenebilir, durumu ilerletilebilir).</summary>
    public static bool IsOpen(string status) =>
        status is WarehouseAccess.AppointmentPlanned or WarehouseAccess.AppointmentAtGate or WarehouseAccess.AppointmentAtDock;

    public static string Status(string status) => status switch
    {
        WarehouseAccess.AppointmentPlanned => Texts.Get("warehouse.appointments.status.planned"),
        WarehouseAccess.AppointmentAtGate => Texts.Get("warehouse.appointments.status.at-gate"),
        WarehouseAccess.AppointmentAtDock => Texts.Get("warehouse.appointments.status.at-dock"),
        WarehouseAccess.AppointmentCompleted => Texts.Get("warehouse.appointments.status.completed"),
        WarehouseAccess.AppointmentCancelled => Texts.Get("warehouse.appointments.status.cancelled"),
        WarehouseAccess.AppointmentNoShow => Texts.Get("warehouse.appointments.status.no-show"),
        _ => status,
    };

    public static string StatusBadge(string status) => status switch
    {
        WarehouseAccess.AppointmentAtGate => "stage-negotiation",
        WarehouseAccess.AppointmentAtDock => "stage-proposal",
        WarehouseAccess.AppointmentCompleted => "stage-won",
        WarehouseAccess.AppointmentCancelled => "stage-cancelled",
        WarehouseAccess.AppointmentNoShow => "stage-lost",
        _ => "stage-lead",
    };

    public static string Direction(string direction) => direction switch
    {
        WarehouseAccess.AppointmentInbound => Texts.Get("warehouse.appointments.direction.inbound"),
        WarehouseAccess.AppointmentOutbound => Texts.Get("warehouse.appointments.direction.outbound"),
        _ => direction,
    };

    /// <summary>Seçim kutusunun bütün sayfaları (süzgeç listeleri için). İzin ve kapsam sunucuda uygulanır; hata olursa liste boş kalır.</summary>
    public static async Task<IReadOnlyList<LookupItemDto>> OptionsAsync(ApiClient api, string lookupKey, Guid? parentId = null)
    {
        List<LookupItemDto> items = [];
        for (int page = 1; ; page++)
        {
            string url = $"/api/lookups/{lookupKey}/search?page={page}" + (parentId is { } parent ? $"&parentId={parent}" : string.Empty);
            ApiResult<LookupPageDto> result = await api.GetAsync<LookupPageDto>(url);
            if (result.Value is not { } chunk)
            {
                break;
            }

            items.AddRange(chunk.Items);
            if (items.Count >= chunk.TotalCount || chunk.Items.Count == 0)
            {
                break;
            }
        }

        return items;
    }
}
