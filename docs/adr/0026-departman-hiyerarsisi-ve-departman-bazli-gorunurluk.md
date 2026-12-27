# ADR-0026 — Departman hiyerarşisi, departman bazlı rol ataması ve kayıt görünürlüğü (bayi yönetiminin erişim katmanı)

Durum: **kabul edildi** (2 Kasım 2026). Uygulama dilimlerle ilerler; her dilimin durumu bölüm 10'dadır. Yalnızca kodla ve testle doğrulananlar "yapıldı" yazılır; bu belge tek başına hiçbir şeyi uygulamaz.

## 1. Bağlam ve amaç

Bayi (kanal/iş ortağı) sürecini Dynamics CRM'deki gibi **departman ağacıyla** yönetmek istiyoruz: merkez kök departmandır, bayiler onun alt departmanlarıdır, bayi çalışanları ana uygulamada normal kullanıcıdır ve kayıt görünürlüğü kullanıcının departmanına göre belirlenir.

**Terim:** arayüzde ve belgelerde "departman" kullanılır; "birim" depoda ölçü birimi (`crm.units`, ADR-0008'deki "ürün, birim") anlamında zaten geçtiği için karışır. Kodda `CLAUDE.md`'deki `BusinessUnit` adı korunur. `Team` sınıfının açıklamasındaki "ekip ya da departman" ifadesi, ikisi karışmasın diye uygulama diliminde "ekip" olarak düzeltilir.

Bu belge **yalnızca erişim ve organizasyon katmanını** kapsar: departman ağacı, kullanıcı–departman üyeliği, rolün departmana atanması, departman bazlı kayıt kapsamı ve kullanıcı kartı. Bayinin **ticari** tarafı (iş ortağı profili, roller, satış kanalı, yönlendirme/inceleme, fırsat katkısı, komisyon) ayrı bir karardır (bölüm 9, ADR-0027 adayı). Departman ağacı bayiye özgü değildir; şube, depo, antrepo gibi yapılar da aynı yeteneği kullanır, bu yüzden Core'dadır ve sektöre özel mantık içermez.

Tenant başına ayrı veritabanı yoktur (ADR-0020); tek paylaşımlı `Modulix` veritabanı, `TenantId` + EF filtresi + RLS.

## 2. Mevcut durum ve boşluk matrisi (kod kanıtıyla)

| Gereksinim | Durum | Kanıt | Yapılacak |
|---|---|---|---|
| Departman hiyerarşisi (`BusinessUnit`) | **Yok** | `CLAUDE.md` yetki modelinde `BusinessUnit` ve "birim" kapsamı hedef olarak yazılı; kodda karşılık sınıf bulunamadı. `RecordScope` yalnızca `All=1, Team=2, Own=3` (`Core.Contracts/Authorization/RecordScope.cs`; aynı enum `Shared/Access/AccessContracts.cs:64`'te kopya) | Departman ağacı |
| Şube | Var, düz | `Branch` (`Core/Organization/Company.cs:56`): üst departmanı yok, "kapsam sınırı değil, idari birim" | Dokunulmaz |
| Ekip | Var, düz, çok üyeli | `Team` (`Core/Teams/Team.cs:9`, "ekip ya da departman"), `TeamMembers`; kişi birden çok ekipte olabilir | Dokunulmaz; departmanla karıştırılmaz (K1) |
| Rol ataması | Yalnızca kullanıcı (üyelik) | `MembershipRole(MembershipId, RoleId)` (`Core/Authorization/MembershipRole.cs`); `MembershipPermissions.GetAsync` (`Infrastructure/Authorization/MembershipPermissions.cs:28`) | Departman düzeyi atama |
| Kapsam hesabı | Rollerin **en küçük sayısı** | `ScopeOf` → `DefaultIfEmpty(Own).Min()` (`MembershipPermissions.cs:57`) | Sahip kümelerinin birleşimi (K5) |
| Kayıt görünürlüğü | Tek noktada, sahip kümesi | `MembershipDataScope.GetOwnersAsync` (`MembershipDataScope.cs:20`): `null`=tümü, `Team`=ekip arkadaşları, diğer=kendisi; olay aboneliğinde `null` | Departman kümeleri aynı noktaya eklenir |
| Ortak firma/kişi kısıtı | Var, aynı sahip kümesini izler | `CrmSharedRecordVisibility` (`Crm/Records/CrmSharedRecordVisibility.cs:28`, ADR-0010): kapsam dışı kayıt **asgari kimlik bilgisiyle** görünür | Kümeye kendiliğinden uyar; asgari kimlik ayarı (K8) |
| Kullanıcı kartında departman | **Yok** | `UserDto` (`Shared/Users/UserContracts.cs:19`) departman alanı taşımaz | Alan + ekran |
| Son yönetici koruması | Yalnızca doğrudan atama | `AdministratorGuard` (`MembershipRoles` üzerinden, satır 54 ve 74) | Sistem rolü departmana atanamaz (K6) |
| Rol silme/devir | Yalnızca doğrudan atama | `RoleService` (satır 127 ve 287) | Departman atamaları aynı işlemde taşınır |
| Dış kullanıcı kimliği | **Bulunamadı** | `Core` altında `External/Guest/IsExternal/MembershipType` araması boş; dış erişim yalnızca teklif bağlantısı ve anket portalı (`QuoteShareLink`, `SurveyPortal`) | Gerekmez: bayi çalışanları tenant kullanıcısıdır (K2) |
| Şirket süzgeci | Var, yalnızca uygulamada | ADR-0008 | Departman süzgeci aynı düzeyde (RLS tenant'ta kalır) |
| Üyelik tablosu | Platform şeması, RLS dışı | `CLAUDE.md` | Departman bilgisi tenant tablosunda tutulur (K3) |

## 3. Mimari kararlar

**K1 — Yeni `BusinessUnit` (Core); `Team` olduğu gibi kalır.** `Team` çok üyelidir (bir kişi birden çok ekipte), düzdür ve "ekibimin kayıtları" davranışı vardır. Kayıt görünürlüğünü belirleyen departman ise **tek departman, hiyerarşi, kayıt kapsamı** ister. `Team`'e hiyerarşi eklemek mevcut `Team` kapsamının anlamını bozar ve "tek birincil" kuralıyla çelişir. İkisi birlikte çalışır: kullanıcının departman kapsamı ile ekip kapsamı birleşir (K5).

**K2 — Bayi çalışanları tenant kullanıcısıdır.** Ayrı dış kimlik, bayi portalı ve genel paylaşım motoru bu karar kapsamında **yoktur**. Bayi izolasyonu departman kapsamıyla sağlanır. Sonuçları: bayi kullanıcıları tenant kullanıcı kotasına girer; bayi verisi tenant'a (merkeze) aittir.

**K3 — Kullanıcı–departman ilişkisi tenant tablosundadır** (`BusinessUnitMember`). Kullanıcının tenant'a özgü örgüt bilgisi RLS dışındaki `platform.Memberships`'e sütun olarak eklenmez. `MembershipId` taşıyan tenant tabloları gibi `platform.Memberships`'e bileşik yabancı anahtarla bağlanır.

**K4 — Tek departman kuralı.** Her üyelik **tam bir** departmana bağlıdır; departmansız üyelik yoktur. Mevcut üyelikler kök departmana (merkez) backfill edilir; davette departman verilmezse kök kullanılır. Çoklu departman üyeliği kayıt sahibinin departmanını belirsiz yaptığı için bu karar kapsamında yoktur.

**K5 — Kapsam, sahip kümelerinin birleşimidir; `Min` mantığı kalkar.** Kullanıcının etkin rollerinin (doğrudan + departmandan gelen) her kapsamı bir sahip kümesi üretir; sonuç bunların birleşimidir; herhangi biri `All` ise `null` (tümü). Yeni kapsamlar mevcut enum değerlerini değiştirmeden eklenir: `Unit = 4`, `UnitAndBelow = 5`. Sayısal sıra genişliği temsil etmez; hesap kümeyle yapılır. `Core.Contracts` ve `Shared` kopyaları birlikte güncellenir. Güncelleme/silme/atamada birleşime giren roller için "Ek: yazma kapsamına katkı veren roller" bölümüne bakın.

- `Unit`: aynı departmana bağlı **tüm üyeliklerin** (pasif/ayrılmış dahil) kullanıcı kimlikleri.
- `UnitAndBelow`: departmanın ve altındaki departmanların üyeleri. Kök departmanda `All`'a indirgenir.
- Departmana bağlı olmayan üyelik oluşamayacağı için "departmanı yok" durumu yalnızca bozuk veride olur; güvenli varsayılan `Own`'dır.

**K6 — Rol ataması iki düzeydedir ve toplanır.** Etkin roller = doğrudan roller ∪ kullanıcının departmanından gelen roller. Biri diğerini ezmez; kullanıcı bazında "departman rolünü kapat" yoktur (farklı yetki isteyen kullanıcı ayrı bir departmana alınır).

- `BusinessUnitRole(UnitId, RoleId, InheritToChildren)`; `InheritToChildren` varsayılan **kapalı** (merkeze verilen rol kendiliğinden bayilere inmez).
- `Role.AssignLevel` (`User` / `Unit` / `Both`); mevcut roller `User` olarak backfill edilir, yani hiçbiri kendiliğinden departmana atanamaz. Departmana atama yöneticinin açık işaretlemesiyle başlar.
- **Sistem rolü ("Yönetici") departmana atanamaz.** `AdministratorGuard` yalnızca doğrudan atamalara baktığı için bu kural son yönetici korumasını korur.
- Atayan, kendi etkin izinlerini aşan rolü (doğrudan veya departman) atayamaz; mevcut "işlemi yapanın sınırı" departman atamasına da uygulanır. Departman yöneticisi yalnızca kendi departmanı ve altında, `AssignLevel` izin verdiği rollerle atama yapar.
- Rol silinirken/devredilirken departman atamaları aynı işlemde taşınır.
- Departman rolü değişimi etkilenen kullanıcı sayısıyla birlikte denetim kaydına yazılır.

**K7 — Görünürlük sahip bazlıdır (kullanıcı tarafından onaylandı).** Kayıt, **sahibinin güncel departmanıyla** görünür; kayıtlara `OwningUnitId` eklenmez. Böylece iş tablolarında sütun/migration gerekmez ve tek noktadan (`GetOwnersAsync`) uygulanır. Bilinen sonuçlar:

- Kullanıcı departman değiştirirse kayıtları da yeni departmanla gider. Bu nedenle departman değişikliği onay ister, etkilenen kayıt sayısını gösterir ve gerekçe alır; kayıtları eski departmanda bırakmak için ADR-0004 devri ayrı komut olarak kullanılır.
- Pasif/ayrılmış üyelik departmanda kalır (silinmez) ve sahip kümesinde sayılır; böylece bayiden ayrılan çalışanın kayıtları bayide kalır. Pasif üyeliğin başka departmana taşınması engellenir veya açık uyarı ister.
- Sahibi olmayan kayıt (`OwnerId` boş) departman kapsamında görünmez; bayi kayıtlarında sahip zorunludur.
- Kayıt bazlı `OwningUnitId` (tarihsel kesinlik, sahipsiz departman kuyruğu) **ertelenmiştir**; gerekirse ayrı karar ve her tenant tablosu için migration ister.

**K8 — Kapsam dışı ortak kayıt: asgari kimlik kapatılabilir olmalı.** Bugün kapsam dışı firma/kişi genel uçlardan asgari kimlikle görünür (ADR-0010). Bayi izolasyonunda bu, merkezin ve diğer bayilerin müşteri adlarını sızdırır. Rolün kapsamı yanında **"kapsam dışı ortak kayıtlar: asgari kimlikle göster / gizle"** seçeneği olur; bayi rolleri için "gizle" önerilir. Arama, lookup, sayım ve mükerrer uyarısı aynı seçeneği izler.

**K9 — Mükerrer ve benzersizlik çakışması bilgi sızdırmaz.** Bayi, kapsamı dışındaki bir kaydın var olduğunu mükerrer uyarısından veya benzersizlik hatasından öğrenemez (ADR-0013). Kapsam dışı eşleşme ayrıntı vermeden yetkili incelemeye düşer. Otomatik birleştirme yapılmaz.

**K10 — Olay işleyicileri ve toplu çıktılar.** Olay aboneliğinde `GetOwnersAsync` bugün `null` (tenant geneli) döner (ADR-0007). Bu bilinçli kalır; ancak bayi verisini tüketen rapor, dışa aktarma ve arka plan işleri kullanıcı kapsamını ayrıca uygulamak zorundadır ve testle doğrulanır.

## 4. Veri modeli

Hepsi `ITenantEntity` + `ICompanyShared` (rol ve ekip gibi tenant genelinde ortak), RLS'e `TenantIsolationSql.AddTable` ile eklenir, tenant dışa aktarma/silme kapsamındadır.

| Tablo | İçerik ve kurallar |
|---|---|
| `core.BusinessUnits` | `Id`, `TenantId`, `ParentId` (null=kök), `Name`, `Code`, `Kind` (metadata: merkez/bayi/diğer; kodda tür koşulu yok), `Path` (türetilmiş yol), `Depth`, `IsActive`, `CreatedAt`. Tenant başına **tek kök**; `UNIQUE(TenantId, ParentId, Name)`; döngü reddedilir; derinlik ≤ 4 (ürün ilk fazda iki seviye sunar); fiziksel silme yok, kapatma var |
| `core.BusinessUnitMembers` | `MembershipId` (bileşik FK), `UnitId`; `UNIQUE(TenantId, MembershipId)` (K4) |
| `core.BusinessUnitRoles` | `UnitId`, `RoleId`, `InheritToChildren`; `UNIQUE(TenantId, UnitId, RoleId)` |
| `Roles` (mevcut) | `AssignLevel`, rol bazlı "kapsam dışı ortak kayıt" seçeneği (K8); varsayılanlar geriye uyumlu |

Departman kapatma: açık üyelik veya rol ataması varken engellenir ya da açık devir ister. Departman taşıma (üst departman değişimi) `Path`'i transaction içinde yeniden hesaplar, görünürlüğü değiştirdiği için onay ve denetim kaydı ister.

## 5. Kullanıcı kartı ve ekranlar

- **Kullanıcı kartı:** departman (yol olarak, ör. "Merkez › Marmara Bayi"), **etkin kapsam özeti** ("Departman ve altı — 14 kullanıcının kayıtları"), doğrudan roller ve departmandan gelen roller (kaynak rozetiyle), ekipler. `UserDto`'ya departman alanları ve rol kaynağı eklenir.
- **Kullanıcı listesi:** departman sütunu ve departman filtresi (sunucu tarafı).
- **Davet/düzenleme:** departman seçimi zorunlu (varsayılan kök).
- **Departman ekranı:** ağaç, üyeler, departman rolleri sekmesi, departman kapatma/taşıma.
- **Rol ekranı:** kayıt kapsamı seçimi (Tümü / Departman ve altı / Departman / Ekip / Kendi), atanabilir düzey, "bu rol kimlere atanmış" (departmanlar ve kullanıcılar ayrı), kapsam dışı ortak kayıt seçeneği.
- Menü ve düğmeler yetkiye göre sunulur; yetki yine sunucuda uygulanır.

## 6. Yetki, denetim, olay

- Yetki anahtarları çekirdek izin adlandırmasına uyar (departman okuma, departman yönetimi, departmana rol atama ayrı anahtarlardır); kayıt boru hattından geçer, uçlarda `.RequirePermission(...)`.
- Denetim: departman oluşturma/taşıma/kapatma, üyelik değişimi (eski/yeni departman, gerekçe), departmana rol atama/kaldırma (etkilenen kullanıcı sayısı), kapsam ve atanabilir düzey değişimi.
- Olay: departman/üyelik/rol değişimi mevcut olay altyapısıyla (ADR-0007) aynı transaction içinde yayımlanır; tüketici tenant bağlamını doğrular.
- Bellekte tutulan erişim hesabı istek başına bir kez yapılır (mevcut `MembershipDataScope` davranışı); departman veya rol değişikliği bir sonraki istekte geçerli olur.

## 7. Geçiş ve geriye uyumluluk

- Yalnızca ekleme: üç yeni tablo, `Roles` için iki sütun (varsayılanlı). Eski kod yeni yapıyı görmeden çalışır; kesintisizdir (tek veritabanı bütün tenant'ları etkiler).
- Backfill: her tenant için kök departman, tüm mevcut üyelikler köke; mevcut roller `AssignLevel=User`. Yeni tenant açılırken kök departman kendiliğinden oluşur.
- Geri dönüş: yeni kapsamlar ve departman rolleri kullanılmadığı sürece mevcut davranış değişmez; kök-only ağaç mevcut modelle aynı görünürlüğü verir.
- README'deki yetki ve kapsam bölümleri uygulama dilimlerinde güncellenir.

## 8. Test planı (dört test kuralı)

- **Mutlu yol:** bayi kullanıcısı kendi departmanındaki kayıtları görür; merkez (departman ve altı/kök) bütün bayileri görür; departmandan gelen rol izin verir; kullanıcı kartı etkin kapsamı doğru gösterir.
- **Hata/doğrulama:** olmayan veya pasif departman, döngü, ikinci kök, derinlik aşımı, departmansız üyelik, sistem rolünün departmana atanması, `AssignLevel` dışı rol, bitiş<başlangıç gibi aralıklar reddedilir.
- **Tenant izolasyonu:** A tenant'ının departmanı/rolü/üyeliği B'de kullanılamaz; ID ile doğrudan erişim, arama, sayım ve rapor B'nin departmanlarını döndürmez.
- **Yetki:** bayi A kullanıcısı bayi B kayıtlarını **liste, ID ile okuma, arama, sayım, lookup, rapor, dışa aktarma ve ortak firma/kişi uçlarından** göremez; kapsam dışı ortak kayıt "gizle" modunda hiç dönmez; departman yöneticisi yetkisini aşan rol atayamaz; yetkisiz kullanıcı departman/rol/kapsam değiştiremez.
- **Özel senaryolar:** doğrudan + departman + ekip kapsamının birleşimi; departman değişince görünürlüğün eski/yeni departmanda doğru değişmesi; pasif üyenin kayıtlarının bayide kalması; rol silme/devirde departman atamalarının taşınması; son yönetici koruması; olay işleyicisi ve toplu çıktıların kapsamı; mükerrer ve benzersizlik çakışmasında bilgi sızmaması.

## 9. Kapsam dışı ve sonraki kararlar

Bayinin **ticari** katmanı ayrı kararda ele alınır (ADR-0027 adayı). Bu belgeden ona devredilen sonuçlar:

- Hibrit model: **departman = erişim ve organizasyon**, **iş ortağı profili (Firma uzantısı) = ticari ilişki**; ikisi bayi departmanı ↔ iş ortağı profili bağıyla bağlanır.
- Dış kimlik, bayi portalı ve genel paylaşım motoru (önceki analizdeki en riskli dilim) büyük ölçüde gereksizleşir (K2).
- Yeniden kullanılacaklar: `CompanyRelation` (firma–firma ilişkisi, tarih aralığı, döngü kontrolü), `Lead` kaynak alanları (`Source`, `Referrer`, `ExternalSource`/`ExternalSubmissionId`), `OrderHandover` (satış devri), mükerrer mekanizması (ADR-0013). `Lead.Referrer` serbest metninden iş ortağı **tahmin edilmez**.
- Adlandırma: "kanal" Destek ve iletişim sözleşmelerinde iletişim kanalıdır; yeni kavram "satış kanalı" olarak adlandırılır. Yol haritasında `Ç13` güvenlik epic'idir; yeni epic başka numarayla anılır.
- Kayıt bazlı `OwningUnitId`, alt bayi ağı, komisyon, kota ve prim kampanyaları sonraya bırakılır.
- Hukuk: bayi çalışanının müşteri verisini görmesi için aydınlatma ve veri işleme ilişkisi ürün/hukuk kararıdır; kod bunu çözmez.

## 10. Uygulama dilimleri

| Dilim | İçerik | Durum |
|---|---|---|
| 0 | Bu ADR'nin onayı | Kabul edildi (2 Kasım 2026) |
| 1 | `BusinessUnit` ağacı, üyelik, kök backfill, departman ekranı, kullanıcı kartında departman ve listede filtre (kapsam henüz değişmez) | **Yapıldı** (birim ve entegrasyon testleriyle doğrulandı: `BusinessUnitTests`; kullanıcı yönetimi, tenant izolasyonu, tablo envanteri, dışa aktarma ve denetim sınıfları geçti; tam paket CI'da). Rol ataması ve kapsam hesabı bu dilimde yok |
| 2 | Rolün departmana atanması, `AssignLevel`, kapsamların birleşimi, `Unit`/`UnitAndBelow` kapsamları, kullanıcı kartında etkin kapsam ve rol kaynağı | **Yapıldı** (birim ve entegrasyon testleriyle doğrulandı: `RecordScopeRulesTests`, `BusinessUnitRoleTests` ve kapsam/rol/kullanıcı/tenant/denetim regresyon sınıfları; tam paket CI'da). Sınırlama: kapsam dışı ortak firma/kişi hâlâ asgari kimlikle görünür, bayi izolasyonu dilim 3'te tamamlanır |
| 3 | Kapsam dışı ortak kayıt seçeneği, mükerrer/benzersizlik sızıntı denetimi, arama/lookup/rapor/dışa aktarma doğrulaması | **Kısmen yapıldı.** Yapıldı (testle doğrulandı: `SharedRecordHidingTests`, `RoleHidingTests`): rol bazlı "kapsam dışı ortak kayıtları gizle" (K8) ortak kayıt uçlarında liste/sayım/arama/süzgeç/lookup/tekil okuma/değiştirme/silme ve mükerrer önerisinde; adsız ve kapsam içi/dışı için aynı çakışma iletisi (K9). Yapılmadı / sınırlı: vergi numarasının kullanımda olduğu iletiden çıkarılabilir (tenant içi benzersizlik; tam gizleme için bayi başına benzersizlik ya da inceleme kuyruğu gerekir); rapor/dışa aktarma/lookup kapsamı yeni testle ayrıca değil, mevcut boru hattı kapsam testleriyle doğrulandı; tenant genelinde çalışan arka plan işleri (K10) gözden geçirilmedi |
| 4 | Departman değişikliği akışı (onay, etkilenen kayıt sayısı, devir bağlantısı), pasif üyelik kuralları | **Yapıldı** (testle doğrulandı: `BusinessUnitChangeTests`): önizleme, kayıt kararı (kullanıcıyla taşı / eski departmanda kalan üyeye devret), gerekçe, tek işlemde devir + taşıma + denetim, devre dışı üye kuralları, kapsam sınırı. Sınırlar: kayıt sayımı işlemi yapanın görebildiği türlerle sınırlıdır (eksikse karar zorunlu); departman adı sızıntısı dilim 5'te kapatıldı |
| 5 | Departman görünürlüğü: yönetici olmayan işlemi yapan yalnızca kendi kapsamındaki departmanları görür ve yönetir (liste, ayrıntı, ekleme, düzenleme, kapatma, departman rolleri, kullanıcı listesi/kartındaki departman adı ve süzgeci, davet) | **Yapıldı** (testle doğrulandı: `BusinessUnitVisibilityTests`). Kullanıcı dizini dilim 6'da kapsama bağlandı |
| 6 | Kullanıcı dizini kapsamı: yönetici olmayan işlemi yapan yalnızca kendi kapsamındaki departmanların kullanıcılarını listeler ve yönetir (kullanıcı kartı, erişim, devre dışı bırakma, şifre sıfırlama, kayıt devri ve devralan, rol atama, şirket görevleri, ekip üyeliği); kapsam dışı üyelik "bulunamadı" | **Yapıldı** (testle doğrulandı: `UserDirectoryScopeTests`). Sınır: `/api/tenant/members` (atama listeleri için üye adları) bilinçli olarak tenant geneli. Ekip uçları 25 Aralık 2026'da kapsama bağlandı (aşağıdaki ek) |
| 7 | Departman ağacı yönetimi (Dynamics uyarlaması, dilim 1, sunucu): **üst departmanı değiştirme** (alt ağacıyla taşıma; önizleme + gerekçeli taşıma + denetim), **derinlik sınırı 4 yerine 8 seviye** (`MaxDepth` 7), departmana **iletişim alanları** (bölüm, telefon, e-posta, web, adres) ve **departman yöneticisi** | **Sunucu yapıldı** (testle doğrulandı: `BusinessUnitMoveTests`, `BusinessUnitTests`; ekran sonraki dilim). Ayrıntı: bölüm 12 |

## 11. Kararlar

| Karar | Öneri | Durum |
|---|---|---|
Tümü 2 Kasım 2026'da ADR'nin kabulüyle onaylanmıştır.

| Karar | Seçim | Durum |
|---|---|---|
| Sahip bazlı görünürlük (kayıt bazlı değil) | Sahip bazlı | Kabul edildi |
| Departmandan gelen rol alt departmanlara inmesin (açık seçenekle) | Varsayılan kapalı | Kabul edildi |
| Kullanıcı tek departmana bağlı | Tek departman | Kabul edildi |
| Kullanıcı bazında departman rolünü kapatma yok | Yok | Kabul edildi |
| Bayi rollerinde kapsam dışı ortak kayıt gizli | Gizle | Kabul edildi |
| Kullanıcı için departman zorunlu | Zorunlu (varsayılan kök) | Kabul edildi |
| Departman tablolarının sınıfı `ICompanyShared` | Ortak | Kabul edildi |

## 12. Dilim 7: ağaçta taşıma, derinlik, iletişim alanları ve yönetici (11 Aralık 2026)

- **Derinlik:** ağaç kök dahil en fazla **sekiz seviyedir** (derinlik 0..7; `BusinessUnit.MaxDepth` = 7). Kimlik yolu en çok 8 x 33 + 1 = 265 karakterdir ve 400 karakterlik sütuna sığar (birim testle sabit); şema değişmez.
- **Üst departmanı değiştirme:** `GET /api/business-units/{id}/parent-change-preview?newParentId=` (yazmaz) ve `PUT /api/business-units/{id}/parent` (`{ newParentId, reason }`); ikisi de `core.users.manage` ister. Önizleme taşınan departman sayısını (kendisi + alt ağaç), etkilenen kullanıcıyı (alt ağaçtaki departman üyeleri, devre dışılar dahil), eski ve yeni üst zincirden "alt departmanlara da uygula" ile devralınan rollerin farkını (kazanılan/kaybedilen, ad listesi; sistem rolü yetki vermez), yeni yolu ve uyarıları döner.
- **Kurallar (409, veri değişmez):** kök taşınamaz; departman kendisinin ya da torununun altına taşınamaz; hedef kapalı olamaz; hedefte aynı ad olamaz; hedef derinliği + 1 + alt ağaç yüksekliği 7'yi aşamaz. Hedef mevcut üst departmansa işlem yoktur (200, denetim yok). **Gerekçe zorunludur** (400, en çok 500 karakter). Önizleme aynı kuralları uygular.
- **Kapsam:** "tümü" kapsamı olmayan işlemci yalnızca görünür departmanı taşır ve hedef de görünür olmalıdır; aksi halde 404 (ad sızdırılmaz). Başka tenant'ın departmanı 404.
- **Uygulama:** taşınan departman ve bütün torunlarının `ParentId`/`Path`/`Depth` değerleri izlenen entity'lerle (alt ağaç `Path` önekiyle çekilir; `BusinessUnit.MoveTo` + `Rebase`) tek `SaveChanges`'te güncellenir; ham SQL/`ExecuteUpdate` kullanılmaz, böylece yetki önbelleği (`AccessCacheInvalidator`) kendiliğinden geçersiz olur ve "departman ve altı" kapsamı ile "alt departmanlara da uygula" rolleri yeni yola göre çalışır.
- **Denetim:** taşıma `core.businessunit` için ayrı bir `Updated` kaydıdır: önceki/sonraki üst departman ve yol, `parentChangeReason` ve `movedUnitCount`.
- **İletişim alanları ve yönetici:** `core.BusinessUnits` yeni boş olabilen sütunlar: `Division` (200), `Phone` (50), `Email` (320), `Website` (500), `Address` (500), `ManagerMembershipId`. Ad/kod/tür gibi `PUT /api/business-units/{id}` ile güncellenir (boş değer alanı temizler); e-posta ve web sitesi (`http`/`https`) basitçe doğrulanır (400). Yönetici isteğe bağlıdır ve aynı tenant'ın **etkin** (`MembershipStatus.Active`; destek, devre dışı ve davet bekleyen değil) üyeliği olmalıdır; `TenantId` uygulamada açıkça denetlenir, veritabanında (TenantId, ManagerMembershipId) bileşik yabancı anahtarı (Restrict) aynı sınırı zorlar. Yönetici sonradan devre dışı kalırsa alan kalır (değişmedikçe yeniden doğrulanmaz). Yönetici bir yetki ya da kapsam vermez; yalnızca bilgidir.
- **Geriye uyum:** DTO'lara yalnızca sona isteğe bağlı alanlar eklendi; iletişim alanları ve yönetici yalnızca istek onları taşıyorsa (`ProfileIncluded` açık ya da alanlardan biri dolu) uygulanır, böylece eski istemcinin güncellemesi bu alanları silmez; temizlemek için `ProfileIncluded` açık gönderilir. Migration yalnızca boş olabilen sütun, indeks ve yabancı anahtar ekler.

## Ek: Departman silme

- `DELETE /api/business-units/{id}` (`core.users.manage`): yalnızca **kapalı, boş, kök olmayan** departman silinir (204). 409 (veri değişmez): kök; açık departman (önce kapatılır); alt departmanı olan (kapalı alt departmanlar dahil); üyesi olan (devre dışı üyeler dahil); rol ataması olan; bir modülün "kullanımda" dediği departman. Departman yoksa, başka tenant'ınsa ya da kapsamlı işlemciye görünmüyorsa 404.
- **Modül kancası:** `IBusinessUnitUsage` (`Core.Contracts/Tenancy`): `IsInUseAsync(businessUnitId)`. Departmana kendi tablosundan başvuran modül (ör. İK: çalışan, pozisyon, duyuru/anket hedefi) bu arayüzü uygular ve `IModule` kaydında ekler; `BusinessUnitService.DeleteAsync` hepsini sorar, biri `true` derse silmez. Core modül tablolarını bilmez ve modüller birbirinin tablosuna dokunmaz.
- **Denetim:** silme, önceki durumla `core.businessunit` için `Deleted` kaydı yazar.

## Ek: departmandan gelen roller ve yükseltme koruması (13.12.2026)

Departmana atanmış roller (üst departmanlardan devralınanlar dahil) üyeye departman üyeliğiyle gelir. Bu yüzden üyeliği ya da
devralmayı değiştiren üç yol da rol atamadaki yükseltme korumasından geçer (`IRoleService.EnsureActorMayAssignRolesAsync`;
yönetici olmayan kişi kendisinde olmayan izin, kapsam ya da istisnayı taşıyan rolü veremez ve geri alamaz, 403):

- kullanıcıyı başka departmana taşıma (`PUT /api/users/{id}/business-unit`),
- departmana davet (`POST /api/users/invitations`; platform daveti hariç),
- departmanı ağaçta taşıma (`PUT /api/business-units/{id}/parent`; taşınan dalın devraldığı roller değişir).

Yalnızca iki durum arasında **değişen** roller denetlenir: aynı rolleri taşıyan iki departman arasındaki taşıma engellenmez.
Departman ekibinin rolleri (ADR-0068) aynı denetime dahildir. Önceden bu yollarda denetim yoktu.

## Ek: ekip uçlarında departman kapsamı (25.12.2026)

`core.users.manage` sahibi, departmanla kısıtlı işlemci (görünür departman kümesi sınırlı) ekipler üzerinden kapsamını genişletemez:

- Yönetilebilir ekip: elle kurulan ekipte bütün üyelerin departmanı, departman ekibinde ekibin departmanı görünür kümededir (departmansız üyeli ekip yönetilemez, üyesiz ekip yönetilebilir). Yönetilemeyen ekip liste ve dışa aktarmada yoktur; ayrıntı, üyeler, roller, yeniden adlandırma ve silme 404 döner.
- Kullanıcıya yönetilemeyen ekip eklenemez (olmayan ekiple aynı 400); çıkarma serbesttir, zaten üye olunan ekip korunur ve kullanıcı kartı üyenin bütün ekiplerini gösterir.
- İşlemci kendini hiçbir ekibe ekleyemez (403), çıkabilir.
- Kalan riskler: ekip adı tenant genelinde tekil olduğu için ad çakışması görünmeyen bir ekibin adını belli eder; üyesiz ekip her kısıtlı yönetici tarafından yönetilebilir (kapsamındaki bir kullanıcıyı ekleyerek o ekibe yapılmış kayıt paylaşımlarını ona açabilir; ekip rolleri yükseltme korumasından geçer); birincil ekip seçimi (`/primary`) üyenin zaten üyesi olduğu yönetilemeyen ekipte de yapılabilir (görünürlük eklemez); kullanıcı kartı, kapsamdaki üyenin yönetilemeyen ekiplerinin adını gösterir. `/api/roles` ve `/api/tenant/members` bu ekle süzülmez.

## Ek: yazma kapsamına katkı veren roller (25.12.2026, K5 eki)

K5 birleşimi, rol o türde yazma izni vermese bile her rolün kapsamını güncelleme/silme/atamaya da taşıyordu: "Kendi" kapsamlı yazar rol ile "Ekip" kapsamlı salt okunur rolü olan kullanıcı ekip arkadaşının kaydını güncelleyebiliyordu.

- **Kural:** güncelleme, silme ve atamada `<modül>.x` türünde bir rol birleşime ancak `<modül>` modülünde en az bir **okuma dışı** izni varsa girer. Sistem rolü her zaman girer.
- **Okuma izni:** `.read`, `.view`, `.export`, `.view-private`, `.download` ya da `.own-payslips` ile biten izin. Diğer her izin (yazma, silme, onay, paylaşım vb.) okuma dışıdır.
- **Geri düşüş:** hiçbir etkin rol koşulu sağlamıyorsa bütün roller sayılır (önceki davranış). Doğrudan yazma zaten izin adımında 403 alır; alt kayıt depolarının üst kaydın güncelleme kapsamı denetimi değişmez.
- **Değişmeyenler:** okuma kapsamı, yönetici, rolsüz üyelik, işlem hücreleri (yalnızca katkı veren roller üzerinde uygulanır), okuma kapsamıyla kesişim. Migration yoktur.
- **Neden türün kendi izni değil:** iş akışı kapısı izinleri, alt depoların üst tür denetimi ve kayıt deposu kayıt defterine bağımlılık döngüsü yüzünden depo izin tanımına dayanan kural güvenli değildir.
- **Kalan boşluk (kabul edildi):** kural modül düzeyindedir. Aynı modülde başka bir okuma dışı izni olan rol (ör. "Ekip" kapsamlı `crm.activities.write`) `crm.leads` yazma kapsamını yine genişletir.
- Kural `Modulix.Core.Authorization.WriteScopeRules` içindedir.

## Ek: devralınan rollerin menü ve kullanıcı ekranlarında görünmesi (27.12.2026)

- `GET /api/tenant/access` içindeki `RoleIds` ve `MenuLayout` etkin rollerin tamamından (doğrudan, departman, ekip) kurulur; yönetici
  sayılma yalnızca doğrudan sistem rolüyle olur. Menü birleştirmesi yalnızca düzen satırı olan rolleri saydığından, devralınan bir
  rolün gizleme satırı menüyü daraltabilir (yalnızca arayüz; yetki değişmez).
- Kullanıcı listesi, kartı, erişim görünümü ve CSV devralınan rolleri kaynağıyla gösterir; `UserDto.Roles` yalnızca doğrudan atamadır.
- Departmanla kısıtlı yönetici, görünür kümesi dışındaki departman ve departman ekibi adlarını göremez; maskeleme önbellekten sonra,
  işlemi yapana göre uygulanır. Elle kurulan ekip adı maskelenmez.
