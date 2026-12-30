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
}
