# ADR-0060: İYS (İleti Yönetim Sistemi) entegrasyonu ve gerçek e-posta sağlayıcısı

- **Durum:** Önerildi (taslak), 28 Kasım 2026; İYS ve SMTP için **sahibin kararlarını bekliyor** (aşağıdaki "Açık kararlar"). **Dilim (b) teslim edildi** (sağlayıcıdan bağımsız teslim olayı webhook'u; bu karar bekleyen bir şeye dayanmaz).
- **Kaynak:** [ADR-0056](0056-musteri-yolculuklari.md) epik E3; `docs/pazarlama-isletim.md` ("Sağlayıcı bağlanmadan önce" şartları); [ADR-0025](0025-kampanya-ve-segment-yonetimi.md) (izin ve engelin tek sahibi Core).
- **Karar (önerilen):** İYS, Core'daki izin kaydının **dış bir yansımasıdır**, ikinci bir izin kaynağı değildir. İzin ve ret değişiklikleri outbox ile İYS'ye gönderilir; İYS'den gelen değişiklikler Core'daki izin kaydına `provider`/`iys` kaynağıyla yazılır. Gerçek e-posta, mevcut MailKit altyapısıyla `smtp` sağlayıcısı olarak eklenir.

## Bağlam

Bugün iletinin gitmesi `ICommunicationPreferences` kararına bağlıdır (izin, engel, konu). Gerçek gönderim açılırsa Türkiye'de ticari elektronik ileti için İYS kaydı ayrıca gerekir: marka (firma) adına alınan onay ve ret İYS'ye bildirilir; İYS'deki ret gönderimi engellemelidir. Bu ADR bu bağı tasarlar; İYS API ayrıntıları (uç nokta, alan adları, kimlik doğrulama, hız sınırı) **resmî İYS belgesinden doğrulanmadan koda geçirilmez**.

## Karar (öneri)

1. **Sözleşme:** `IIysGateway` (Core.Contracts, `Communication` ad alanı; `CoreContractsNamespaceRulesTests` listesine gerekçesiyle eklenir): izin kaydı gönder, İYS durumunu sorgula, değişiklikleri çek. Sonuç türleri `ProviderOutcome` ile aynı biçimde (kabul / geçici / kalıcı / belirsiz).
2. **Çıkış (Modulix → İYS):** izin değişikliği (`ConsentEvent`) ile aynı transaction'da outbox'a satır yazılır; arka plan işi sırayla gönderir, yeniden dener, belirsiz sonuçta kör yeniden deneme yapmaz. Kuyruk satırı adres saklamaz; adres gönderim anında `CommunicationPreference`'tan yeniden çözülür.
3. **Giriş (İYS → Modulix):** İYS'deki ret/onay farkı düzenli çekilir; ret `ConsentStatus.Denied` + `ConsentSources.Provider` olarak yazılır (yeniden onay yalnızca `CanReGrant` kaynaklarıyla, mevcut kural). İYS'de reddedilmiş alıcıya gönderim bu yolla engellenir.
4. **Firma yapılandırması:** İYS marka kodu ve erişim bilgisi tenant ayarıdır; **gizli bilgi koda ya da repoya yazılmaz** (mevcut gizli ayar mekanizması). Yapılandırılmamışsa İYS adımı atlanır ve gerçek gönderim kapalı kalır (`marketing.provider` = yok/test).
5. **Gönderim kapısı:** `smtp` sağlayıcısı yalnızca İYS (ya da hukukun "gerekmez" dediği durum) hazırken seçilebilir; geri dönen ileti ve şikâyet olayları engele çevrilmeden gerçek gönderim açılmaz (isletim belgesindeki şart korunur). `List-Unsubscribe` ve `List-Unsubscribe-Post` (RFC 8058) başlıkları sağlayıcıda yazılır.
6. **Sıra (dilimler):** (a) bu ADR ve kararlar; (b) olay işleme: bounce/şikâyet → engel (sağlayıcıdan bağımsız, imzalı webhook); (c) `smtp` sağlayıcısı + başlıklar, test sağlayıcısı arkasında; (d) `IIysGateway` + sahte uygulama + outbox gönderimi; (e) gerçek İYS istemcisi (belge ve erişim hazır olunca); (f) İYS'den çekme.
7. **Testler (her dilim):** mutlu yol, doğrulama, tenant izolasyonu (A'nın İYS ayarı/kuyruğu B'ye karışmaz), yetki.

## Açık kararlar (sahip)

1. **Hukuk:** hangi gönderimler İYS kaydı gerektirir (yalnızca ticari ileti mi; hizmet/işlem iletisi hariç mi)? Kayıt kimin adına (müşteri firma mı, Modulix mi) yapılır?
2. **İYS erişimi:** marka başına mı, aracı/hizmet sağlayıcı sıfatıyla mı bağlanılır; test (sandbox) ortamı ve erişim bilgileri kimde?
3. **Mevcut izinler:** İYS'ye geçmiş onaylar toplu aktarılır mı (kanıt gerekir), yoksa yalnızca yeni değişiklikler mi?
4. **SMTP:** tek paylaşımlı sunucu mu, tenant başına ayar mı? Gönderen alan adı doğrulaması (SPF/DKIM/DMARC) kimin sorumluluğunda?
5. **SMS:** kapsama alınacak mı (ayrı sağlayıcı kararı).

## Dilim (b) — teslim olayı webhook'u (teslim edildi)

- **Uç:** `POST /api/public/marketing/delivery/{provider}/events` (`IModulePublicEndpoints`; oturumsuz). Kimlik doğrulama HMAC-SHA256 imzasıdır: `X-Modulix-Timestamp` + `X-Modulix-Signature` (`v1=hex(HMAC(secret, "{zaman}.{gövde}"))`, 5 dakika tolerans). Algoritma `Core.Hosting.WebhookSignature`'a taşındı; sözleşme imza webhook'u aynı yardımcıyı kullanır (davranış değişmedi). Gizli anahtar `Marketing:Delivery:{Sağlayıcı}:WebhookSecret` yapılandırmasından gelir; yoksa uç o sağlayıcı için 404'tür. Hız sınırı `Marketing:Delivery:RateLimitPerMinute` (varsayılan 600, IP + sağlayıcı), gövde 16 KB.
- **Gövde (sağlayıcıdan bağımsız):** `{ type, channel, address, reference, note? }`. `type`: `hard-bounce`, `complaint`, `invalid-address` (başkası 400; yumuşak geri dönüş, açılma, tıklama bu dilimde işlenmez). `channel`: `email`, `sms`. `reference` `{tenant:N}.{rastgele}` biçimindedir; tenant buradan çözülür (gizli değil, doğrulama imzadadır). Gerçek sağlayıcı bağdaştırıcısı kendi yükünü bu biçime çevirir; giden iletiye bu referansı koymak dilim (c)'nin işidir.
- **Etki:** istek `marketing.delivery-webhook` sistem kimliğiyle (izin gerektirmez) kendi tenant kapsamında çalışır. Core'daki yeni sözleşme `IDeliverySuppressions` olayı `ICommunicationAdministration.SuppressAsync` ile engele çevirir (kaynak `provider`; aynı kanal, adres ve nedenle aktif engel varsa yenisi açılmaz, yani tekrar güvenlidir; denetim kaydı çekirdekte). Engel pazarlama kararında `suppressed:*` kodudur; gönderim durur.
- **Tenant izolasyonu:** olay yalnızca referanstaki tenant'a yazılır; yazılamayan (kapalı, salt okunur, erişime açık olmayan) tenant ve bilinmeyen tenant aynı 404'ü alır.
- **Testler:** `MarketingDeliveryWebhookTests` (entegrasyon, SQL Server gerektirir, CI koşar): mutlu yol ve tekrar, hatalı imza/zaman damgası/gövde/tür/kanal/adres/sağlayıcı, tenant izolasyonu, yetki (oturumsuz ama imzalı; engelleri izinsiz kullanıcı göremez). `DeliveryEventsTests` (birim).
- **Bilerek yapılmadı:** olay kimliğiyle tekilleştirme tablosu (engel zaten idempotent; gereksiz tablo ve RLS yükü), yumuşak geri dönüş sayacı, açılma/tıklama, gerçek sağlayıcı yükü eşlemesi, giden iletiye referans yazılması ve arayüz (dilim c ve sonrası).

## Yapılmadı / sınırlar

İYS çağrısı, `smtp` sağlayıcısı ve arayüz yoktur; dilimler (c)–(f) açık kararları bekler.
