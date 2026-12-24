using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Takvimden oluşturulan aktivitenin olay bağını kayıt boru hattına veren yuva: bağ aktiviteyle aynı kayıtta yazılır (çift aktivite oluşmaz).
/// Kapsamlıdır; yalnız gelen eşitleme adımı doldurur ve hemen temizler.
/// </summary>
internal sealed class CalendarActivityWriteSlot
{
    public Func<Activity, CalendarEventLink>? Link { get; set; }
}
