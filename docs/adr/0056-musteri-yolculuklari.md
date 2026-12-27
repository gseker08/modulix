# ADR-0056: Müşteri yolculukları ve ortak akış modeli

- **Durum:** Kabul edildi (23 Kasım 2026; taslak #567 birleşti, öneriler geçerli). Uygulama durumu en altta.
- **Kaynak:** `docs/crm-eksik-surecler-epicleri.md` E4 (müşteri yolculukları) ve E6 (görsel süreç tasarımcısı); `docs/oncelikli-isler.md` A3-R5.
- **İlgili kararlar:** ADR-0027 (kural ve iş akışı altyapısı), ADR-0025 (iletişim izni, sıklık, çıkış, konu), ADR-0044 (modül sözleşme projeleri), ADR-0046 (modül zamanlanmış işi), ADR-0049 (belge numaralama).

## Problem

Modulix'te segment ve tek seferlik kampanya çalıştırması var. Zamanla ilerleyen çok adımlı bir yolculuk yok: kişi bir koşulla girer
(segmente girme, form doldurma, aday oluşma), adımlardan geçer (ileti gönder, bekle, koşula göre dallan, görev aç, sahibine bildir)
ve çıkış koşuluyla (abonelikten çıkma, fırsata dönüşme) her adımda çıkarılır. Aynı kişi aynı yolculuğa aynı anda bir kez girer; her
gönderim izin denetiminden geçer.

## Mevcut zemin (kodda doğrulandı)

- **Akış motoru ADR-0027'de hazır:** kalıcı adımlar (`AutomationRunSteps`), bekleme (`core.flow.wait`, 4c-4), adım koşuluyla dallanma
  (`AutomationActionStep.When`, 4c-5), akışı bitirme (`core.flow.stop`), onay bekleme, sürümlenmiş kural (`AutomationRuleVersions`:
  yayınlanmış sürüm değişmez; çalışan örnek başlatıldığı sürümle biter), tekilleştirme anahtarı, kiralı çalışma, deneme ve iptal.
- **Eksik olan:** (a) kişiyi yolculuğa **kaydeden** model ve "aynı anda bir kez" kuralı, (b) pazarlama iletisi gönderen akış aksiyonu,
  (c) segmente girişi algılayan tetikleyici, (d) yolculuk düzeyinde çıkış koşulu, (e) yolculuk raporu.
- **Pazarlama zemini:** `IMessageProvider` (`Modulix.Modules.Marketing.Contracts`) ve `fake` sağlayıcı, `ICommunicationPreferences`
  (izin kararı), `IFrequencyLimiter`, `IOptOutRecorder`, abonelikten çıkma bağlantısı, `ISegmentEngine`, iletişim konuları.
  Gerçek sağlayıcı ve İYS epik E3'tedir (hukuk ve sağlayıcı kararı bekliyor); yolculuk `fake` ile önceden yapılır.

## Karar önerisi

1. **Ayrı yolculuk motoru kurulmaz.** Yolculuk, ADR-0027 kural sürümünün bir **kullanım biçimidir**: adımlar kuralın aksiyon
   adımlarıdır (bekle, dallan, bitir, bildir, görev aç mevcut; "yolculuk iletisi gönder" yeni). ADR-0027 4c-4'teki gerekçe aynen geçerlidir:
   ikinci bir yürütme, tekilleştirme ve izleme yolu risk getirir, kullanıcıya fazladan bir şey vermez.
2. **Yolculuk kaydı Pazarlama modülünündür** (`marketing.Journeys`): ad, açıklama, hedef türü (`Person`/`Company`/`Lead`), giriş kaynağı,
   yeniden giriş politikası, çıkış koşulu, durum (`Draft`/`Active`/`Paused`/`Archived`) ve bağlı kural kimliği. Kural sürümü
   (adımlar) Core'dadır; yolculuk kaydı kuralı yönetir. Pazarlama Core'un kural servisini kullanır, Core pazarlamayı tanımaz.
3. **Kayıt (enrollment) tablosu:** `marketing.JourneyEnrollments` (JourneyId, hedef türü ve kimliği, kural sürümü kimliği, `Status`:
   `Active`/`Completed`/`Exited`, `EnteredAt`, `ExitedAt`, `ExitReason`, otomasyon çalışması kimliği). "Aynı anda bir kez" kuralı
   `UNIQUE(TenantId, JourneyId, TargetId) WHERE Status = 'Active'` filtreli benzersiz indeksle sağlanır. Yeniden giriş politikası:
   `Never` (varsayılan), `AfterExit` (çıkıştan sonra), `AfterCompletion` (tamamlandıktan sonra).
4. **Giriş (dilim 1):** segmente girme. Yayımlanmış dinamik segment, planlı işte (`IModuleJob`, ADR-0046) yenilenir; önceki üyelerle fark,
   **yeni girenler** için kayıt açar ve `marketing.journey.entered` iş olayını yayınlar (DomainEvent tetikleyicisi; kural bu olayla
   çalışır). Form doldurma ve aday oluşması sonraki dilimde, aynı olay yoluyla gelir (kaynak başka, sözleşme aynı).
5. **İleti gönderme aksiyonu:** `marketing.journey.send` (Pazarlama kaydeder): içerik sürümü ve kanal parametresi; her gönderimde
   izin kararı (`ICommunicationPreferences.EvaluateManyAsync`, konu dahil), sıklık sınırı, çıkış kaydı ve abonelikten çıkma bağlantısı
   kampanya çalıştırmasıyla **aynı kurallarla** uygulanır (kural kopyalanmaz; ortak servis kullanılır). Reddedilen ileti hata değil
   `Skipped` + gerekçe kodudur ve yolculuk sürer. Dilim 1-2'de yalnızca `fake` sağlayıcı.
6. **Çıkış koşulu yolculuk düzeyindedir** (`ConditionNode`): her adımdan önce değerlendirilir; sağlanırsa kayıt `Exited` olur, kalan adımlar
   atlanır. Abonelikten çıkma (pazarlama ya da tüm kanallar) koşulsuz çıkıştır. Adım koşulu (`When`) dallanma içindir, çıkış için değil.
7. **Yetki ve denetim:** izinler `marketing.journeys.read|write|publish`; yayın, kuralın "yayınlayanın izin altkümesi" kimliğiyle (ADR-0027)
   çalışır. Yolculuk yayını, duraklatma ve kayıtların elle çıkarılması denetim kaydına yazılır. Kayıt hedefi kişi/firma olduğundan
   veri kapsamı okumada uygulanır; tenant izolasyonu `TenantId` + RLS.
8. **Ortak akış modeli (E6):** görsel tasarımcı **ayrı model değildir**; aynı kural sürümü JSON'unu (tetikleyici → koşul → adımlar) çizer.
   Dilim 1: salt okunur akış çizimi (hem otomasyon kuralı hem yolculuk için); sonra düzenleme; sonra sürüm ve deneme çalıştırması (`/preview`).

## Dilimler

| Dilim | İçerik | Karar gerekir mi |
|-------|--------|------------------|
| 1 | `marketing.Journeys`, `marketing.JourneyEnrollments` (migration + RLS), yolculuk kaydı uçları, segment girişi ve `marketing.journey.entered` olayı, mimari/birim/entegrasyon testleri | Hayır (bu ADR'nin onayı) |
| 2 | `marketing.journey.send` (fake), çıkış koşulu, bekle/bitir ile uçtan uca yolculuk, kayıt listesi ve elle çıkarma | Hayır |
| 3 | Dallanma: yanıt/açıldı/dönüşüm koşulları (yanıt kaydı `CampaignResponse` mevcut; "açtı" bilgisi gerçek sağlayıcı webhook'u ister, E3) | Kısmen (E3) |
| 4 | Yolculuk raporu: adım dönüşümü, çıkış nedenleri | Hayır |
| E6-1 | Kuralı/yolculuğu salt okunur akış olarak çizme | Hayır |

## Açık kararlar (öneriyle ilerlenir)

1. **Yolculuk kaydı Core'da mı Pazarlama'da mı?** Öneri: Pazarlama (iletişim izni, segment ve içerik oradadır; Core sektörden bağımsız kalır).
2. **Segmente giriş nasıl algılanır?** Öneri: planlı yenileme + üye farkı (basit, mevcut `ISegmentEngine`'i kullanır; gecikme tarama aralığı kadardır).
   Alternatif: kayıt değişikliği olaylarıyla anlık değerlendirme (karmaşık, maliyetli).
3. **Hedef kişi mi firma mı?** Öneri: yolculuk hedef türüne bağlıdır (segmentle aynı); ileti çözümlemesi kampanyadaki alıcı çözümleyiciyle yapılır.
4. **Bekleme iş günü takvimi:** ADR-0027 4d'de takvim ortaklaştırması bekliyor; dilim 2'de takvim günü, iş günü sonra.
5. **Kayıt saklama süresi:** otomasyon çalışması saklamasıyla (90/180 gün) uyumlu; kayıt satırı yolculuk raporu için daha uzun tutulabilir (E5 saklama politikası kararı bekliyor).
6. **Eşzamanlı yolculuklar:** bir kişi birden çok yolculukta olabilir; ortak sıklık sınırı (`IFrequencyLimiter`) toplam baskıyı sınırlar.

## Bilerek yapılmayacaklar

Paralel kol, döngü, iç içe blok (ADR-0027 4c-5 ile aynı gerekçe), gerçek sağlayıcı ve İYS (E3), yapay zekâ ile yolculuk önerisi (E7),
yolculuklar arası geçiş (bir yolculuğun sonunda diğerine alma; ilk sürümde elle ya da olayla).

## Testler (her dilimde)

Mutlu yol, hata/doğrulama (geçersiz çıkış koşulu, yayınsız yolculuğa kayıt, çift giriş), tenant izolasyonu (A'nın yolculuğu ve kayıtları B'de yok;
farklı tenant aynı hedefi bağımsız kaydeder), yetki (yazma/yayın izni olmayan yolculuk açamaz/yayınlayamaz; kapsam dışı kayıt görünmez).
Mimari: yeni tablo `TableInventoryTests` ve RLS politikasına eklenir; Pazarlama yalnızca Core.Contracts ve sözleşme projelerine başvurur.
Entegrasyon testlerini yerelde SQL Server olmadığı için CI koşar; bu açıkça belirtilir.

## Sonuç

Onaylanırsa dilim 1 (model + segment girişi) ayrı PR olarak açılır. Migration içeren ilk dilimdir; `migration-compat.yml` koşar. Karar gerektiren tek
konu yukarıdaki açık karar listesidir; öneriler değişirse dilim 1'in kapsamı değişir.

## Uygulama durumu

### Dilim 1a: model ve kayıt (23 Kasım 2026)

- **Tablolar:** `marketing.Journeys` (kod, ad, hedef türü, giriş segmenti, yeniden giriş politikası, çıkış koşulu, sorumlu, durum) ve `marketing.JourneyEnrollments` (hedef, durum, giriş/çıkış zamanı, çıkış nedeni); migration `MarketingJourneys` (yeni tablolar, geriye uyumlu; `TenantIsolationSql.AddTable` ile RLS). "Aynı anda bir kez" kuralı `UX_JourneyEnrollments_Active` filtreli benzersiz indeksindedir (`WHERE Status = 'Active'`).
- **Kayıt depoları:** `JourneyRecordStore` (kod 2-40 küçük harf/rakam/tire ve tenant içinde tekil, kod ve hedef türü değişmez, giriş segmenti etkin ve aynı hedef türünde olmalı, taslak dışında segment değişmez, çıkış koşulu JSON nesnesi, yalnızca taslak ve kaydı olmayan yolculuk silinir), `JourneyEnrollmentRecordStore` (elle oluşturulamaz, değiştirilemez, silinemez; iş akışı kapısı açıkken yazılır; görünürlük yolculuğun sorumlusuna bağlı).
- **Uçlar:** `/api/marketing/journeys`, `/api/marketing/journey-enrollments` (`ResourceEndpoints.MapResource`); izinler `marketing.journeys.read|write` (rol şablonlarına eklendi: uzman ve yönetici okur/yazar, izleyici okur); denetim kaydı `AuditedEntities`'te.
- **İletiler:** `marketing.server.journey.*` ve `marketing.server.notfound.journey` (tr/en/az; en/az taslak).
- **Testler:** `JourneyTests` (entegrasyon, 4 tür: mutlu yol, hata/doğrulama, tenant izolasyonu, yetki; SQL Server gerektirir, CI koşar), `MarketingMessagesTests` eşiği 176.
- **Bilerek yapılmadı:** durum geçişleri (yayın, duraklatma, arşiv) ve yayın izni (dilim 1b'de yapıldı), segment girişi ve `marketing.journey.entered` olayı (dilim 1b'nin ikinci yarısı; aşağıdaki açık karar), çıkış koşulunun alan doğrulaması (dilim 2), adım aksiyonları, arayüz ekranı.

### Dilim 1b-1: durum geçişleri (23 Kasım 2026)

- **Servis ve uçlar:** `IJourneyService` (`Journeys/JourneyService.cs`) ve `POST /api/marketing/journeys/{id}/publish|pause|resume|archive` (gövde `{ version }`). Geçişler: Taslak→Etkin (yayın), Etkin→Duraklatılmış, Duraklatılmış→Etkin (sürdürme), Taslak/Etkin/Duraklatılmış→Arşiv (geri alınmaz). Uygun olmayan durumdan geçiş 409; yayın ve sürdürmede giriş segmenti etkin olmalıdır (değilse 409). Durum yalnızca bu servisin açtığı iş akışı kapısıyla yazılır; kayıt boru hattı izin, veri kapsamı, eşzamanlılık (sürüm) ve denetim kaydını sağlar.
- **İzin:** `marketing.journeys.publish` (yayın, duraklatma, sürdürme, arşiv); yalnızca "Pazarlama yöneticisi" rol şablonundadır (uzman yazar ama yayımlayamaz, segmentteki kuralla aynı).
- **İletiler:** `marketing.server.journey.*` altında 5 yeni ileti (tr/en/az; en/az taslak) ve izin için `meta.permission.*` anahtarları.
- **Testler:** `JourneyTests` (entegrasyon, SQL Server gerektirir, CI koşar): mutlu yol (dört geçiş), hata (uygun olmayan geçişler, eski sürüm, etkin olmayan segment, olmayan kayıt), tenant izolasyonu, yetki (yazma izni yayın izni değildir, izleyici, "kendi" kapsamı).
- **Segment girişi (dilim 1b-2) aşağıda; karar 1 uygulandı.**

### Dilim 1b-2: segment girişi ve `marketing.journey.entered` (23 Kasım 2026)

- **Karar (1, yayınlayanın izin altkümesi):** iş kimliğinin izinleri yalnızca kendi modülünün anahtarlarından oluşabildiği için, segmenti değerlendirecek okuma izinleri yolculuğu **etkinleştirenden** (yayın ya da sürdürme) alınır. Çekirdekte genel sözleşme `IGrantedExecution` (`Core.Contracts.Modules`) eklendi: iş parçasını işin kimliğiyle ama verilen izin kümesiyle ayrı tenant kapsamında çalıştırır (otomasyon çalıştırıcısının `EventHandlingScope.Begin(..., grantedPermissions)` mekanizmasının işlere açılması; uygulama `Api/Jobs/GrantedExecution`). Kural (`GrantedPermissionRules`): işin aboneliğinde bildirilmeyen her izin okuma izni (`.read`) olmalıdır; başka modülün yazma izni verilemez (ArgumentException). Yetki yükseltme yok.
- **Saklama:** `marketing.Journeys.EntryPermissions` (nullable JSON dizi; migration `MarketingJourneyEntryPermissions`, geriye uyumlu ek sütun). Yolculuk etkinleştirilirken kayıt deposu, etkinleştirenin yalnızca `.read` izinlerini yazar; kayıt alanı değildir (istekle yazılmaz, yanıtta görünmez).
- **İş:** `marketing.journey-entry` (`JourneyEntryJob`, kimlik `marketing.journeys`: segments.read, journeys.read, journeys.write; varsayılan 5 dk, iş varken 5 sn). Her etkin yolculuk için `IJourneyEntry.EnterAsync`: giriş segmentinin güncel üyeleri (`ISegmentService.MemberIdsAsync`, en çok 20 000) içinden yolculukta daha önce kaydı olmayanlar için, hedef başına tek işlemde (`RunAtomicAsync`) yolculuk kaydı (`Active`) açılır ve `marketing.journey.entered` olayı yayınlanır (kayıt: yolculuk kaydı; alanlar: journeyId, targetId, enteredAt, target). Tur başına en çok `MaxEntriesPerJourney` (500) giriş; kalan varsa `HasMoreWork`. Çakışma (başka işleyici önce girdi) atlanır; diğer hata turu durdurur ve günlüğe (yalnızca değişince) uyarı yazar.
- **Davranış:** aynı hedef bir yolculuğa bir kez girer (yeniden giriş politikası çıkış ve tamamlanma geldiğinde, dilim 2'de uygulanır). Taslak, duraklatılmış ve arşivlenmiş yolculuk girmez; segment arşivlenirse giriş uyarıyla durur, mevcut kayıtlar korunur. Etkinleştirenin CRM okuma izni yoksa segment alanı kullanılamaz sayılır ve giriş atlanır (sessiz yetki genişlemesi yok). Giriş tenant genelidir (iş kimliğiyle aynı kapsam): veri kapsamı "kendi/takım" olan bir etkinleştirenin yolculuğu da segmentin tüm üyelerini kaydeder; bu, segmentin kendi tanımının sonucudur.
- **Testler:** `JourneyEntryTests` (entegrasyon, CI koşar): mutlu yol (girişler, olay, tekrarda yeni kayıt yok, sonradan giren), hata (taslak/duraklatılmış/arşivli, arşivli segment), tenant izolasyonu, yetki (CRM okuyamayan etkinleştiren, yazma izni verilemez); `GrantedPermissionRulesTests` (birim).
- **Bilerek yapılmadı:** tur sınırının (`MaxEntriesPerJourney`) entegrasyon testi (yapılandırma tenant başına değişmediği için), otomasyon kuralı tetikleyicisinin bağlanması ve ileti gönderme (dilim 2), yeniden giriş ve çıkış (dilim 2), arayüz.

### Dilim 2a: yolculuk iletisi göndericisi (23 Kasım 2026)

Dilim 2 üç parçaya bölündü: **2a** iletiyi göndermek (bu dilim), **2b** göndericiyi kural motoruna bağlamak (`marketing.journey.send` aksiyonu, giriş olayıyla tetikleme, bekle/bitir ile uçtan uca yolculuk), **2c** çıkış koşulu, tamamlanma, elle çıkarma ve yeniden giriş politikası.

- **Servis:** `IJourneySender` (`Journeys/JourneySender.cs`): bir yolculuk kaydının bir adımında içeriği (kampanya içeriği kaydı; kanal ve konu kampanyasından gelir) hedefe gönderir. Kampanya gönderimiyle **aynı servisler** kullanılır, kural kopyalanmaz: alıcı çözümleyici (`IRecipientResolver`, firma hedefinde alıcı kuralı; paylaşılan adres otomatik gönderilmez), adres yeniden çözümü (`IAddressLookup`), iletişim izni ve engeli konu dahil (`ICommunicationPreferences`), günlük sıklık sınırı (`IFrequencyLimiter`), abonelikten çıkma bağlantısı (`IUnsubscribeLinks`) ve sağlayıcı (`IMessageProvider`; bugün `fake`).
- **Reddedilen ileti hata değildir:** `Skipped` + kararlı neden kodu (izin kodları, `no-matching-contact`, `shared-address`, `address-gone`, `frequency-limit`, `journey-inactive`, `no-access`); yolculuk sürer. Yapılandırma ya da sağlayıcı sorunu `Failed` (`provider-missing`, `unsubscribe-link-unavailable`, `content-not-found`, `content-invalid`, `no-resolver`); belirsiz sağlayıcı sonucu `Unknown` (kör yeniden deneme yok, sıklık hakkı korunur); geçici ya da kalıcı sağlayıcı hatası yolculukta yeniden denenmez (adım tek seferliktir) ve hak geri verilir.
- **Günlük:** `marketing.JourneyMessages` (migration `MarketingJourneyMessages`, RLS; günlük tablosu, kayıt API'si yok): kayıt + adım başına tek satır (`UX_JourneyMessages_Step`). Satır gönderimden **önce** yazılır (`Processing`), sonuç sonra güncellenir: aynı adım yeniden çağrılsa (yeniden deneme, çökme) ileti ikinci kez gitmez, sonuç aynen döner (`AlreadyHandled`). Adres saklanmaz; yalnızca sonuç, kod ve sağlayıcı ileti kimliği.
- **Yetki:** gönderici çağıran kimliğin izniyle çalışır: kampanya içeriğini/kampanyayı kayıt boru hattından okuyamayan kimlik içeriği göremez (`content-not-found`); alıcı çözümleyicinin kaynağını (CRM kişileri) okuyamayan kimlik alıcıyı çözemez (`no-access`). 2b'de aksiyon, kuralın kimliğiyle (yayınlayanın izin altkümesi) çalışır.
- **Testler:** `JourneyMessageTests` (entegrasyon, SQL Server gerektirir, CI koşar): mutlu yol (kabul, abonelik bağlantısı, aynı adım bir kez, ayrı adım ayrı ileti), hata (izin yok, geri alınan izin, alıcı yok, olmayan kayıt/içerik, sağlayıcı yok, sıklık sınırı, duraklatılmış yolculuk), tenant izolasyonu (başka tenant'ın kaydı için gönderilemez, aynı adım anahtarı bağımsız), yetki (alıcı kaynağını ve içeriği okuyamayan kimlik).
- **Bilerek yapılmadı:** kural motoruna bağlama ve `marketing.journey.send` aksiyonu (2b); çıkış koşulu, tamamlanma, elle çıkarma, yeniden giriş (2c); çok alıcılı (`AllContacts`) gönderim: yolculukta kişi başına tek ileti vardır, ilk uygun alıcıya gider.

### Dilim 2b: göndericinin kural motoruna bağlanması (23 Kasım 2026)

- **Yeni yetenek beyanı** (`Journeys/JourneyAutomation.cs`, `IModule.Automation`): kural yazılabilen kayıt türü `marketing.journey-enrollment` (okuma izni `marketing.journeys.read`), iş olayı `marketing.journey.entered` ("Yolculuğa girildi", dilim 1b-2'de yayınlanan olay), koşulda kullanılabilen alanlar (`journeyId`, `status`) ve aksiyon `marketing.journey.send` ("Yolculuk iletisi gönder": parametreler `contentId` ve isteğe bağlı `recipientRule`; yan etki sınıfı Write, dry-run destekli). Yolculuk ayrı bir motor değil, kuralın bir kullanım biçimidir: tetikleyici `DomainEventTrigger("marketing.journey.entered")`, kuralı belirli bir yolculuğa bağlayan koşul `marketing.journey-enrollment.journeyId = <yolculuk kimliği>`, adımlar mevcut akış aksiyonları (bekle, koşullu adım, bitir, bildir, görev aç) ve `marketing.journey.send`.
- **Aksiyon (`JourneySendAction`):** `IJourneySender`'a çevirir. Adım anahtarı kuralın tekilleştirme anahtarından (tenant + olay + sürüm + kayıt + adım) türetilen SHA-256'dır; kayıt + adım başına tek ileti kuralı böylece yeniden deneme ve olayın yeniden teslimi altında da korunur. Sonuç eşlemesi: kabul → `Succeeded`; reddedilen (`Skipped` + kod) → `Skipped` (akış sürer); yapılandırma/sağlayıcı hatası → `Failed`; belirsiz sonuç ya da yarım kalmış önceki deneme → `Succeeded` (yeniden gönderilmez, özet "belirsiz" der); dry-run → `Planned`.
- **Kararı onayınıza sunulan çekirdek değişikliği (kural kimliğinin izni):** kuralın kimliği yalnızca aksiyonların `RequiredPermissions` listesindeki izinlerle çalışır (yayın ve çalışma anında denetlenir; ADR-0027) ve katalog bugüne kadar aksiyonun **yalnızca kendi modülünün** iznini istemesine izin veriyordu. Pazarlama iletisinin alıcıyı CRM kişilerinden çözmesi için kimliğin `crm.contacts.read` izni gerekir; bu olmadan göndericinin alıcı kaynağı denetimi (`no-access`) her adımı atlatırdı. `ModuleCatalog` kuralı genişletildi (`ValidateAutomationAction`): aksiyon başka modülün izni isteyebilir **yalnızca** (1) izin `.read` ile bitiyorsa ve (2) istek yapan modül o modüle bağımlılığını beyan etmişse (ADR-0051; Pazarlama CRM'e `Required` bağımlıdır). Böylece yayınlayan, yayında `crm.contacts.read` iznine sahip olmak zorundadır ("yetki yükseltme yok"), kuralın kimliği o modülün verisini okur ama yazamaz. Bu, dilim 1b-2'de iş kimliği için kabul edilen `IGrantedExecution` ilkesinin (başka modüle yalnızca okuma) kural kimliğine uygulanmasıdır. Alternatifler: göndericideki alıcı kaynağı denetimini otomasyon çağrısında atlamak (yayın anında denetlenmediği için reddedildi) ya da alıcıyı girişte çözüp kayda yazmak (yolculuğa kanal ve alıcı kuralı alanları ve kayıtta iletişim noktası gerektirir; daha büyük ve gecikmeli, bu yüzden seçilmedi). Not kabul edilmezse tek değişiklik `IsDependencyReadPermission` çağrısıdır; aksiyon izni `RequiredPermissions`'tan çıkarılır.
- **Testler:** `AutomationForeignReadPermissionTests` (birim: bağımlılığı olmayan modülün başka modül okuma izni istemesi reddedilir; bağımlı modülün okuma izni kabul edilir ve kuralın kimliğine girer; yazma izni bağımlılıkla bile reddedilir). `JourneyMessageTests` (entegrasyon, SQL Server gerektirir, CI koşar): yayınlanmış yolculuk kuralı girişte her adımı bir kez gönderir ve olay yeniden teslim edilse de ileti ikinci kez gitmez; başka yolculuğa bağlı kural çalışmaz, izni olmayan alıcıda adım `Skipped` olur (kural çalışması başarısız olmaz); başka tenant'ın kuralı bu tenant'ın kaydına ileti göndermez; `crm.contacts.read` izni olmayan yayınlayan gönderme adımını yayınlayamaz.
- **Bilerek yapılmadı:** yolculuğa kural bağlantı alanı (`RuleId`): bağ, koşuldaki `journeyId` ile kurulur (arayüz dilimi kuralı kullanıcı için kurar); çıkış koşulu, tamamlanma, elle çıkarma ve yeniden giriş (2c); bekleme ve dallanmanın uçtan uca yolculuk testi (motor tarafı ADR-0027 4c-4/4c-5 testleriyle kapsanır, bu dilimde gönderim adımları sınandı).

### Dilim 2c-1: elle çıkarma, abonelikten çıkma ve tamamlama (24 Kasım 2026)

Dilim 2c ikiye bölündü: **2c-1** kaydın sona ermesi (bu dilim), **2c-2** çıkış koşulu (`Journey.ExitCondition`) ve yeniden giriş politikası. İkisi de açık kararlar içerir (aşağıda).

- **Servis:** `IJourneyEnrollments` (`Journeys/JourneyEnrollmentService.cs`): kayıt yalnızca `Active` iken `Exited` ya da `Completed` olur; sona eren kayıt yeniden etkinleşmez (diğer durumlarda 409). Durum genel kayıt uçlarından yazılamaz; servis iş akışı kapısını `marketing.journeys.write` ile açıp kayıt boru hattından yazar (izin, veri kapsamı, sürüm, denetim kaydı).
- **Elle çıkarma:** `POST /api/marketing/journey-enrollments/{id}/exit` (`marketing.journeys.write`; gövde `{ version, reason }`); gerekçe zorunlu ve en çok 200 karakter (alan hatası `reason`). `ExitedAt` ve gerekçe yazılır.
- **Abonelikten çıkma koşulsuz çıkıştır** (ADR §6): `IJourneySender`, ileti izin kararı `denied`, `topic-opt-out`, `suppressed:opt-out` ya da `suppressed:complaint` ile reddedilince kaydı `Exited` + `unsubscribed` ile sonlandırır. Adres hatası, sekme (`hard-bounce`, `invalid-address`) ve "izin kaydı yok" (`unknown`) çıkış sayılmaz; yalnızca ileti atlanır. Çıkarma yazılamazsa (yetki, çakışma) ileti yine gönderilmemiştir.
- **Kalan adımlar atlanır:** gönderme aksiyonu, kayıt etkin değilse (`journey-inactive`) ya da bu adımda çıkarıldıysa `Skipped` + `StopFlow` döner: motor akışı bilerek bitirir, kalan adımlar "atlandı" olur, çalışma başarılı biter.
- **Tamamlama:** yeni aksiyon `marketing.journey.complete` ("Yolculuğu tamamla", parametresiz): kuralın son adımı olarak etkin kaydı `Completed` + `completed` yapar; kayıt zaten çıkmış/tamamlanmışsa adım atlanır ve akış biter (idempotent). Her iki aksiyon da `marketing.journeys.write` ister (yayınlayanda aranır; kural kimliğine girer).
- **İletiler:** `marketing.server.journey.exit-reason-required|exit-reason-too-long|enrollment-not-active` (tr/en/az; en/az taslak).
- **Testler:** `JourneyEntryTests` (entegrasyon, CI koşar): elle çıkarma (gerekçe zorunlu/sınırlı, sona eren kayıt yeniden etkinleşmez, çıkan hedef aynı yolculuğa tekrar girmez), tenant izolasyonu (başka tenant çıkaramaz), yetki (yazma izni, "kendi" kapsamı). `JourneyMessageTests`: kural "gönder → tamamla" kaydı bir kez tamamlar; izni geri alan alıcı yolculuktan çıkar ve kalan adımlar çalışmaz; başka tenant'ın kuralı kaydı tamamlayamaz, yazma izni olmayan yayınlayan adımı yayınlayamaz.
- **Açık kararlar (2c-2, öneriyle):** (1) *Çıkış koşulu* hangi kaydın alanlarına bakar? Öneri: yolculuğun hedefinin (firma/kişi/aday) alanlarına; bu, kuralın kaydı (yolculuk kaydı) değil hedef kayıt olduğu için kural motoruna "hedef kayıt gerçekleri" desteği ister (adım koşulu `When` bugün yalnızca kuralın kaydına bakar, ADR-0027 4c-5). Daha küçük alternatif: çıkış koşulunu kural adımı olarak (`When` + "yolculuğu bitir") yazmak, yolculuk düzeyi koşulu sonraya bırakmak. (2) *Yeniden giriş politikası* (`AfterExit`, `AfterCompletion`) "segmentten çıkıp yeniden girme"yi ayırt etmek için üyelik belleği ister (hedef segmentte kaldıkça çıkarılan kayıt sürekli yeniden girer); öneri: (yolculuk, hedef) başına son görülen üyelik durumunu tutan küçük bir tablo (migration). İkisi de ayrı dilim ve onay bekler.

### Dilim 2c-2: yeniden giriş politikası (24 Kasım 2026)

Dilim 2c'nin ikinci parçası, #595'te açık bırakılan kararlardan **(2) yeniden giriş** önerimle (üyelik belleği) uygulandı; yanıt gelmediği için öneri geçerli sayıldı. **(1) çıkış koşulu** çekirdek motor değişikliği istediği için ayrı dilime (2c-3) ayrıldı ve onay bekler.

- **Sorun:** hedef giriş segmentinde kaldıkça, kaydı sona eren (çıkarılan ya da tamamlanan) hedef giriş işinin her turunda yeniden girerdi; elle çıkarma anlamsız kalırdı. Yeniden giriş "segmentten ayrılıp yeniden girmek" olmalıdır.
- **Üyelik belleği:** ayrı tablo yerine kayıt üzerine bir işaret: `JourneyEnrollments.SegmentLeftAt` (nullable; migration `MarketingJourneySegmentLeft`, geriye uyumlu ek sütun; yeni tablo olmadığı için RLS değişikliği yok). Giriş işi, kaydı **sona ermiş** ve hedefi giriş segmentinde **artık bulunmayan** kayıtlarda bu anı ilk görüşte yazar. Yazma, kayıt boru hattıyla (denetim kaydı, sistem alanı) yapılır; alan kayıt yanıtında `segmentLeftAt` olarak görünür.
- **Karar (`JourneyEntry.CanReenter`):** `Never` hiç yeniden girmez; `AfterExit` son kayıt çıkışla (elle ya da abonelikten çıkma) bittiyse; `AfterCompletion` son kayıt tamamlanarak bittiyse. Üçünde de `SegmentLeftAt` dolu olmalıdır (hedef kaydın bitişinden sonra segmentte bulunmadığı görülmüş ve şimdi yeniden segmentte). Yeni kayıt etkin olarak açılır, eski kayıt (`Exited`/`Completed`) korunur, `marketing.journey.entered` olayı yeniden yayınlanır. Hedef hiç kaydı olmayan ise (ilk giriş) politika bakılmaksızın girer. "Aynı anda bir kez" filtreli benzersiz indeksi (`Status = 'Active'`) yeni kaydı engellemez.
- **Bilerek bırakıldı:** abonelikten çıkmış (`unsubscribed`) hedef `AfterExit` politikasında segmente dönünce yeniden girer; ancak ilk iletide izin kararı yine reddeder ve kayıt yeniden çıkarılır (izin denetimi her gönderimde yapıldığı için sessiz bir izin atlaması yoktur). İstenirse sonraki dilimde "abonelikten çıkan yeniden girmez" kuralı eklenebilir. Segmentten ayrılma bir turun aralığıyla (varsayılan 5 dk) gözlenir: iki tur arasında ayrılıp dönen hedef "ayrılmamış" görünür.
- **Testler:** `JourneyEntryTests` (entegrasyon, CI koşar): `AfterExit` ile çıkış → segmentte kalırken yeniden girmez → ayrılınca işaretlenir → dönünce yeni kayıt ve olay; `Never` ve `AfterCompletion` çıkışla biten kaydın hedefini ayrılıp dönse de yeniden sokmaz; başka tenant'ın turu bu tenant'ın kayıtlarını işaretlemez.
- **Açık karar (2c-3):** çıkış koşulu. Öneri ve alternatif #595 ADR notunda; çekirdek kural motoruna "hedef kayıt gerçekleri" eklemek ADR-0027'yi etkilediği için ayrı onay istenir.

### Dilim 2c-3: yolculuk düzeyinde çıkış koşulu (24 Kasım 2026)

**Karar değişti, kural motoruna dokunulmadı.** #595 notunda önerilen "kural motoruna hedef kayıt gerçekleri ekle" seçeneği, kodu incelerken gereksiz çıktı: çıkış koşulu zaten Pazarlama'nın **segment koşulu dili**yle (`SegmentCondition`; `crm.company.industry`, `crm.contact.title` gibi CRM alanları Pazarlama'nın segment alan kaynaklarından gelir, alan yetkisi ve veri kapsamı motorda uygulanır) yazılabilir ve segment motoru bir hedef kümesine karşı sorgulanabilir. ADR-0027 etkilenmedi; çekirdek değişikliği yok.

- **Biçim:** `Journey.ExitCondition`, segmentin koşuluyla aynı JSON ağacıdır (alan, operatör, değerler; AND/OR grupları). Kayıtta biçim doğrulanır (`SegmentConditions.Parse`; 1a'daki "JSON nesnesi" denetiminin yerini aldı); `marketing.server.journey.exit-condition-invalid` iletisi güncellendi.
- **Yayın/sürdürmede tam doğrulama:** koşul, etkinleştirenin görebildiği alan kataloğuna karşı denetlenir (`JourneyService`, segmentlerdeki yayın doğrulamasıyla aynı kural): bilinmeyen ya da etkinleştirenin okuyamadığı alan 422 + `exitCondition` alan hatası olur (alanın varlığı sızdırılmaz). Giriş işi koşulu zaten etkinleştirenin okuma izinleriyle (1b-2) değerlendirdiğinden doğrulama ile çalışma aynı izin kümesini kullanır.
- **Değerlendirme:** giriş işinin her turunda (varsayılan 5 dk; `Jobs:marketing.journey-entry:IntervalSeconds`) yolculuğun etkin kayıtlarının hedefleri tek sorguda koşula karşı denetlenir (`ISegmentEngine.MatchingAsync`: yalnızca verilen kimlikler taranır, 500'lük gruplar, turda en çok 2000 kayıt, en eski giriş önce). Koşulu sağlayan kayıt `Exited` + `exit-condition` olur; böylece kuralın kalan gönderme adımları 2c-1'deki gibi atlanır. Koşulu **zaten sağlayan** hedef yolculuğa hiç girmez. Koşul okunamıyor ya da değerlendirilemiyorsa (alan artık okunamıyor, süre aşımı) giriş **durur** ve günlüğe uyarı yazılır (kapalı güvenli: çıkması gerekenlere ileti gitmesin).
- **ADR §6'dan sapma (bilinçli):** "her adımdan önce" değerlendirme yerine tur başına değerlendirme yapılır. İki tur arasında zamanı gelen bir gönderim, hedef koşulu o aralıkta sağlamışsa bir kez gidebilir; pencere tur aralığı kadardır ve `IntervalSeconds` ile daraltılabilir. Adım öncesi anlık denetim, kural kimliğine segment alanlarını okutmak (aksiyon `RequiredPermissions`'ına CRM firma/aday okuma izni eklemek, yayınlayanı bununla bağlamak) anlamına gelir; yetki yükseltme riski ve geniş izin gereksinimi nedeniyle seçilmedi. İstenirse sonraki dilimde sunulur.
- **Iç değişiklik:** `SegmentWorkflowGate.Open` iç içe açılışta bir önceki duruma döner (giriş işi kapıyı açıkken kayıt servisi de açıp kapatabilir; önceden iç kapanış dıştakini kapatırdı).
- **Testler:** `JourneyEntryTests` (entegrasyon, CI koşar): koşulu sağlayan kayıt çıkar ve zaten sağlayan hedef girmez; bilinmeyen alanlı koşul kaydedilir ama yayınlanamaz, düzeltilince yayınlanır; başka tenant'ın turu bu tenant'ın kaydını çıkarmaz; alanı okuyamayan yayıncı yayınlayamaz.

### Dilim 4: yolculuk raporu (24 Kasım 2026)

Dilim sırası: dilim 3 (dallanma) kısmen gerçek sağlayıcıya (E3) bağlı olduğundan önce dilim 4 yapıldı (yanıt gelmedi; öneri geçerli sayıldı).

- **Uç nokta:** `GET /api/marketing/journeys/{id}/report` (`marketing.reports.read`; `IJourneyReports`). Yolculuk kayıt boru hattından okunur: görme izni (`marketing.journeys.read`) ve veri kapsamı uygulanır; görünmeyen yolculuk "bulunamadı"dır. Yazmaz.
- **İçerik (yalnızca sayı):** kayıtlar (toplam, etkin, tamamlanan, çıkan) ve **çıkış nedenleri** (`unsubscribed`, `exit-condition`, `manual`; serbest metin gerekçeler tek `manual` kodunda toplanır, metin raporda gösterilmez); iletiler (toplam, kabul edilen, atlanan, başarısız, belirsiz; belirsiz sayısı yarım kalmış `Processing` denemeleri de içerir) ve **atlama nedenleri** (izin kodları, `frequency-limit`, `no-matching-contact`, `journey-inactive` vb.); **içerik (adım) bazında dönüşüm** (içerik konusuyla; kaç kişiye gönderildi, kaçı atlandı). Rapor kişi, adres ya da hedef kimliği taşımaz.
- **Sapma (bilinçli):** ADR'nin "adım dönüşümü"ndeki adım, kural adımı değil **içeriktir**: iletinin günlüğündeki adım anahtarı kuralın tekilleştirme anahtarından türeyen karmadır ve okunabilir adım kimliğine geri çevrilemez; içerik her adım için ayırt edicidir. Aynı içerik birden çok adımda kullanılırsa tek satırda toplanır. Kural adımı bazlı rapor, aksiyon isteğine adım kimliği eklenmesini (çekirdek değişikliği) ister; sonraya bırakıldı.
- **Bilerek yapılmadı:** zaman aralığı süzgeci ve dönem karşılaştırması, "açıldı/tıklandı" (gerçek sağlayıcı, E3), arayüz.
- **Testler:** `JourneyMessageTests` (entegrasyon, CI koşar): kayıt/çıkış nedeni/ileti ve içerik sayımı ve rapor kişisel veri taşımaz; boş yolculuk ve bilinmeyen yolculuk; başka tenant raporu okuyamaz ve her tenant yalnızca kendi sayısını görür; rapor izni ve yolculuğu görme izni.

### Dilim 3 notu (yanıta göre dallanma; "açıldı/tıklandı" kapsam dışı)

- **Karar:** dallanma yeni bir motor kurmaz; ADR-0027 4c-5'in adım koşulu (`AutomationActionStep.When`) yolculuk kaydının güncel değerine bakar. Kampanya yanıtı (`CampaignResponse`) bir **kampanya teslimatına** bağlıdır, yolculuk iletisine değil; bu yüzden yanıt, ayrı bir yanıt kaydı yerine yolculuk kaydında **işaret** olarak tutulur: `JourneyEnrollment.LastResponseKind` (en çok 20 karakter, boş olabilir) ve `LastResponseAt`. Yalnızca sistem alanıdır; genel kayıt uçlarından yazılamaz.
- **Uç nokta:** `POST /api/marketing/journey-enrollments/{id}/response` (`marketing.responses.write`; `IJourneyEnrollments.RegisterResponseAsync`). Kayıt boru hattından okunur (yolculuğu görme izni ve veri kapsamı), yalnızca **etkin** kayıt işaretlenir, yazma iş akışı kapısıyla boru hattından geçer (sürüm, denetim kaydı). Türler: `Interested`, `Question`, `MeetingRequest`, `NotInterested`, `Other`.
- **Çıkış ve şikâyet yanıtı kabul edilmez:** "bir daha yazmayın" ya da şikâyet gerçek bir çıkış kaydı için adres ister (`IOptOutRecorder`); yolculuk işareti adres taşımaz. Bu talepler iletişim tercihlerinden kaydedilir, yolculuk 2c-1'deki gibi kendiliğinden `unsubscribed` ile sona erer.
- **Kural tarafı:** otomasyon yetenek beyanına `lastResponseKind` (seçim) alanı eklendi; "yanıt verdi" `IsNotEmpty`, "yanıt vermedi" `IsEmpty`, tür koşulu `Eq`/`In` ile yazılır. Çekirdekte değişiklik yoktur. Koşul adıma sıra geldiğinde değerlendirilir; bekleme adımından sonra gelen yanıt bu yüzden dalı belirler.
- **Migration:** `MarketingJourneyResponse` (iki null kabul eden sütun; geriye uyumlu, RLS değişmez).
- **Bilerek yapılmadı:** "açıldı/tıklandı" koşulları (gerçek sağlayıcı webhook'u ister, E3); yanıtın otomatik gelmesi (gelen ileti işleme); yanıt notu ve geçmişi (yalnızca son yanıt tutulur); arayüz (E6).
- **Testler:** `JourneyMessageTests` (entegrasyon, CI koşar): yanıt işareti ve kuralın iki dala ayrılması; çıkış/şikâyet/bilinmeyen tür reddi ve sona ermiş kayda yanıt verilememesi; başka tenant'ın kaydına işaret konamaması; `marketing.responses.write` ve yolculuğu görme izni gerekliliği.

### E6-1 notu (kuralı salt okunur akış olarak çizme)

- **Karar:** görsel akış ayrı bir model değildir (karar 8): aynı kural sürümü tanımı `EditorDefinition.Parse` ile okunur ve sırayla tetikleyici → koşul → adımlar olarak dizilir. Çizim saf bir modelle (`Web/Services/AutomationFlow.Build`: `FlowNode` listesi) ve ona bakan `FlowView` bileşeniyle ayrıldı; model birim testlenir, çizim yalnızca sınıf ve ikon seçer.
- **Yer:** `AutomationRuleDetail` sayfasında her kural sürümünün (taslak ve yayınlanmış) ayrıntı bloğunda `VersionView` içinde "Akış" başlığı altında görünür. Yolculuk kuralı da bir otomasyon kuralı olduğundan aynı sayfada çizilir; yolculuk ekranları (liste, ayrıntı) bu dilimin dışındadır.
- **Gösterim:** tetikleyici (alan/durum/saat/tarih/hareketsizlik/iş olayı ayrıntısıyla), koşul (satırlar ve mantık; iç içe grup ya da ilişki sorgusu "Gelişmiş koşul" olarak, satırsız), her adım (aksiyonun katalogdaki adı, parametreleri; bekle ve bitir adımları ayrı türde). Koşullu adım (dallanma, ADR-0027 4c-5) `is-branch` olur ve "Koşul sağlanmazsa atlanır, akış sürer." notunu taşır. Katalogda bulunamayan alan ya da aksiyon silinmez, teknik anahtarıyla görünür.
- **Yetki:** yeni uç nokta yoktur; sürüm tanımı zaten `core.automation.read` ile okunur, alan etiketleri kullanıcının görebildiği katalogdandır.
- **Tasarım:** yeni sınıflar `flow`, `flow-node-*`, `flow-icon`, `flow-body`, `flow-branch` (`modules.css`, yalnızca `--mx-*` tokenları); `docs/design-system/component-catalog.md` güncellendi. Dikey çizgi `step-track` ile aynıdır.
- **Bilerek yapılmadı:** düzenleme (E6-2), sürükle-bırak, sürüm karşılaştırma ve deneme çalıştırması (E6-3), yolculuk ekranları, dallanmayı yan yana dallar olarak çizme (bugün atlanan adım olarak gösterilir). Açık ve koyu temada ekran görüntüsü alınamadı: yerelde SQL Server olmadığı için uygulama çalıştırılamıyor; renkler yalnızca iki temada da tanımlı ton tokenlarını kullanır.
- **Testler:** `AutomationFlowTests` (Web birim): sıra ve türler, dallanma işareti, koşulsuz ve adımsız kural, bilinmeyen alan/aksiyonun korunması, iç içe koşul.

### Yolculuk ekranları, dilim 1 notu (liste, oluşturma, ayrıntı ve durum geçişleri)

- **Ekranlar:** `Pazarlama/Journeys.razor` (`/pazarlama/yolculuklar`), `JourneyNew.razor` (`/yeni`), `JourneyDetail.razor` (`/{id}`). Menüde Pazarlama altında Segmentler ile Kampanyalar arasında "Yolculuklar" (`marketing.journeys`, `marketing.journeys.read`).
- **Liste:** Segmentler ekranının şablonu: görünümler `ViewTabs` ("Benim yolculuklarım", "Tüm yolculuklar", durum sekmeleri), arama, hedef süzgeci (`FilterToggle`), sütun seçici, başlık tıklamasıyla sıralama (sunucudaki `sort` anahtarları), `RowMenu`, `Pager`, boş durum `EmptyState`. Durum ve kapsam sunucuda uygulanır.
- **Oluşturma:** sekmeli form (Genel, Giriş); giriş segmenti seçicisi yalnızca **etkin** ve seçili hedef türündeki segmentleri listeler (sunucu da denetler); hata alanın yanında ve ilgili sekmede işaretlenir.
- **Ayrıntı:** durum rozeti, yayınla / sürdür / duraklat (`marketing.journeys.publish`) ve arşiv (kalıcı olduğu için `ConfirmAction` ile onaylı); ad, açıklama ve yeniden giriş politikası düzenlenir (arşivde salt okunur); giriş segmenti segment sayfasına bağlanır. Düğmeleri gizlemek yetki değildir, sunucu her geçişi denetler.
- **Kişisel görünüm kaydı** bu listede yok (ADR-0036 dilimi ayrı); `ViewTabs` "+ Görünüm" düğmesi bu yüzden verilmedi.
- **Bilerek yapılmadı:** çıkış koşulu düzenleyicisi (ekranda yalnızca "tanımlı/değil" gösterilir; segment koşul düzenleyicisinin yeniden kullanımı ayrı dilim), kayıtlar sekmesi (elle çıkarma, yanıt işareti) ve rapor sekmesi (sonraki dilim), kural bağlantısı ve akış çizimi bağlantısı, sahip değiştirme.
- **Testler:** `MarketingLabelsTests` yeni etiket tablolarını üç sözlükte denetler. Ekranların davranışı API testleriyle (`JourneyTests`) kapsanır; ekran görüntüsü açık/koyu temada alınamadı (yerelde SQL Server yok, uygulama çalıştırılamıyor).

### Yolculuk ekranları, dilim 2 notu (kayıtlar sekmesi)

- **Ekran:** yolculuk ayrıntısında "Kayıtlar" sekmesi (`Components/JourneyEnrollmentsPanel.razor`; sekme ilk açıldığında yüklenir). Tablo: hedef, durum, giriş, çıkış, çıkış nedeni, son yanıt; durum süzgeci ve sayfalama. Mevcut `journey-enrollments` ucu kullanılır; yeni uç nokta ve migration yoktur.
- **Hedef adı:** kayıt yalnızca hedef kimliğini taşır. Ad, hedef türüne göre ortak kayıttan (`core.party`, `core.person`, `crm.lead`) kayıt boru hattı ucuyla (`GET /api/records/{tür}/{id}`) okunur; izin ve veri kapsamı orada uygulanır, okunamayan hedef kısa kimlikle görünür (ad sızdırılmaz). Bunun için ayrı bir etiket ucu açılmadı: kimlik veren bir ucun, çağıranın kapsamı dışındaki adları sızdırma riski vardı.
- **Eylemler (satır menüsü, yalnızca etkin kayıtta):** "Yolculuktan çıkar" (`marketing.journeys.write`; gerekçe zorunlu, en çok 200 karakter) ve "Yanıt işaretle" (`marketing.responses.write`; yalnızca `Interested`, `Question`, `MeetingRequest`, `NotInterested`, `Other`). Hatalar alanın yanında ya da iletiyle gösterilir; sürüm çakışması (başkası değiştirdi) sunucunun iletisiyle bildirilir. Düğmeleri gizlemek yetki değildir.
- **Çıkış nedeni:** sistemin yazdığı kararlı kodlar (`unsubscribed`, `exit-condition`, `completed`) çevrilir; elle çıkarmanın gerekçesi serbest metindir ve olduğu gibi gösterilir.
- **Bilerek yapılmadı:** rapor sekmesi (sonraki dilim), toplu çıkarma, hedefe göre arama, hedef sayfasına bağlantı, kayıt başına ileti geçmişi (günlük tablosu için ayrı uç gerekir).
- **Testler:** `MarketingLabelsTests` yeni etiket tablolarını üç sözlükte, çıkış nedeni çevirisini ve durum rozetlerini denetler; elle çıkarma, yanıt işareti, tenant izolasyonu ve yetki API düzeyinde `JourneyEntryTests` ve `JourneyMessageTests` ile kapsanır. Ekran görüntüsü açık/koyu temada alınamadı (yerelde SQL Server yok).

### Yolculuk ekranları, dilim 3 notu (rapor sekmesi)

- **Ekran:** yolculuk ayrıntısında "Rapor" sekmesi (`Components/JourneyReportPanel.razor`; ilk açıldığında yüklenir, yalnızca `marketing.reports.read` olana çizilir). Mevcut `GET /api/marketing/journeys/{id}/report` ucunu çizer; yeni uç nokta ve migration yoktur. Sekmeyi gizlemek yetki değildir: ucun kendisi rapor iznini ve yolculuğu görme iznini denetler.
- **İçerik (yalnızca sayı):** özet kutuları (kayıt: etkin/tamamlanan/çıkan; ileti: kabul/atlanan/başarısız; tamamlanma oranı), çıkış nedenleri, atlanan iletilerin nedenleri ve içeriğe göre sonuç tablosu. Raporda kişi, adres ya da hedef kimliği yoktur; "kabul edildi" teslim edildi demek değildir (metinde belirtilir).
- **Etiketler:** çıkış nedeni kodları (`unsubscribed`, `exit-condition`, `manual`, `completed`) ve göndericinin atlama/hata kodları üç sözlükte çevrilir; izin kararı kodları (`denied`, `suppressed:*`…) mevcut neden tablosundan, tanınmayan kod olduğu gibi gösterilir. Elle çıkarmanın serbest metin gerekçesi raporda gösterilmez, `manual` altında toplanır.
- **Adım bazlı rapor (sahip onayıyla, ADR-0027 eklemeli değişiklik):** `AutomationActionRequest.StepId` alanı eklendi (kuralın adım kimliği, `AutomationActionStep.Id`; `AutomationRunner` doldurur, mevcut aksiyonlar etkilenmez). `JourneyMessages.RuleStepId` (nullable `nvarchar(50)`, migration `MarketingJourneyMessageRuleStep`; geriye uyumlu, yeni tablo olmadığı için RLS değişmez) kural adımının okunabilir kimliğini tutar; `StepKey` hâlâ tekilleştirme anahtarıdır. Rapor `Steps` listesini döndürür: (adım kimliği, içerik) başına toplam/kabul/atlanan/hata/belirsiz, ilk iletinin zamanına göre sıralı. İçerik tablosu içerik bazında kalır (aynı içerik iki adımda tek satırda toplanır). Bu alan dolmadan önce yazılan ve kural dışı çağrılan iletilerin adımı yoktur: adım tablosunda görünmez, içerik tablosunda sayılır; arayüz toplamlar uyuşmuyorsa bunu bir notla söyler. Önceki "içerik bazında" sınırı bu nedenle kalktı.
- **Bilerek yapılmadı:** zaman aralığı süzgeci ve dönem karşılaştırması, grafik, dışa aktarma, "açıldı/tıklandı" (E3).
- **Testler:** `MarketingLabelsTests` yeni etiket tablolarını üç sözlükte, atlama kodunun izin nedenine ve koda düşmesini denetler; rapor ucunun davranışı, tenant izolasyonu ve yetkisi `JourneyMessageTests` ile kapsanır. Ekran görüntüsü açık/koyu temada alınamadı (yerelde SQL Server yok).

### Yolculuk ekranları, dilim 4 notu (çıkış koşulu düzenleyicisi ve kaydetme düzeltmesi)

- **Düzenleyici:** yolculuk ayrıntısında "Çıkış koşulu" sekmesi. Çıkış koşulu segment koşuluyla aynı dildedir (ADR-0056 dilim 2c-3); bu yüzden segmentin `SegmentConditionEditor` bileşeni ve `ConditionNode` modeli olduğu gibi yeniden kullanılır, ikinci bir düzenleyici yazılmadı. Alan listesi segment alan kataloğundandır (`GET /api/marketing/segment-fields?target=`, `marketing.segments.read`); bu izin yoksa koşul görünür ama düzenlenemez ve nedeni açıklanır. Koşul ekle, kaydet ve kaldır (`ConfirmAction` ile onaylı) eylemleri `marketing.journeys.write` ister; arşivde salt okunur. Düğmeleri gizlemek yetki değildir.
- **Doğrulama:** kaydetmede yalnızca biçim ve boyut denetlenir (hata alanın yanında). Alan ve izin denetimi yayın ve sürdürmede etkinleştirenin görebildiği alanlara karşıdır (dilim 2c-3); bu, kaydetme iletisinde belirtilir.
- **Düzeltme (dilim 1 hatası):** `PUT` kaydın tamamını yazar (`ResourceEndpoints.ToValues`: tipli istek her alanı gönderir). Yolculuk ayrıntısındaki "Kaydet" yalnızca ad, açıklama ve yeniden giriş politikasını gönderiyordu; `code`, `target` ve `segmentId` null gittiği için sunucu 422 döndürürdü ve boş bırakılabilir `exitCondition` null gittiği için silinirdi. Artık her kaydetme kaydın bütün alanlarını gönderir (`Save`). Hata sunucu API testlerinde görünmedi, çünkü testler tam kaydı gönderiyor; ekran testi yok.
- **Bilerek yapılmadı:** koşulu önizleme (koşulu sağlayan hedef sayısı), koşul şablonları, hedefe özel alan kataloğu uyarısı.
- **Testler:** `JourneyTests` (entegrasyon, CI koşar): koşulun tam kayıtla kaydı ve okunması, biçimi bozuk koşulun reddi ve kayıtlı koşulun değişmemesi, eksik kaydın (zorunlu alanlar null) reddi, null ile kaldırma. Tenant izolasyonu ve yetki mevcut `JourneyTests` ile kapsanır. Ekran görüntüsü açık/koyu temada alınamadı (yerelde SQL Server yok).

### Yolculuk ekranları, dilim 5 notu (yolculuğa bağlı kuralı bulma)

- **Sorun:** yolculuğun adımları otomasyon kuralıdır ve bağ, kural koşulundaki `marketing.journey-enrollment.journeyId` satırıyla kurulur (yolculuk kaydında kural alanı yoktur; dilim 2b kararı). Kullanıcı yolculuk ekranından kuralına ulaşamıyordu.
- **Ekran:** yolculuk ayrıntısında "Kurallar" sekmesi (`Components/JourneyRulesPanel.razor`; yalnızca `core.automation.read` olana, ilk açıldığında yüklenir). Yolculuk kaydı türündeki kuralların (`GET /api/automation/rules?moduleKey=marketing`) tanımları okunur; koşulunda bu yolculuğun kimliğini `journeyId` alanında anan kurallar listelenir: kural adı (kural sayfasına bağlantı), durum ve davranış, ve bağın hangi sürümde olduğu ("yayınlanmış sürüm bağlı" ya da "yalnızca taslak bağlı"). Kural yoksa boş durum ne yapılacağını söyler; `core.automation.manage` olana "Kural kur" (kural düzenleyicisi) ve "Şablondan başlat" bağlantıları ile yolculuk kimliği gösterilir.
- **Karar (sunucuya süzgeç eklenmedi):** Core pazarlamayı tanımaz; "şu kimliği koşulunda anan kurallar" sorgusu Core'a ya da kural sürümü tablosuna sızdırılmadı. Tarama istemcidedir ve saf bir sınıfla yapılır (`Web/Services/JourneyRuleLinks`): koşul ağacı (iç içe gruplar dahil) gezilir, alan adı ve değer eşleşmesi aranır. Bedeli: kural başına bir ayrıntı isteği; tek turda en çok 100 kural taranır ve fazlası varsa ekran bunu söyler.
- **Yetki ve izolasyon:** yeni uç nokta yoktur; kural listesi ve ayrıntısı mevcut `core.automation.read` denetimiyle ve tenant süzgeciyle okunur, başka tenant'ın kuralı hiç görünmez. Sekmeyi gizlemek yetki değildir.
- **Bilerek yapılmadı:** kuralı yolculuk kimliği dolu olarak açma (kural düzenleyicisine ön dolgu parametresi ayrı iş), bağı koparma ya da kuralı bu ekrandan yayınlama, kuralın akışını bu sekmede çizme.
- **Testler:** `JourneyRuleLinksTests` (Web birim): koşuldaki bağ, iç içe grup, başka yolculuk, başka alan, koşulsuz kural, yayınlanmış ve yalnızca taslak bağ, kural türü. Ekran görüntüsü açık/koyu temada alınamadı (yerelde SQL Server yok).

### E6-2 notu, dilim a (kural düzenleyicisinde canlı akış ve sıra düzenleme)

- **Karar (tasarım):** E6-2'nin ilk dilimi sürükle-bırak değil, mevcut form düzenleyicisinin yanına **canlı akış** koymaktır. Gerekçe: görsel yüzey ayrı bir model değildir (karar 8); aynı `EditorDefinition` hem formu hem akışı besler, yani tek doğruluk kaynağı kalır ve düzenleyicinin gösteremediği parçaların silinmeden korunması (ham koşul, ham tetikleyici) bozulmaz. Sürükle-bırak erişilebilirlik (klavye, ekran okuyucu) ve dokunmatik maliyeti getirir; ilk dilimde ekle/taşı/kaldır düğmeleri aynı işi klavyeyle yapar. Tam tuval ve sürükle-bırak istenirse sonraki dilimdir.
- **Ekran:** `AutomationRuleEditor` içinde "Akış" bölümü (`FlowView Editable="true"`): formun o anki, kaydedilmemiş halini çizer (`EditorDefinition.Build()` → `AutomationFlow.Build`), sunucuya gitmez. Adımlar arasına ve sona "Buraya adım ekle" noktaları, her adımda yukarı/aşağı taşı ve kaldır ikon düğmeleri vardır. Eklenen adımın aksiyonu ve parametreleri aşağıdaki formda doldurulur; yalnızca sıra tuvalde değişir. Kural ayrıntısındaki salt okunur akış (E6-1) bu kontrolleri çizmez.
- **Model:** sıra işlemleri `EditorDefinition`'a taşındı (`InsertAction`, `MoveAction`, `RemoveActionAt`) ve birim testlidir; formdaki taşı düğmesi de aynı yöntemi kullanır. `FlowNode.StepIndex` adım düğümünün sırasını taşır; aksiyonu seçilmemiş adım "(eylem seçilmedi)" olarak çizilir.
- **Yetki ve doğrulama:** değişiklik yok; düzenleyici `core.automation.manage` ister, kaydetme ve yayın doğrulaması sunucudadır.
- **Bilerek yapılmadı:** sürükle-bırak, tuvalden adımın alanlarını düzenleme, koşul düğümünü tuvalde düzenleme, adımı kopyalama, geri al/yinele; sürüm karşılaştırma ve deneme çalıştırması (E6-3).
- **Testler:** `AutomationEditorModelTests` (ekleme sırası ve tekil kimlik, sınır dışı taşıma, kaldırma) ve `AutomationFlowTests` (adım sırası, aksiyonsuz adım). Ekran görüntüsü açık/koyu temada alınamadı (yerelde SQL Server yok); özellikle ekle noktasındaki bağlantı çizgisi görsel kontrol ister.

### E6-3 notu, dilim a (sürüm karşılaştırma)

- **Kapsam:** E6-3 ("sürüm ve deneme çalıştırması") iki dilime bölündü. Bu dilim **sürüm karşılaştırma**dır; deneme çalıştırmasının akış üzerinde gösterimi sonraki dilimdir. Deneme çalıştırması (`POST /api/automation/preview`, yazmaz) kural düzenleyicisinde zaten vardır; sonucu adım koşulunu yalnızca serbest metin notunda verdiği için akışa işaret olarak taşımak, `PlannedActionDto`'ya yapısal bir alan eklemeyi (küçük, geriye uyumlu bir Core değişikliği) gerektirir ve ADR-0027 sahibinin görüşüne sunulacaktır.
- **Ekran:** kural ayrıntısında taslak sürümün bölümünde, yayınlanmış sürüm de varken `VersionDiff`: değişiklik listesi (tetikleyici, koşul, sürüm bilgisi: ad, öncelik, "diğer kuralları durdur", geçerlilik; adımlar: eklendi, kaldırıldı, değişti, taşındı) ve iki sürümün akışı yan yana. Değişen adım rozetle işaretlenir; rozet metinle de yazılır. Hiç fark yoksa bunu söyler. Yayınlanmış sürümün değişmediği ve çalışan örneklerin başlatıldığı sürümle bittiği (ADR-0027) bu ekranın dayanağıdır.
- **Eşleme:** adımlar kimlikle eşlenir (`AutomationFlowDiff`, saf sınıf): yalnızca taslakta olan eklenmiş, yalnızca yayınlanmışta olan kaldırılmıştır; ortak adımın aksiyonu, parametreleri ya da adım koşulu farklıysa değişmiştir. Ortak adımların birbirine göre sırası değiştiyse yer değiştirenler taşınmıştır; araya adım girmesi tek başına taşıma sayılmaz. Karşılaştırma tanım JSON'u üzerindedir (`JsonNode.DeepEquals`); düzenleyicinin gösteremediği parçalar da karşılaştırmaya girer.
- **Yetki:** yeni uç nokta yoktur; iki sürüm de kural ayrıntısıyla (`core.automation.read`) zaten okunur.
- **Bilerek yapılmadı:** satır içi (parametre düzeyinde) fark, sürüm geçmişi listesi ve eski sürüme dönme, iki yayınlanmış sürümü karşılaştırma (yalnızca güncel yayınlanmış ile taslak).
- **Testler:** `AutomationFlowDiffTests` (Web birim): aynı sürüm, eklenen ve kaldırılan adım, değişen parametre ve aksiyon, yer değiştiren ve araya girilen adım, değişen tetikleyici, koşul ve sürüm bilgisi. Ekran görüntüsü açık/koyu temada alınamadı (yerelde SQL Server yok).

### E6-3 notu, dilim b (deneme çalıştırması akışta)

- **Çekirdek değişikliği (ADR-0027, küçük ve geriye uyumlu):** önizlemede planlanan aksiyona (`PlannedAction`, `PlannedActionDto`) isteğe bağlı `StepConditionPassed` (`bool?`) eklendi: adım koşulunun (dallanma, 4c-5) örnek kayıtta sağlanıp sağlanmadığı; adımın koşulu yoksa `null`. Gerekçe: sonuç bu bilgiyi yalnızca serbest metin notunda ("…atlanırdı") veriyordu ve arayüz metin ayrıştırmamalıdır. Alan sona ve varsayılanlı eklendiği için eski istemciler ve testler etkilenmez; yeni tablo, migration ve uç nokta yoktur. Önizleme hâlâ yazmaz ve aksiyon işleyicisi çağırmaz.
- **Ekran:** kural düzenleyicisinde "Doğrula" (örnek kayıtla) sonrası canvas'taki her adım, örnek kayıtta ne olacağını rozetle gösterir: "Çalışırdı", "Adım koşulu sağlanmıyor, atlanırdı", "Kullanılamıyor" (izin ya da kapalı modül) ya da kural koşulu sağlanmıyorsa "Kural koşulu sağlanmıyor, çalışmaz". Rozet metinle de yazılır. Örnek kayıt seçilmediyse ya da tanım geçersizse işaret yoktur. Rozetler son doğrulamanın sonucudur; ekran bunu söyler (kural değişince yeniden doğrulanır).
- **Eşleme:** `AutomationFlowOutcomes` (Web, saf sınıf) önizleme sonucunu adım kimliğine göre eşler; `FlowView Outcomes` parametresi yalnızca çizer. Sürüm karşılaştırmasındaki `Marks` ile ayrıdır.
- **Yetki:** önizleme yetkisi değişmedi (`core.automation.read`, örnek kayıt kayıt boru hattından okunur).
- **Bilerek yapılmadı:** gerçek örnek kayıt listesinden çoklu deneme, sonucu kaydetme ya da geçmişini tutma, akıştaki beklemenin ne kadar süreceğini hesaplama.
- **Testler:** `AutomationPreviewTests` (Core birim): koşulsuz, sağlanan ve sağlanmayan adım koşulu; `AutomationFlowOutcomesTests` (Web birim): çalışırdı, atlanırdı, kullanılamıyor, kural koşulu sağlanmıyor, örnek kayıtsız işaretsiz. API eşlemesi (`AutomationEndpoints`) tek satırlık alan aktarımıdır; entegrasyon testi eklenmedi (mevcut önizleme entegrasyon testleri örnek kaydı kullanmıyor). Ekran görüntüsü açık/koyu temada alınamadı (yerelde SQL Server yok).

### E6-2 notu, dilim b (akıştan forma geçiş)

- **Karar (kapsam):** "tuvalden alan düzenleme" bu dilimde **düğümden doğru form kartına geçiş** olarak yapıldı; parametre girdileri tuvalde ikinci kez yazılmadı. Gerekçe: formdaki parametre düzenleyicisi (tür, alan bağlama, seçenek, kayıt seçici) büyüktür ve tuvalde kopyası iki düzenleyiciyi senkron tutma riski getirir; E6-2a'daki tek doğruluk kaynağı (`EditorDefinition`) ve tek alan düzenleyicisi (form) korunur. Tuvalde gerçek alan düzenleme gerekirse önce parametre girdileri ortak bir bileşene çıkarılmalıdır (ayrı, büyük bir iş).
- **Ekran:** akıştaki her adım düğümünde kalem ikonu ("{n}. adımı formda düzenle"): formdaki o adım kartının aksiyon seçicisini görünür kılar ve odaklar. Kaydırma `prefers-reduced-motion` tercihinde animasyonsuzdur. Yeni uç nokta ve migration yoktur.
- **Teknik:** `modulixShell.focusById` (`wwwroot/js/shell.js`) kimlikle öğeyi bulur; düzenleyici `action{sıra}` kimliğini kullanır (sıra 1'den). Kimlik biçimi form ve çağrıda iki yerde yazıldığı için `AutomationEditorFocusContractTests` ikisini birlikte denetler (kaynak taraması).
- **Bilerek yapılmadı:** tetikleyici ve koşul düğümlerinden forma geçiş, seçili düğümün vurgulanması, tuvalde parametre girdileri, sürükle-bırak. Tarayıcıda gerçek odaklanma davranışı otomatik sınanmadı (yerelde uygulama çalıştırılamıyor); el ile denetim gerekir.

### E6-2 notu, dilim c (pencerede düzenleme, 27.12.2026)

- **Karar (kullanıcı):** dilim b'deki "forma kaydırma" kaldırıldı. Kural düzenleyicisi Genel / Akış / Doğrulama sekmelerine bölündü; sayfadaki adım kartları, tetikleyici ve koşul bölümleri kalktı. Akıştaki kalem ilgili parçayı pencerede açar, düğmeler düğümün yanındadır.
- **Teknik:** alan düzenleyicisi yine tektir, yalnızca yeri değişti. Pencere `EditorDefinition.Clone()` kopyasında çalışır; "Uygula" kopyayı bırakır, "İptal" önceki tanıma döner. Yeni adım pencereyle eklenir ve aksiyon seçilmeden uygulanamaz; böylece akışta "(eylem seçilmedi)" adımı birikmez. `AutomationEditorFocusContractTests` konusu kalmadığı için silindi.

### Yolculuk ekranları, dilim 6 notu (çıkış koşulu önizlemesi)

- **Ekran:** yolculuk ayrıntısındaki "Çıkış koşulu" sekmesinde "Önizle": düzenleyicideki (kaydedilmemiş) koşulu, yolculuğun hedef türü için çalıştırır; koşulu şu an sağlayan hedef sayısını, süreyi ve ilk 5 satırı gösterir. Satırlar alıcı görüntüleme yetkisine bağlıdır (yetki yoksa yalnızca sayı ve bu söylenir). Koşul değişince önceki önizleme silinir.
- **Mevcut uç nokta:** segmentin `POST /api/marketing/segments/preview` ucu olduğu gibi kullanılır (`marketing.segments.read`; sayı alan yetkisi ve veri kapsamıyla hesaplanır, hiçbir şey yazılmaz). Yeni uç nokta, servis ve migration yoktur; bu yüzden R3 oturumunun migration'ıyla çakışma konusu değildir.
- **Anlam (ekranda yazar):** sayı **tüm** hedeflerin içindeki eşleşmedir, yolculuğun giriş segmenti içindekilerin değil. Koşulu zaten sağlayan hedef yolculuğa girmez; etkin kayıtlardan koşulu sağlayanlar bir sonraki giriş turunda çıkar (dilim 2c-3). "Giriş segmentindeki kaç hedef etkilenir" sorusu ayrı bir hesaptır ve bu dilimde yoktur.
- **Bilerek yapılmadı:** giriş segmentiyle kesişim sayısı, etkin kayıtlardan kaçının çıkacağı (her ikisi de segment motorunda yeni bir sorgu ister), sayfalama.
- **Testler:** önizleme ucunun davranışı (sayı, tenant izolasyonu, izin, geçersiz koşul) `SegmentTests` ile zaten sınanır; bu dilim yalnızca o ucu çağıran arayüzdür ve yeni sunucu mantığı eklemez. Arayüz için yeni birim testi eklenmedi (çizim dışında mantık yok). Ekran görüntüsü açık/koyu temada alınamadı (yerelde SQL Server yok).
