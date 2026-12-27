# ADR-0083: Depo kayıt kapsamı (gümrük beyannamesi)

- **Durum:** Kabul edildi, 27 Aralık 2026.
- **Bağlam:** Rol/kapsam denetimi, kayıt kapsamının (ADR-0026, ADR-0030, ADR-0070) Depo'da uygulanmadığını gösterdi: kapsamı "Kendi" olan kullanıcı bütün beyannameleri görüyordu. Kapsam kişi bazlıdır; Filo (ADR-0080) ve Lojistik (ADR-0078) deseni izlenir.

## Kararlar

- **K1 Kapsamlanan türler:** yalnız `warehouse.customs-declaration` sorumlu (`ownerId`) alır; `warehouse.customs-declaration-line` beyannameyi izler. Tesis, alan, lokasyon seviyesi, lokasyon, stok kartı, parti, stok hareketi, stok bakiyesi, vekâlet ve rejim bağlaması kapsamsızdır. Stok defteri herkese aynı bakiyeyi verir; kapsam dışı beyannamenin içeriği parti bağı üzerinden açılmaz.
- **K2 Sorumlu:** nullable, yabancı anahtar yok. Verilmezse işlemi yapan etkin üye (destek erişimi ve sistem boş). Yeni sorumlu etkin üye olmalı ve atama kapsamında bulunmalıdır. Sorumlusuz beyanname yalnız "Tümü" kapsamında görünür. İptal edilmiş beyannamede de sorumlu değiştirilebilir.
- **K3 Yanıtlar:** kapsam dışı okuma 404, okunup yazılamayan 403. Satır ekleme, güncelleme ve silme (dosya ve not dahil) beyannamenin güncellemesidir.
- **K4 Süzgeç yeri:** depolar kapsamı yalnız boru hattının verdiği `RecordQuery.Owners` ile uygular. Böylece firma silme ve birleştirme koruması kapsam dışı beyannameleri de sayar. Boru hattı dışındaki tek okuma olan pano beyanname bölümü süzgeci elle uygular; sahip kümesi yalnız `WarehouseOwnerScope`'ta sorulur.
- **K5 Bütünlük kapsamsız:** tescil no ve dış referans tekilliği, satır no tekilliği, "satırı olan silinemez", iptal kuralı, parti–satır bağının varlık denetimi.
- **K6 Paylaşım yok:** beyanname paylaşılamaz (`SupportsSharing = false`).
- **K7 Devir:** `IModule.OwnedRecords` yalnız taslak kategorisindeki beyannameleri bildirir (`open=true`); tescilli ve iptal edilenler eski sorumluda kalır.
- **K8 Geri doldurma migration içinde** (`WarehouseRecordOwner`): sorumlu, denetim kaydındaki oluşturandır (aynı tenant'ın destek dışı üyesiyse). Tenant başına, RLS altında, yalnız boş satırlar; yeniden koşulabilir. Sütun nullable olduğu için önceki sürüm çalışmaya devam eder.

## Yükseltme notu

- Rol şablonlarının kapsamı "Tümü" olduğu için davranışları değişmez. Yalnız kapsamı daraltılmış ve beyanname okuma izni olan roller daha az beyanname ve satır görür.
- Oluşturanı bilinmeyen (ya da oluşturma satırı `audit-archive` ile arşivlenmiş) beyannameler yalnız "Tümü" kapsamında görünür.

## Bilinen sınırlar

- Tekillik iletisi, görülmeyen bir beyannamenin tescil numarasının (ya da dış referansının) var olduğunu belli eder.
- Gizli bir beyanname satırının kimliğini bilen kullanıcı ona parti bağlayabilir; satırın içeriği yine okunamaz.
- Firma tarafından özelleştirilmiş form düzeninde yeni "Sorumlu" alanının yeri form tasarımı kurallarına göre belirlenir.
- Geri alınan sürüm çalışırken oluşturulan beyannameler sorumlusuz kalır.
