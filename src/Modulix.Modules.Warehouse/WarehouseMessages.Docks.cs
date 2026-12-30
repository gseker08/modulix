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
}
