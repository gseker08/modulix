# ADR-0071: Pozisyon hiyerarşisi (okuma kapsamı)

- **Durum:** Kabul edildi, 21 Aralık 2026.
- **Bağlam:** [ADR-0070](0070-yonetici-hiyerarsisi.md) doğrudan yönetici ilişkisiyle okuma görünürlüğü verir; yönetici ilişkisi kişiye bağlıdır. Kurumlar yetkiyi kişiden bağımsız, kadro (pozisyon) ağacıyla da kurmak ister: pozisyondaki kişi değişse de görünürlük pozisyonla kalır. ADR-0070 K4'te sonraya bırakılan pozisyon kipi bu kararla eklenir.

## Kararlar

- **K1 Yalnız okuma:** ADR-0070 K1 ve K8 aynen geçerlidir. Pozisyon yalnızca okuma kümesini genişletir; yazma, silme, atama ve paylaşım temel okumayla kesilir (okuma=Ekip, yazma=Tümü tuzağı dahil). Platform kapsam tavanı Own ise eklenmez (ADR-0070 K2). Üst pozisyondaki üye, en çok `core.hierarchy.depth` seviye alttaki pozisyonların üyelerini görür; akran, aynı pozisyondakiler ve üst pozisyonlar görünmez; pozisyonsuz üye yalnızca temel kapsamını görür.
- **K2 Tek kip:** `core.hierarchy.mode` tektir: `off` (varsayılan) | `manager` | `position`. Aynı anda yalnızca biri çalışır; yönetici ve pozisyon ilişkileri birbirini etkilemez.
- **K3 Tablolar:** `core.Positions` (Id, TenantId, ParentPositionId, Name, IsActive, Version, CreatedAt; kök = üstü null; aynı üst altında ad benzersiz, kökler dahil; `ParentPositionId <> Id` denetimi) ve `core.MembershipPositions` (üyelik başına tek pozisyon, `UNIQUE(TenantId, MembershipId)`). İkisi de tenant tablosudur: RLS (`TenantIsolationSql.AddTable`), `ICompanyShared`, tenant-export ve tenant-delete kapsar (self-FK silmeyi engellemez).
- **K4 Ortak derinlik:** `core.hierarchy.depth` (1-100, varsayılan 3) iki kipte de ortaktır; pozisyon kipinde derinlik pozisyon seviyesidir.
- **K5 Boş pozisyon:** üyesi olmayan ara pozisyon derinliğe sayılır; birden çok kök serbesttir.
- **K6 Kapalı pozisyon:** kapatılan pozisyona yeni atama yapılmaz (422); ağaçta köprü olarak kalır, alt pozisyonlar ve üyeler durur, görünürlük zinciri kopmaz.
- **K7 Silme:** alt pozisyonu ya da üyesi olan pozisyon silinemez (409); boş yaprak silinir. Kapatma silmenin güvenli yoludur.
- **K8 Destek üyeliği:** atanamaz (422); destek üyeliği üst pozisyonda olsa okuma kazanmaz ve ast da sayılmaz (ADR-0028). Atama yalnızca Active üyelikle yapılır.
- **K9 Yönetim:** `core.users.manage` ile `GET/POST /api/positions`, `PUT/DELETE /api/positions/{id}`, `GET /api/positions/{id}/members`, `PUT /api/users/{membershipId}/position`; yeni izin yoktur. Taşıma ve atama serileştirilebilir işlemde yapılır, 1205 bir kez yeniden denenir, sonra 409; eşzamanlı iki taşıma birlikte döngü yaratamaz. Kendisi ya da döngü 422, sürüm çakışması ve ad çakışması 409, firma başına en çok 2000 pozisyon (422). Her değişiklik denetim kaydına yazılır (`core.position`; atama `core.membership` üzerinde `position` alanı).
- **K10 Yükseltme koruması ve kabul edilen risk:** yönetici (sistem rolü) olmayan işlemci kendi pozisyonunu değiştiremez, kendi pozisyonuna ya da altındaki bir pozisyona üye koyamaz, kendi pozisyonunu içeren alt ağacı taşıyamaz ve pozisyonu hedef üstün atası olacak biçimde taşıyamaz (403); yönetici rollü üyenin pozisyonunu yalnızca yönetici değiştirir. **Kabul edilen risk:** üçüncü kişiye atama serbesttir; `core.users.manage` sahibi bir kişiyi başkasının altına koyarak o kişiye okuma görünürlüğü verebilir (ADR-0070 K7 ile aynı gerekçe: izin zaten kullanıcı yönetimini kapsar, değişiklikler denetlenir).
- **K11 Mod geçişi:** moddan çıkışta pozisyon ve atamalar silinmez; yeniden açılınca olduğu gibi geçerlidir.
- **K12 Sınır:** kapsam hesabında kenar tavanı 2000'dir (`OrderBy(Id)` ile deterministik); firma başına pozisyon sınırı da 2000'dir.

## Sonuçlar

- Ağaç yönetim yetkisi `core.users.manage`dir: yönetici olmayan bir yetkili, kendi okuma kapsamını büyütmediği sürece başka pozisyon alt ağaçlarını taşıyabilir; bu, yönetici hiyerarşisindeki üçüncü kişi ataması riskiyle aynıdır ve kabul edilmiştir.
- Görünürlük kişiden kadroya taşınabilir; kişi değişince yalnızca atama güncellenir.
- Erişimi denetle ekranı yeni nedeni `position-hierarchy` (`RecordAccessReason.PositionHierarchy` = 9) ile gösterir; `Hierarchy` = 8 yönetici kipinde kalır.
- Erişim önbelleği pozisyon ve atama değişiminde geçersiz kılınır (`AccessCacheInvalidator`).
- Okuma sorgusu pozisyon kipinde bir pozisyon kümesi ve üyelik kümesi daha okur; 2000 sınırı sorgu maliyetini sınırlar.
- Ayrıntı ve uçlar README "Pozisyon hiyerarşisi" bölümündedir.
