# ADR-0067: Firma e-posta ayarları ve gönderim kayıtları (dilim d1a-3)

- **Durum:** Kabul edildi, 11 Aralık 2026.
- **Bağlam:** E-posta kuyruğu ve dispatcher platformdadır (tenant bağlamsız, RLS dışı). Firmalar giden e-postada kendi görünen adını ve yanıt adresini istiyor, ayrıca kendi gönderimlerini izleyip başarısızı yeniden denemek istiyor.

## Kararlar

- **Global tablo:** ayarlar `platform.TenantEmailSettings`'te tutulur (firma başına tek satır, sürüm alanı). Dispatcher tenant bağlamı olmadan çalıştığı için tablo RLS dışındadır; bunun karşılığı olarak serviste her sorgu `TenantId` süzgeçlidir. Tablo tenant-export ve tenant-delete kapsamındadır.
- **Gönderen:** From adresi platformundur (SPF/DKIM ve kötüye kullanım riski); firma yalnızca görünen ad ve Reply-To tanımlar. Ayar kuyruğa yazarken değil gönderim anında uygulanır.
- **Platform e-postası:** `TenantId`'siz satıra (parola sıfırlama, davet vb.) firma ayarı asla uygulanmaz.
- **Gönderim kayıtları:** liste ve özet gövdesizdir (alıcı, konu, durum, sayaçlar, kısaltılmış hata); denetim kaydına da gövde girmez.
- **Yeniden deneme:** yalnızca `Failed` satır, satır başına en çok 3 el ile deneme; koşullu `ExecuteUpdate` ile (dispatcher yalnızca Pending talep eder, çakışmaz); güncelleme ve denetim kaydı tek transaction'dadır.
- **İzinler:** `core.email.read` (okuma), `core.email.manage` (ayar yazma, yeniden deneme).
- **Sonraya:** dilim 2 firma SMTP'si (sırların saklanması ayrı karar), dilim 3 posta kutuları.

## Sonuçlar ve riskler

- Platform tablosunda tenant süzgeci unutulursa RLS koruması yoktur; testler tenant izolasyonunu denetler ve yeni sorgu bu kurala uymalıdır.
- Firma yalnız ad ve Reply-To değiştirebildiği için sahte gönderen (spoofing) yüzeyi açılmaz; kendi alan adıyla gönderim dilim 2'ye kalır.
- Yeniden deneme sınırı kötü adreslere sonsuz döngüyü önler; sınır dolunca satır Failed kalır (409).
- Migration yalnızca yeni tablo ekler; geriye uyumludur, geri dönüş önceki sürüme dönmektir.

## Ek: firmaya özel SMTP (dilim 2)

- Firma kendi SMTP sunucusunu tanımlayabilir (`/api/email/smtp`). Parola şifreli saklanır; yanıtlarda ve tenant-export'ta yoktur.
- Sunucu adresi SSRF denetiminden geçer; özel/yerel ağ adresleri `Email:TenantSmtp:AllowPrivateNetworks` ile açılmadıkça reddedilir. İzinli portlar 25, 465, 587, 2525.
- Sınama hız sınırlıdır (3/dk, 20/saat). Sınanmadan etkinleştirme 409 döner; bilgi değişince ayar otomatik devre dışı kalır.
- Arıza durumunda platforma geri düşme yoktur: 3 ardışık hata ya da kimlik hatasında durum `Hata` olur, yöneticilere bir kez bildirim ve e-posta gider, iletiler kuyrukta bekler.
- Bu durumda From adresi firmanın kendi adresidir. Neden: sunucu yalnız kendi alan adı adına gönderime izin verir (SPF/DKIM/DMARC); platform adresiyle gönderilen ileti reddedilir ya da sahte gönderen sayılır. Bu, ADR'nin ilk dilimindeki "From platformundur" kuralının yalnız firma SMTP'si etkinken değişen hâlidir.
- Platform e-postaları (parola sıfırlama, davet vb.) her zaman platform sunucusundan gider; firma SMTP'si yalnız firmaya ait iletilerde kullanılır.

## Ek: gelen posta kutuları (dilim 3)

- Gelen posta kutuları `core.InboundMailboxes` tablosunda tutulur: dilim 1-2'deki firma e-posta ayarlarının (global tablo) aksine bu bir **RLS'li tenant tablosudur** (`ITenantEntity`, `TenantIsolationSql.AddTable`). Gerekçe: kutuyu okuyan iş tenant bağlamında çalışır (kayıt boru hattı, sorumlu üye, hedef kayıt aynı tenant'tadır); tablo RLS dışında olsaydı tenant süzgeci yalnızca uygulama koduna kalırdı. Firma dışa aktarma ve silme `TenantId` ile kapsar.
- Parola, SMTP parolasından ayrı bir `IDataProtector` amacıyla (purpose) şifrelenir; bir anahtarın sızması ötekini açmaz. Parola yanıtta, denetimde ve günlükte yoktur.
- İzinli portlar 143 ve 993; sunucu adresi SMTP ile aynı SSRF denetiminden geçer. Sınama hız sınırlıdır, sınanmadan etkinleştirme 409 döner.
- Sorumlu üye etkin üye olmalıdır (destek üyeliği değil); verilmezse işlemi yapan üye atanır.
- Alıcı işi (`IModuleJob`/host zamanlayıcısı) ve hedef portu (gelen iletiyi destek talebi gibi bir kayda çeviren sözleşme) sonraki PR'dadır; o zamana dek hedef listesi boştur ve kutu yalnızca tanımlanıp sınanır.

### Alıcı işi ve hedef portu (dilim 3b)

- Alıcı Core'un zamanlanmış işidir (`core.inbound-mail`, `IModuleJob`); yeni `BackgroundService` yazılmadı. Tenant kapsamını, kilidi ve kaydı host zamanlayıcısı yapar.
- Core, Destek ve CRM'e başvuramadığı için teslim `IInboundMailTarget` portuyla yapılır (`Modulix.Core.Contracts.Communication`); hedefi sahibi olan modül uygular ve DI'a kaydeder.
- Kimlik: her ileti ayrı bir tenant kapsamında, hedef modülün bildirdiği sistem kimliğiyle (`EventHandlingScope`, ör. `support.inbound-mail`) işlenir; izinler o kimliğin bildirdikleriyle sınırlıdır (destek hedefi: talep okuma, oluşturma, yazma ve yanıt; atama, kapatma, iç not yok). Kutunun sorumlu üyesi kaydın sahibi olarak kullanılır ve her turda etkinliği doğrulanır.
- Kayıt ve kontrol noktası aynı işlemde yazılır; hata sayacı ve `Error` durumu ayrı kapsamda kalıcıdır (tur geri alınsa da kaybolmaz).
- Bilinen risk: gönderen adresi (From) SPF/DKIM doğrulanmadan okunur. Talebin bildiren adresini ve talep numarasını bilen biri sahte gönderenle o talebe mesaj ekleyebilir; başka talebi okuyamaz ya da değiştiremez. `Authentication-Results` denetimi sonraki bir dilimde değerlendirilir.

- CRM hedefi `crm.lead` (kimlik `crm.inbound-mail`; izinler yalnızca `crm.leads.read` ve `crm.leads.create`): gönderenden müşteri adayı açar, sahip kutunun sorumlu üyesidir. Aynı e-postalı açık (dönüştürülmemiş, elenmemiş) aday varsa yeni aday açılmaz (`Skipped`; gönderen başına sel de böylece bire iner); teknik tekrar `(email-inbox, Message-ID)` çiftiyle (`Duplicate`) engellenir, migration gerekmedi.
- Bilinen risk (müşteri adayı hedefi): tekrar koruması gönderen adresi başınadır (aynı e-postalı açık aday varsa yeni aday açılmaz). Kutu adresini bilen biri her iletide farklı sahte gönderen kullanarak çok sayıda aday açtırabilir (turda en çok 50); veri sızmaz, mevcut kayıt değişmez. Kutu başına saatlik/günlük üst sınır sonraki bir dilimde değerlendirilir.
