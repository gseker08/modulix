using Modulix.Core.Contracts.Localization;

namespace Modulix.Modules.Warehouse;

internal static partial class WarehouseMessages
{
    /// <summary>Rampa kayıtları.</summary>
    public static class Dock
    {
        public static ServerMessage CodeFormat =>
            ServerMessage.Of("warehouse.server.dock.code-format", "Kod yalnızca harf, rakam, tire ve alt çizgi içerebilir.");

        public static ServerMessage CodeTaken =>
            ServerMessage.Of("warehouse.server.dock.code-taken", "Bu kod tesisteki başka bir rampada kullanılıyor.");

        public static ServerMessage OpenAppointments =>
            ServerMessage.Of("warehouse.server.dock.open-appointments", "Açık randevusu olan rampa pasifleştirilemez.");

        public static ServerMessage HasAppointments =>
            ServerMessage.Of("warehouse.server.dock.has-appointments", "Randevusu olan rampa silinemez.");

        public static ServerMessage FacilityHasDocks =>
            ServerMessage.Of("warehouse.server.dock.facility-has-docks", "Tesise bağlı rampalar var; önce onları silin.");
    }

    /// <summary>Rampa randevuları.</summary>
    public static class Appointment
    {
        public static ServerMessage ModuleOnly =>
            ServerMessage.Of("warehouse.server.appointment.module-only", "Rampa randevusu yalnızca randevu ekranından yazılır; randevu silinmez, iptal edilir.");

        public static ServerMessage DockNotFound =>
            ServerMessage.Of("warehouse.server.appointment.dock-not-found", "Rampa bulunamadı.");

        public static ServerMessage PartyNotFound =>
            ServerMessage.Of("warehouse.server.appointment.party-not-found", "Firma bulunamadı.");

        public static ServerMessage FacilityInactive =>
            ServerMessage.Of("warehouse.server.appointment.facility-inactive", "Pasif tesise randevu verilemez.");

        public static ServerMessage DockOfOtherFacility =>
            ServerMessage.Of("warehouse.server.appointment.dock-other-facility", "Rampa seçilen tesise ait değil.");

        public static ServerMessage DockInactive =>
            ServerMessage.Of("warehouse.server.appointment.dock-inactive", "Pasif rampaya randevu verilemez.");

        public static ServerMessage Overlap =>
            ServerMessage.Of("warehouse.server.appointment.overlap", "Bu rampada seçilen saat aralığında başka bir randevu var.");

        public static ServerMessage StartInPast =>
            ServerMessage.Of("warehouse.server.appointment.start-in-past", "Başlangıç bugünden önce olamaz.");

        public static ServerMessage PlateRequired =>
            ServerMessage.Of("warehouse.server.appointment.plate-required", "Araç kapıdayken ve rampadayken plaka zorunludur.");

        public static ServerMessage InvalidTransition =>
            ServerMessage.Of("warehouse.server.appointment.invalid-transition", "Randevu bu durumdan seçilen duruma geçirilemez.");

        public static ServerMessage NotStartedYet =>
            ServerMessage.Of("warehouse.server.appointment.not-started-yet", "Başlangıç saati geçmeden randevu gelmedi olarak işaretlenemez.");

        public static ServerMessage DockOccupied =>
            ServerMessage.Of("warehouse.server.appointment.dock-occupied", "Rampada başka bir araç var.");

        public static ServerMessage Closed =>
            ServerMessage.Of("warehouse.server.appointment.closed", "Sonuçlanmış randevu değiştirilemez.");

        public static ServerMessage FieldLocked =>
            ServerMessage.Of("warehouse.server.appointment.field-locked", "Bu alan randevunun bu durumunda değiştirilemez.");
    }
}
