# ADR-0078: Lojistik kayıt kapsamı

- **Durum:** Kabul edildi, 26 Aralık 2026.
- **Bağlam:** Rol/kapsam denetimi, kayıt kapsamının (ADR-0026, ADR-0030, ADR-0070) Lojistik'te uygulanmadığını gösterdi: kapsamı "Kendi" olan kullanıcı bütün talep, sevkiyat ve seferleri görüyordu.

## Kararlar

- **K1 Sorumlu alanı:** talep, sevkiyat ve seferde `ownerId` (nullable, yabancı anahtar yok). Yeni kayıtta işlemi yapan etkin üye yazılır (destek erişimi ve kullanıcısız sistem işi boş bırakır); onayla açılan sevkiyat talebin sorumlusunu devralır. Sorumlusuz kayıt yalnız "Tümü" kapsamında görünür.
- **K2 Geri doldurma migration içinde:** eski kayıtların sorumlusu denetim kaydındaki oluşturandır (sevkiyatta talebininki). Veri adımı migration'dadır, çünkü tek paylaşımlı veritabanında sütun ile veri birlikte gelmeli; aksi halde kapsam devreye girdiğinde kayıtlar sahipsiz görünür. Tenant başına, RLS altında ve yeniden koşulabilir.
- **K3 Alt kayıtlar üstü izler:** durak ve masraf seferi, teslim kanıtı ve takip bağlantısı sevkiyatı. Üst okunamıyorsa "bulunamadı", okunup güncellenemiyorsa 403. Bunun dışında zincirde devralma yoktur: sefer sorumlusu başkasının sevkiyatını sorumlu olduğu seferden dolayı görmez.
- **K4 Sürücü istisnası:** sürücü kartına bağlı kullanıcı (`logistics.Drivers.UserId`) seferde ikinci sorumlu sayılır (ekip lideri üyesinin sürdüğü seferi görür) ve sürdüğü seferdeki sevkiyatları okur; bu, K3'teki "devralma yok" kuralının bilinçli istisnasıdır. Yazmalar yalnız sorumlu üzerindendir; sürücünün izinli yazmaları: durakta varış, not ve durak dosyası, masraf oluşturma, düzenleme, fiş ve yeniden onaya gönderme, teslim ve kanıt dosyası. Onay, ret, aktarım, sefer ve sevkiyat eylemleri ve takip bağlantısı kapalıdır. Bağı yalnız sefer okuma kapsamı "Tümü" olan yönetici kurar (kimse kendini bağlayıp erişimini genişletemez).
- **K5 Kapı bayrakları:** `cascade` (onayın açtığı sevkiyat, sefer iptalinin sevkiyatları bırakması ve masrafları reddetmesi kapsam dışında da tamamlanır) yalnız `LogisticsWorkflow`'da, `driverAllowed` (teslim) yalnız `ShipmentDelivery`'de açılabilir; `LogisticsCascadeRulesTests` denetler.
- **K6 Okumalar:** pano, firma sevkiyat özeti ve kârlılık listesi aynı kapsamı uygular; kârlılıkta görünen seferin toplamları bölünmez; müşteri ve güzergâh kırılımları ile CSV de görünen seferin bütün sevkiyatlarını içerir (navlun, sefer ve masraf okuma izinleri yine aranır). Bütünlük denetimleri (sefer uyumu, çakışma, tekillik, numaralama), otomasyon taraması, güzergâh marjı ve herkese açık takip sayfası kapsamsızdır. Sahip kümesini modülde yalnız `LogisticsOwnerScope` ister.
- **K7 Devir:** `IModule.OwnedRecords` açık talep (yeni), sevkiyat (planlama bekliyor, planlandı, yükleniyor, yolda) ve seferi (planlanıyor, hazır, yolda) bildirir; yalnız sorumlu değişikliği kilitli durumda da serbesttir.

## Bilinen sınırlar

- Lojistikte paylaşım ucu (ADR-0069) yoktur; `IParentScopedRecordStore` ve `SharedIds` uygulanmadı.
- Rapor erişim damgası (`ReportAccessStamp`) yalnız sorumlu kümesini özetler; sürücü bağındaki değişiklik damgayı değiştirmez.
- Migration'dan sonra eski sürümün yazdığı satırlar sorumlusuz kalır (yalnız "Tümü" görür).
- Sürücü seferi başlatamaz ve tamamlayamaz. Varış girişi `trips.write` ister ve bu izin sefer oluşturmaya da yeter; ayrı bir "varış" izni sonraki iştir.

## Ek: ekranlar (26.12.2026)

- Sorumlu seçimi üye lookup'ıyla yapılır (`logistics.request-owner`, `logistics.shipment-owner`, `logistics.trip-owner`). Lookup, Sipariş ve Destek'teki üye lookup'ları gibi yalnız oturum ve tenant ile korunur, ayrıca izin aramaz: firmanın etkin üyelerinin adı firma içinde gizli sayılmaz (destek üyeliği ve başka firma hariçtir). Seçilen sorumlu sunucuda yine atama kapsamıyla doğrulanır.
- Sefer ekranı kullanıcının göremediği sevkiyatların yalnız sayısını söyler (denetimdeki iptal edilmemiş sevkiyat sayısı eksi görünenler); sevkiyat listesi tek sayfaya sığmazsa satır gösterilmez.
