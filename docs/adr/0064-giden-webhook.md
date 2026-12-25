# ADR-0064: Giden webhook (Ç11a.4, ADR-0039 dilim 4)

- **Durum:** Kabul edildi, 5 Aralık 2026 (Dilim 1 bu belgeyle birlikte teslim edilir). Sahip kararı: dış yönetilen servis (Svix vb.) değil, kendi altyapımız.
- **Karar:** Firma, modüllerin beyan ettiği **iş olaylarını** (ADR-0039) kendi HTTPS adresine imzalı, yeniden denemeli ve izlenebilir biçimde gönderebilir. Olay, olayla aynı işlemde uç nokta başına bir **teslim satırına** çevrilir (`core.webhooks` aboneliği); HTTP gönderimi işlem dışında, host'un tek zamanlayıcısındaki `core.webhooks-dispatch` işiyle yapılır. İmza **Standard Webhooks** biçimindedir. İç ağa istek gönderilemez (SSRF koruması kayıtta ve bağlantı anında).

## Seçenekler

| Seçenek | Artı | Eksi |
| --- | --- | --- |
| Yönetilen servis (Svix, Hookdeck) | Teslim, yeniden deneme, alıcı portalı hazır | Aylık ücret; olay verisi yurt dışındaki üçüncü tarafa çıkar (KVKK); on-prem tek imaj ilkesine uymaz |
| Abone HTTP'yi olay işleminin içinde yapsın | Ek tablo yok | Yavaş alıcı veritabanı işlemini ve olay dağıtıcısını tutar (abone ≤ 5 dk kuralı); yeniden deneme olay teslimine karışır, uç nokta başına durum izlenemez |
| **Teslim satırı + ayrı gönderim işi (seçildi)** | Olay işlemi kısa kalır; uç nokta başına deneme, durum ve geçmiş; mevcut outbox, hassas alan süzgeci ve zamanlayıcı (kilit, tenant bağlamı) yeniden kullanılır | İki yeni tablo ve migration |

## Karar

### Veri (`core` şeması, tenant tablosu, RLS, `ICompanyShared`)

- `core.WebhookEndpoints`: ad, `https` adresi, seçilen olay türleri (virgülle, sıralı), etkin, **şifreli sır** (Data Protection, amaç `Modulix.Webhooks.Secret.v1`; anahtar halkası veritabanında, bütün örneklerde ortak), oluşturan/değiştiren, sürüm (eşzamanlılık).
- `core.WebhookDeliveries`: uç nokta (silinince teslimleri de silinir), olay kimliği, tür, sürüm, **gövde** (açılışta sabitlenir), durum (`Pending`, `Succeeded`, `Failed`, `Cancelled`), deneme sayısı, sonraki/son deneme, son HTTP kodu, kısa hata (≤ 300; alıcının yanıt gövdesi saklanmaz), test işareti. `(TenantId, EndpointId, EventId)` tekildir: yeniden teslim edilen olay ikinci satır açmaz.
- Tenant dışa aktarma ve silme tabloları veritabanı kataloğundan bulduğu için kendiliğinden kapsar; sır dışa aktarımda şifreli kalır.

### Hangi olaylar, hangi veri

- Yalnızca `IModule.BusinessEvents` beyanları seçilebilir ve yalnızca **firmada açık modülün** olayları listelenir. Kayıt olayları (`RecordCreated/Updated/Deleted`) dışarı açılmaz: alan farkı taşırlar, kişisel veri ve hassas alan sızıntısı riski yüksektir.
- `core.webhooks` aboneliğinin türleri katalogda bütün iş olaylarıyla doldurulur (atama e-postası ve kural aboneliğiyle aynı kalıp); iş olayı yoksa abonelik yoktur. Abonelik **izin bildirmez**: hassas alanların değeri gönderilmez, adı `hiddenFields`'ta kalır (ör. kazanılan fırsatta `wonAmount`). Hassas alanları açmak ayrı bir yönetici kararıdır (dilim 3).
- Gövde: `{ type, version, id, timestamp, data: { entityKey, recordId, recordVersion, companyId, fields, hiddenFields } }`. `fields` iş olayının düz payload'ıdır. Gövde 64 KB'yi aşarsa `fields` boş gönderilir (alıcı kaydı API'den okur). Sıra garantisi yoktur; alıcı `recordVersion` ile sıralar.

### İmza ve teslim

- Başlıklar: `webhook-id` (olay kimliği; yeniden denemede değişmez, alıcı bununla tekilleştirir), `webhook-timestamp` (Unix saniye), `webhook-signature` = `v1,` + base64(HMAC-SHA256(sır, "{id}.{zaman}.{gövde}")). Sır `whsec_` + 32 rastgele baytın base64'üdür, sunucuda üretilir ve **yalnızca oluşturma yanıtında bir kez** döner; listede, günlükte ve denetim kaydında yoktur. Biçim Standard Webhooks kitaplıklarıyla doğrulanabilir (birim testi belirtimin örnek vektörünü kullanır).
- Başarı 2xx'tir. Diğer kod, zaman aşımı (10 sn) ve ağ hatası yeniden denenir: 1 dk, 5 dk, 30 dk, 2 sa, 5 sa, 10 sa, 10 sa; 8. denemeden sonra `Failed`. 3xx başarısızdır (yönlendirme izlenmez).
- `core.webhooks-dispatch` kuyruk işidir (dakikada bir; parti dolarsa 5 sn sonra; `Jobs:core.webhooks-dispatch:BatchSize`, varsayılan 20). Zamanlayıcı tenant bağlamını, tenant başına kilidi ve kaydı yapar. Gönderimden sonra kayıt yapılamazsa teslim yeniden gider (en az bir kez).
- Uç nokta kapatıldıysa yeni satır açılmaz, bekleyen satır zamanı gelince gönderilmeden `Cancelled` olur. Olayın modülü firmada kapandıysa da (`IModuleLicense.AllowsAsync`) satır açılmaz ve bekleyen `Cancelled` olur. Erişime kapalı firmada zamanlayıcı işi hiç çalıştırmaz.

### İç ağ engeli (SSRF)

- Kayıtta ve her gönderimde adres doğrulanır: mutlak `https`, kullanıcı bilgisi ve `#` yok, port 443 ya da ≥ 1024, `localhost`/`.local`/`.internal`/`.localdomain`/`.home.arpa` adları ve noktasız adlar reddedilir, IP yazılmışsa genel adres olmalı.
- Bağlantı anında (`SocketsHttpHandler.ConnectCallback`) ad **her bağlantıda** yeniden çözülür; adreslerden biri bile engelli aralıktaysa bağlantı kurulmaz ve bağlantı denetlenen adrese yapılır (DNS yeniden bağlama). Engelli aralıklar: 0/8, 10/8, 100.64/10, 127/8, 169.254/16 (bulut metadata), 172.16/12, 192.0.0/24, 192.0.2/24, 192.168/16, 192.88.99/24, 198.18/15, 198.51.100/24, 203.0.113/24, 224/4 ve üstü; IPv6'da `::`, `::1`, fc00::/7, fe80::/10, fec0::/10, ff00::/8, 2001:db8::/32, 6to4 (2002::/16), Teredo (2001::/32), NAT64 (64:ff9b::/96, 64:ff9b:1::/48), ::/80 ve IPv4 eşlenmiş adreslerin IPv4 karşılığı.
- Vekil sunucu kullanılmaz (vekil üzerinden bağlantı adres denetimini atlatırdı), çerez tutulmaz, yanıt gövdesi okunmaz.

### Yönetim ve yetki

- `/api/webhooks` (oturum + aktif tenant + `core.webhooks.manage`): `GET /events` (seçilebilir olaylar), `GET /`, `POST /` (201, sır bir kez), `PUT /{id}` (sürümle, eski sürüm 409), `DELETE /{id}?version=`, `POST /{id}/test` (örnek olay, hemen tek deneme, geçmişe "test" olarak yazılır), `GET /{id}/deliveries` (en yeni 100). Başka firmanın uç noktası 404'tür.
- İzin tek: `core.webhooks.manage` (okuma da yazma da; teslim geçmişi uç noktayı yöneten içindir). Seçilen olayları firmadan dışarı çıkardığı için ayrıcalıklı sayılır; varsayılan olarak yalnızca yönetici rolündedir.
- Firma başına en çok 10 uç nokta. Oluşturma, değiştirme ve silme `core.webhook` denetim kaydına yazılır (ad, adres, olaylar, etkin; sır yok).
- Çekirdek her zaman açık olduğundan lisans salt okunur evresi bu uçları etkilemez; olay tarafındaki modül denetimi yukarıdadır.

## Kapsam dışı (sonraki dilimler)

| Dilim | İçerik |
| --- | --- |
| 1b | Yönetim ekranı (Yönetim → Webhook'lar): liste, form, sırrı bir kez gösterme, test, teslim geçmişi; üç dilde metinler |
| 2 | **Yapıldı** (aşağıda "Dilim 2"). Ölçümler **yapıldı** (aşağıda "Ölçümler") |
| 3 | Alan seçimi ve çıkış vekili **yapıldı** (aşağıda "Dilim 3"). Kalan: yönetici onayıyla hassas alan açma (çekirdek olay dağıtıcısının yetki süzgecine dokunur; ayrı karar), olay sürümü seçimi (olayların bugün tek sürümü var), sabit çıkış IP belgesi. Ölçümler **yapıldı** (aşağıda "Ölçümler") |

## Dilim 2: sır yenileme, yeniden gönderme, otomatik kapatma, saklama

- **Sır yenileme:** `POST /api/webhooks/{id}/rotate-secret?version=` yeni sırrı üretir ve **bir kez** döner. Eski sır `WebhookRules.SecretOverlap` (24 saat) boyunca saklanır (`PreviousProtectedSecret`, `PreviousSecretExpiresAt`) ve bu sürede her teslim iki imza taşır: `webhook-signature: v1,<yeni> v1,<eski>` (Standard Webhooks; alıcı herhangi biri tutarsa kabul eder). Süre dolunca eski sır imzaya girmez. Geçiş sürerken ikinci yenileme bir önceki sırrı düşürür (en çok iki sır). Denetim kaydına yalnızca "Yenilendi" yazılır, sır yazılmaz.
- **Elle yeniden gönderme:** `POST /api/webhooks/{id}/deliveries/{deliveryId}/resend` yalnızca `Failed` ya da `Cancelled` teslimi sıraya geri alır (deneme sayısı sıfırlanır, gövde ve `webhook-id` aynı kalır; alıcı aynı kimlikle tekilleştirir). Bekleyen, başarılı ya da test teslimi ve kapalı uç nokta 422 döner.
- **Otomatik kapatma:** uç nokta art arda başarısız denemeleri sayar (`ConsecutiveFailures`; başarılı deneme sıfırlar). `WebhookRules.AutoDisableAfterFailures` (30) denemede uç nokta kapatılır (`AutoDisabledAt`), bekleyen teslimleri bir sonraki turda iptal olur, `core.webhook` denetim kaydına arka plan kaynağıyla yazılır ve uç noktayı son değiştiren kullanıcıya e-posta kuyruğa girer. Yönetici uç noktayı yeniden etkinleştirince sayaç ve işaret temizlenir. Test teslimleri sayaca girmez.
- **Saklama:** gönderim işi her turda süresi dolan satırları siler: başarılı ve iptal edilen teslim `SucceededRetention` (7 gün), başarısız teslim `FailedRetention` (30 gün) sonra. Süre son denemeden (yoksa açılıştan) sayılır; bekleyen satır silinmez.
- Yeniden gönderme de `core.webhook` denetim kaydına yazılır (olay türü ve kimliği). Otomatik kapatma e-postası yalnızca uç noktayı son değiştiren kullanıcıya gider; o kişi artık etkin üye değilse yalnızca denetim kaydı kalır. Sayaç iş turunda sürüm artırmadan yazılır: aynı anda yönetici uç noktayı değiştirirse tur eşzamanlılık hatasıyla geri alınır ve teslimler sonraki turda yeniden denenir (en az bir kez).
- Migration geriye uyumludur: `core.WebhookEndpoints`'e dört sütun (üçü boş bırakılabilir, sayaç varsayılanı 0).

## Dilim 3: alan seçimi ve çıkış vekili

- **Uç nokta başına alan seçimi:** `SaveWebhookEndpointRequest.FieldSelection` (`{ "olay türü": ["alan", ...] }`) uç noktanın o olayda alacağı alanları daraltır; `core.WebhookEndpoints.FieldSelection` sütununda sıralı JSON olarak saklanır. Seçim yalnızca seçili olaylar için ve olayın beyan ettiği alanlardan yapılır (bilinmeyen alan ya da boş liste 422, `fieldSelection`); bütün alanları seçmek "seçim yok" demektir ve saklanmaz. Seçimi olmayan olayın bütün alanları gider (önceki davranış); bu yüzden olay ileride yeni alan beyan ederse seçimi olmayan uç noktaya o alan da gider, daraltılmış uç noktaya gitmez. `GET /api/webhooks/events` her olayın alan listesini (`fields`) döner.
- Gövde teslim satırı açılırken uç noktanın seçimiyle kurulur ve sabitlenir; seçim sonradan değişirse bekleyen ve yeniden gönderilen teslimler eski gövdeyle gider. Seçilmeyen alan `fields`'ta da `hiddenFields`'ta da yer almaz. Seçim hassas alanı **açmaz**: yalnızca daraltır. Değişiklik denetim kaydına "Gönderilen alanlar" olarak yazılır.
- **Çıkış vekili:** `Webhooks:ProxyUrl` ayarlıysa istekler bu HTTP vekili üzerinden gider (on-prem ve sabit çıkış IP'si için). Bağlantı vekile kurulduğundan hedef adres bağlantı anında denetlenemez: gönderimden önce ad çözülüp engelli aralık denetlenir (ön denetim), DNS yeniden bağlamaya karşı asıl sınır vekilin kendi çıkış kuralıdır; vekil iç ağa çıkışı engelleyecek biçimde kurulmalıdır. Ayar boşken davranış değişmez (bağlantı anı denetimi).
- Migration geriye uyumludur: tek boş bırakılabilir sütun.

## Ölçümler

`Modulix.Webhooks` ölçümleri (`WebhookMetrics`); OpenTelemetry açıksa dışa aktarılır. Etiketlerde tenant, uç nokta kimliği, adres, olay kimliği ya da gövde yoktur.

| Ad | Tür | Etiket | Ne zaman |
| --- | --- | --- | --- |
| `modulix.webhooks.deliveries.attempts` | sayaç | `outcome` (`succeeded`, `retry`, `failed`, `cancelled`), `test` (`true`/`false`) | Her deneme (gönderim öncesi adres ya da sır hatası dahil) ve gönderilmeden iptal edilen her teslim |
| `modulix.webhooks.delivery.duration` | histogram (`s`) | `outcome` | Yalnızca taşıyıcıya giden gönderim; iptal ve gönderim öncesi hata girmez |
| `modulix.webhooks.endpoints.auto_disabled` | sayaç | yok | Uç nokta ardışık hatayla otomatik kapatıldığında |
| `modulix.webhooks.deliveries.enqueued` | sayaç | yok | Olaydan teslim satırı açıldığında (test teslimi sayılmaz) |
| `modulix.webhooks.deliveries.pending` | gauge | yok | Bekleyen (`Pending`) teslim sayısı; ileri tarihli yeniden denemeler ve test teslimleri dahil |
| `modulix.webhooks.deliveries.pending.age` | gauge (`s`) | yok | En eski bekleyen teslimin açılışından bu yana geçen süre (gözlem anında hesaplanır) |

Sayaçlar kayıttan önce artar: veritabanı kaydı geri alınırsa iş sonraki turda yinelenir ve yeniden sayılır.

Bekleyen ölçerleri: teslim işi (`core.webhooks-dispatch`) her tenant'ı kendi bağlamında ölçer ve değeri bellekte tutar; RLS'i aşan sorgu yoktur. Sınırlar:

- Birden çok uygulama örneğinde her örnek yalnızca kendi ölçtüğünü bildirir ve aynı tenant birden çok örnekte görünebilir: örnekler arasında toplanmaz, en büyüğü alınır.
- Yeniden başlatmadan sonra tenant'ın ilk turuna kadar değer 0'dır.
- Askıya alınan ya da silinen tenant'ın son değeri en çok 1 saat kalır (yenilenmeyen bildirim düşer).
- Aynı nedenle teslim işi bir tenant için tamamen durursa (iş kapalı, lisans, işçi çalışmıyor) kuyruğu 1 saat sonra 0 görünür: duran iş bu ölçerle değil iş ölçümleriyle (`modulix.jobs.last_completed_turn.age`) izlenir.
- Yaş teslimin açılışından ölçülür: geri çekilmeli yeniden denemeler yaşa girer; yeniden gönderime alınan teslim açılış tarihini korur.

## Sonuçlar

- Yeni modül iş olayı beyan edince olay kendiliğinden webhook'a seçilebilir; modül kodu değişmez.
- Alıcıya giden veri kullanıcı yetkisinden bağımsızdır (sistem kimliği); bu yüzden hassas alanlar varsayılan kapalıdır ve yönetim izni ayrıcalıklıdır. KVKK açısından firmanın kendi sistemine aktarımı firmanın sorumluluğundadır; ekran metni bunu belirtir (dilim 1b).
- Teslim satırları saklama süresi dolunca silinir (dilim 2). Aynı olayın iki düğümde aynı anda işlenmesi tekil dizinde kayıt hatası verir; olay dağıtıcısı teslimi yeniden dener ve ikinci denemede satır zaten vardır (en az bir kez korunur).
- Adresin sorgu dizesindeki belirteç (ör. Slack tarzı adres) yönetim izni olan herkese ve denetim kaydında görünür; gizli belirteç için adres yerine imza sırrı kullanılmalıdır.
- Data Protection anahtarı kaybolursa sır çözülemez: teslim "İmza sırrı çözülemedi" hatasıyla düşer, sır yenilenince (dilim 2) yeni teslimler yeniden imzalanır; çözülemeyen eski sır imzaya katılmaz.

## Testler

`WebhookRulesTests` (birim): adres doğrulaması, engelli/izinli IP'ler, Standard Webhooks örnek vektörü, sır rastgeleliği, gövde (gizli alan yok), geri çekilme ve `Failed`, 2xx/3xx. `WebhookTests` (entegrasyon): mutlu yol (sır bir kez, imza doğrulanır, `wonAmount` gizli, geçmiş, denetim, olay yeniden teslim edilse tek satır), hata (503 → yeniden deneme zamanı, kapatılan uç nokta yeni satır almaz, bekleyen `Cancelled`), doğrulama (ad, http, metadata IP, localhost, boş/bilinmeyen olay, 10 sınırı, eski sürüm 409, test gönderimi), gerçek taşıyıcı iç adrese bağlanmaz, tenant izolasyonu (B, A'nın uç noktasını göremez/değiştiremez/silemez/test edemez; A'nın olayı B'ye gitmez), yetki (izinsiz 403, oturumsuz 401), modül kapanınca olay listelenmez ve bekleyen teslim `Cancelled`.
