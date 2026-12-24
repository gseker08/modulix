# ADR-0076: Takvim sağlayıcısından anlık bildirim

- **Durum:** Kabul edildi, 24 Aralık 2026.
- **Bağlam:** Takvimden CRM'e dönüş `crm.calendar-sync` işinin 5 dakikalık yoklamasıyla çalışıyor. Google `events.watch` ve Microsoft Graph abonelikleri değişikliği hemen bildirebilir; bunun için oturumsuz bir uç ve aboneliklerin ömrünü yöneten bir kayıt gerekir.

## Kararlar

- **K1 Tenant adrestedir:** `POST /api/public/crm/calendar-notify/{tenant}/{google|microsoft}`, `tenant` = Guid "N". Kapsam `IPublicTenantScopes` ile açılır; kimlik doğrulama kanal kimliği ve geri gönderilen sırdır.
- **K2 Sırrın yalnız özeti saklanır:** 32 rastgele bayt (base64url); `crm.CalendarChannels` yalnız SHA-256 özetini tutar, karşılaştırma sabit sürelidir. Özet tenant dışa aktarımına girmez; sır ve başlıklar loglanmaz.
- **K3 Bilinmeyen ya da yanlış için 202:** bilinmeyen firma ya da kanal, yanlış sır, kapalı ya da salt okunur lisans aynı boş 202'dir (varlık sızdırılmaz, sağlayıcı yeniden denemez). Gövde 64 KB ve 50 öğeyle sınırlıdır (aşımda 413); hız sınırı IP + sağlayıcı + tenant başına dakikada 600'dür (429).
- **K4 Bildirim yalnız işaretler:** uç bağlantıya `NotifiedAt` yazar; sağlayıcıyı çağırmaz, aktivite yazmaz, bildirim gövdesindeki veriye güvenmez.
- **K5 Ayrı iş, ortak kilit:** `crm.calendar-notify` (15 sn) yalnız işaretli bağlantıları eşitler. `ModuleJobDefinition.LockKey` iki işi aynı kilide (`crm.calendar-sync`) bağlar; aynı bağlantı iki işte birden işlenmez. `LockWait` tanımlıysa iş dolu kilidi o kadar bekler. Damga, takvim okunmadan önce ve yalnız okunan değer duruyorsa temizlenir; son 30 saniyede denenmiş bağlantı bekletilir (kota).
- **K6 Yoklama yedektir:** 300 saniyelik iş değişmez. Abonelikleri de o kurar ve yeniler (ömür 3 gün, 24 saatten az kalınca; Google'da yeni kanal ve eskisini durdurma, Graph'ta `PATCH`, 404 ise yeniden kurma). Kurma hatası bağlantıyı hatalı saymaz; yaklaşık 1 saat sonra yeniden denenir.
- **K7 İsteğe bağlı:** `CalendarSync:PublicBaseUrl` (yalnız mutlak https) boşken abonelik kurulmaz ve sağlayıcıya ek çağrı yapılmaz.

## Kabul edilen riskler ve açık noktalar

- Bağlantı kesilince ya da gelen yön kapanınca satır silinir, sağlayıcı çağrılmaz; abonelik süresi dolana kadar (en çok 3 gün) gelen bildirim yok sayılır.
- Graph `lifecycleNotificationUrl` kullanılmaz; kaybolan bildirim yoklamayla telafi edilir.
- Hız sınırı iki katmanlıdır: yol başına (`CrmCalendarNotifyPublic:RateLimitPerMinute`, 600) ve tenant çözümünden önce IP + sağlayıcı başına (`CrmCalendarNotifyPublic:IpRateLimitPerMinute`, 3000; sunucu başına pay). IP sınırı, sağlayıcının ortak adreslerinden gelen meşru trafik için bilerek yüksektir; bu sınırın altındaki istekler ve çok adresten dağıtık sel kabul edilen risktir.
- Ters vekil arkasında `ForwardedHeaders` yapılandırılmamışsa (ADR-0054, `docs/tenant-isletim.md`) bütün bildirimler vekilin IP'sinden sayılır: IP sınırı bütün firmaların ortak kotası olur ve sahte yük meşru bildirimleri 429'a düşürebilir. 429 alan bildirim kaybolabilir (sağlayıcının 429'da yeniden denediği doğrulanmadı); 5 dakikalık yoklama telafi eder.
- `crm.calendar-notify` genel adres olmasa da her CRM firması için zamanlanır; adres kullanılmayan kurulumda kapatılması önerilir.
