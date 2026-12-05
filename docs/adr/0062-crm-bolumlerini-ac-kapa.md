# ADR-0062: CRM kayıt türlerinin firma bazında açılıp kapanması

- **Durum:** Kabul edildi (3 Aralık 2026).
- **Karar sahibi seçimi (3 Aralık 2026):** "İkisi birden": platform sahibi lisansla izin verir, firma yöneticisi izin verilenler içinde kapatabilir.

## Bağlam

Her müşteri CRM'in her parçasını kullanmıyor: bazısında müşteri adayı aşaması yok, bazısı fırsat takibi yapmıyor. Bugün tek açma kapama birimi **modüldür** (CRM açık/kapalı). Kayıt boru hattında kayıt türü düzeyinde bir hak noktası zaten var (`IRecordStore.FeatureKey` → `IEntitlementService.CanUseAsync`), ama yalnızca modül hakkına bakıyor ("Plan bazlı özellik hakları E5'te gelir" notu).

## Karar

### 1. Özellik (feature) kavramı

- Modül, kapatılabilir parçalarını `IModule.OptionalFeatures` ile beyan eder: anahtar, ad, kapsadığı kayıt türleri, izinler, menü öğeleri, bağımlılıklar.
- CRM'in ilk listesi:
  - `crm.leads` (Müşteri adayları): aday, web formu, puanlama kuralı.
  - `crm.opportunities` (Fırsatlar): fırsat, fırsat kişisi ve rakibi.
  - `crm.quotes` (Teklifler): teklif, kalem, onay kuralı, vekâlet.
  - Satış sözleşmeleri ayrı `contracts` modülüdür ve zaten modül düzeyinde açılıp kapanır; bu ADR'de bölüm değildir.
- Firma, Kişi, Aktivite, Ürün/Fiyat çekirdektir ve kapatılamaz.
- Bağımlılık doğrulaması `FeatureDependencyRules` ile (ModuleDependencyRules kalıbı) kurulur; CRM'de sert bağımlılık yoktur. Teklif fırsata yumuşak bağlıdır: Fırsatlar kapalıyken teklif fırsatsız çalışır, fırsat bağı yazmada yok sayılır.

### 2. İki katmanlı hak

| Katman | Kim | Nerede | Etki |
|---|---|---|---|
| Lisans | Platform sahibi | Plan (`PlanFeatures`) ve firma istisnası | Lisansta olmayan özellik firmada hiç görünmez, firma açamaz. |
| Tercih | Firma yöneticisi | CRM Ayarları > "Kullanılan bölümler" | Lisanslı özelliği kapatır ya da yeniden açar. |

Etkin hak şöyle hesaplanır: **modül açık VE lisans izin veriyor VE firma kapatmamış**. Bunu tek bir çözümleyici (`IFeatureAccess`) yapar ve oturumda önbelleğe alınır.

### 3. Kapalı özelliğin davranışı

- **Sunucu:** kayıt boru hattı, lookup, rapor veri kümesi, dışa aktarma ve iş akışı uçları 403 döner ("Bu bölüm firmanızda kapalı"). Arka plan işleri ve olay aboneleri o özelliğin işini atlar.
- **Arayüz:** menü öğesi, liste, form sekmesi, ilgili alan (ör. teklifte "Fırsat" alanı), rapor kaynağı, otomasyon kayıt türü ve form tasarımı gizlenir.
- **Diğer modüller (ADR-0044):** sözleşme servisleri "yok" döner. Örnekler: Sipariş ekranında kaynak teklif ve fırsat bağlantısı gizlenir (Destek modülünde fırsat bağı yoktur); aday dönüşümünde fırsat oluşturulmaz; Pazarlama kampanyasının aday bağı gizlenir.
- **Veri:** silinmez, dışa aktarmada (tenant-export) kalır. Özellik yeniden açılınca her şey yerinde olur.
- **Denetim:** açma ve kapama denetim kaydına yazılır.

### 4. Şema

- **Platform (migration, RLS dışı):**
  - `platform.PlanFeatures`: planın içermediği özellikler; varsayılan "hepsi dahil".
  - `platform.TenantFeatureOverrides`: platform sahibinin firma bazlı istisnası.
- **Firma tercihi:** mevcut firma ayarları tablosunda (`crm.features.disabled`); migration gerekmez.
- Migration yalnızca yeni tablo ekler: geriye uyumlu ve kesintisiz, `Down` ile geri alınabilir.

## Dilimler

1. **Çekirdek:** beyan, çözümleyici, boru hattı adımı, menü ve oturum, firma ayar ekranı (yalnızca tercih katmanı; tüm özellikler lisanslı sayılır). Migration yok.
2. **Lisans katmanı:** platform panelinde plan ve firma istisnası; migration.
3. **Bağlar:** dönüşüm, teklif ve sipariş alanları, raporlar, otomasyon, form tasarımı, diğer modüllerin bağları.

## Testler

Her dilimde dört test türü yazılır: mutlu yol, hata/doğrulama (bağımlı özellik kapatılamaz), tenant izolasyonu (A'nın kapatması B'yi etkilemez), yetki (yönetici olmayan değiştiremez; kapalı özelliğe API 403).

## Kararlar (3 Aralık 2026, kullanıcı)

1. Kapalı bölümün verisi tamamen gizlidir (salt okunur görünüm yok); silinmez, tenant-export'ta kalır.
2. Sektör profili kapalı bölümü hedefliyorsa kapatma engellenmez, yalnızca uyarılır (ayar ekranı, profilin eklediği alan/değer sayısı).
3. Kontrol iki katmanlıdır: platform lisansı (dilim 2) ve firma yöneticisi (dilim 1, `core.settings.manage`). Dilim 1'de her bölüm lisanslı sayılır.
4. Satış sözleşmeleri modül düzeyinde kalır.
5. Uygulama notları (dilim 1): kapalı bölümün izinleri `CurrentAccess` içinde geçersiz sayılır (uç noktalar, menü, arama kapanır); kayıt boru hattı lisans adımı kayıt türünün bölümünü de denetler (403, "Bu bölüm firmanızda kapalı ya da lisansınızda yok"); aday dönüşümü Fırsatlar kapalıyken fırsat açmaz (sonuçta `OpportunityId` boş Guid).
6. Not: sektör profilinin "gerekli özellik" beyanı yoktur; uyarı profilin alan ve liste değerlerinden türetilir. Diğer modül formlarında alan gizleme ve Pazarlama segment/alıcı kaynaklarının kapalı bölümü atlaması dilim 3'tedir.

## Dilim 2a notları (4 Aralık 2026): platform lisans katmanı (çekirdek, API, migration)

- Etkin hak = modül açık VE lisans izin veriyor VE firma kapatmamış. Lisans iki platform tablosundadır (`PlatformFeatureLicenses` migration'ı, yalnızca tablo ekler, Down siler): `platform.PlanFeatures` (planın **dışladığı** bölümler; satır yoksa dahil, yeni bölüm tüm planlarda otomatik dahil) ve `platform.TenantFeatureOverrides` (firma istisnası: Allow/Deny, gerekçe zorunlu, süresiz, geri alınır, silinmez; bölüm başına tek geçerli kayıt filtreli benzersiz indeksle).
- Çözüm `FeatureLicenseRules`: geçerli firma istisnası > planın dışlaması (yalnızca geçerli, kapanmamış abonelik varsa) > izinli; bağımlılığı lisanssız olan bölüm de lisanssızdır (zincir dahil). `FeatureAccess.ClosedFeaturesAsync` = firma tercihi + lisanssızlar, bu yüzden menü, izin, 403, lookup, otomasyon ve işler ek kod olmadan uyar. Firma ekranı (`GET /api/tenant/features`) lisanssız bölümü göstermez; firmanın kayıtlı tercihi korunur, tercihteki lisanssız anahtar sessizce kabul edilir (`FeatureDependencyRules.Validate(..., unlicensed)`).
- Tutarlılık: lisanslı bölümün bağımlılığı lisanssız bırakılamaz (plan kaydı ve istisna yazımı reddeder; plan değişikliği geçerli abonelerin istisnalarıyla birlikte denetlenir; önceden var olan ihlal engellemez).
- Uçlar: plan lisansı `POST/PUT /api/platform/plans` (`ExcludedFeatures`, Finans; `GET` yanıtı bölüm kataloğunu da verir), firma lisansı `GET/PUT /api/platform/tenants/{id}/features[/{key}]` ve `POST .../revoke` (istisna yazma Operasyon veya Finans, `PlatformAccessRules`). Önbellek geçersiz kılma gerekmez: `FeatureAccess` istek başına veritabanından okur. Platform denetimi `tenant.feature-license-set/-revoked` ve plan before/after; firma denetimine de yazılır.
- Arayüz (plan editörü, firma detayı bölümü) dilim 2b'dedir.

## Dilim 3 notları (4 Aralık 2026): diğer modüller

- Kayıt boru hattı kapalı bölümün türüne referans veren alanı yazmada sessizce atar; form düzeni o alanı göstermez. Tekliften sipariş/sözleşme oluşturma (önizleme dahil) Teklifler kapalıyken 403 verir. Segment ve kampanya, hedef türü kapalı bölümün kayıt türüyse (Müşteri adayı) oluşturulamaz ya da bu türe çevrilemez; mevcut kayıtlar ve üyeler korunur, yeni hedef eklenemez.
- Arayüz (3b): `GET /api/tenant/access` yanıtı `ClosedEntities` (kapalı bölümlerin kayıt türleri) taşır; `SessionState.IsEntityOpen/IsFeatureOpen` yalnızca gizleme içindir. Sipariş ve sözleşme ekranlarında teklif/fırsat bağlantısı, "Teklif" sütunu, tekliften sözleşme girişi ve segment/kampanya hedef türü seçicisindeki "Müşteri adayı" kapalıyken gizlenir; mevcut kayıt kapalı türdeyse uyarı gösterilir. Sunucu denetimi asıldır.
