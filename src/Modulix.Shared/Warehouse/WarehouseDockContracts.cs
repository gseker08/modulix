namespace Modulix.Shared.Warehouse;

/// <summary>Rampa ve rampa randevusu anahtarları (arayüz için); sunucudaki <c>WarehouseModule</c> ile aynıdır.</summary>
public static partial class WarehouseAccess
{
    public const string DocksRead = "warehouse.docks.read";
    public const string DocksWrite = "warehouse.docks.write";
    public const string AppointmentsRead = "warehouse.appointments.read";
    public const string AppointmentsWrite = "warehouse.appointments.write";

    public const string DockEntityKey = "warehouse.dock";
    public const string DockAppointmentEntityKey = "warehouse.dock-appointment";

    public const string AppointmentInbound = "inbound";
    public const string AppointmentOutbound = "outbound";

    public const string AppointmentPlanned = "planned";
    public const string AppointmentAtGate = "at-gate";
    public const string AppointmentAtDock = "at-dock";
    public const string AppointmentCompleted = "completed";
    public const string AppointmentCancelled = "cancelled";
    public const string AppointmentNoShow = "no-show";

    public const string DockFacilityLookup = "warehouse.dock.facility";
    public const string AppointmentFacilityLookup = "warehouse.dock-appointment.facility";
    public const string AppointmentDockLookup = "warehouse.dock-appointment.dock";
    public const string AppointmentPartyLookup = "warehouse.dock-appointment.party";
}

/// <summary>
/// Randevu durum geçişi (<c>check-in</c>, <c>dock</c>, <c>complete</c>, <c>cancel</c>, <c>no-show</c>). Sürüm zorunludur; plaka ve şoför
/// bilgisi yalnızca <c>check-in</c> isteğinde dikkate alınır ve isteğe bağlıdır (boşsa kayıttaki değer kalır).
/// </summary>
public sealed record DockAppointmentActionRequest(long? Version = null, string? Plate = null, string? DriverName = null, string? DriverPhone = null);
