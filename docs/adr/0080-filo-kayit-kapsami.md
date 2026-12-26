# ADR-0080: Filo kayıt kapsamı

- **Durum:** Kabul edildi, 26 Aralık 2026.
- **Bağlam:** Rol/kapsam denetimi, kayıt kapsamının (ADR-0026, ADR-0030, ADR-0070) Filo'da uygulanmadığını gösterdi: kapsamı "Kendi" olan kullanıcı bütün araçları, bakımları ve araç belgelerini görüyordu. Lojistik deseni (ADR-0078) izlenir.

## Kararlar

- **K1 Sorumlu alanı:** araçta `ownerId` (nullable, yabancı anahtar yok). Yeni araçta işlemi yapan etkin üye yazılır (destek erişimi ve kullanıcısız sistem işi boş bırakır). Sorumlusuz araç yalnız "Tümü" kapsamında görünür.
- **K2 Geri doldurma migration içinde:** eski aracın sorumlusu denetim kaydındaki oluşturandır (aynı tenant'ın destek dışı üyesiyse). Tenant başına, RLS altında, yalnız boş satırlar; yeniden koşulabilir. Sütun nullable olduğu için önceki sürüm çalışmaya devam eder.
- **K3 Alt kayıtlar aracı izler:** bakım kaydı, araç belgesi (ADR-0079 `ICredentialOwnerAccess`), dosya ve not. Araç okunamıyorsa "bulunamadı", okunup güncellenemiyorsa 403.
- **K4 Bütünlük kapsamsız:** `IVehicleDirectory`, plaka ve şasi tekilliği (ileti sorumlu ya da kimlik vermez), bakımdan araca türetilen alanlar ve otomasyon taraması.
- **K5 Lojistik araç seçicisi muaf:** sefer (çekici, dorse) ve sürücü (varsayılan araç) seçicileri sahip kapsamını uygulamaz; dağıtıcı kendi sorumlu olmadığı aracı sefere atayabilmelidir. Muafiyet sunucu tarafı tanımıdır (`LookupDefinition.IgnoresOwnerScope`, genel mekanizma) ve **yalnız seçicinin kullanıldığı türe yazabilene** açılır (`logistics.trips.write`, sürücü seçicisinde `logistics.drivers.write`); böylece yalnız okuyan biri seçiciyle filoyu tarayamaz. Araç okuma izni, lisans ve hassas alan kuralları aynen geçerlidir; yanıt yalnız etiket (plaka, marka, model) taşır. Arama ve kimlikten çözümleme aynı kuralı uygular.
- **K6 Devir:** `IModule.OwnedRecords` pasif olmayan aracı bildirir; rol kapsam ekranında "araç" türü görünür.

## Yükseltme notu

- Kapsamı "Tümü" olmayan roller bu sürümden sonra daha az araç, bakım ve araç belgesi görür. Geniş görmesi gereken rollere Filo aracı için "Tümü" kapsamı verilmelidir.
- Eski araçlar oluşturanına bağlanır; oluşturanı bilinmeyenler yalnız "Tümü" kapsamında görünür.
- Sefer yazma izni olmayan ve araç kapsamı dar olan kullanıcı, başkasının aracının plakasını sefer ekranında ve panoda göremez.

## Bilinen sınırlar

- Filoda paylaşım ucu (ADR-0069) yoktur.
- Sürücünün kendi aracını görmesi ve ekranlardaki sorumlu alanı ile sütunu sonraki adımlardır.

## Ek notlar (inceleme, 27.12.2026)

- Geri doldurma yalnız `core.AuditLog`'u okur; oluşturma satırı `audit-archive` ile arşivlenmiş (24 aydan eski) araç sorumlusuz kalır ve yalnız "Tümü" kapsamında görünür. Yönetici bu araçlara sorumluyu elle atar.
- Muaf araç seçicisinin metin araması şasi numarasında da eşleşir; sefer ya da sürücü yazma izni olan kullanıcı kapsamı dışındaki aracı şasi numarasının bir parçasıyla bulabilir. Yanıt yalnız plaka, marka ve modeli taşır. Kabul edilen sınırdır.
- Muaf seçicilerin listesi `OwnerScopeBypassRulesTests` ile sabittir; yeni muafiyet bu listeye gerekçesiyle eklenir.
- Filo'da kayıt paylaşımı (ADR-0069) yoktur; eklenirse depoların yazma denetimi paylaşımı da hesaba katmalıdır.
