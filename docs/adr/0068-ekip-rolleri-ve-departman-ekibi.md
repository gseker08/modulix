# ADR-0068: Ekip rolleri ve departman ekibi

- **Durum:** Kabul edildi, 13 Aralık 2026 (ilk dilim: ekip rolleri; varsayılan ekip sonraki dilimdedir).
- **Bağlam:** Roller bugün yalnızca kullanıcıya (`MembershipRoles`) ve departmana (`BusinessUnitRoles`) atanır. Çalışma grubu olarak kullanılan ekipler, aynı izni ortak vermek için yetersizdir; departman ise ekip değildir. Ekibe rol atanabilmesi ve her departman için varsayılan bir ekip kurulması istenir.

## Kararlar

- **K1 Veri:** `core.TeamRoles(TeamId, RoleId)` tenant tablosudur (RLS, `UNIQUE(TenantId, TeamId, RoleId)`); ekip silinince kayıtları da silinir.
- **K2 Etkin roller:** doğrudan ∪ departman ∪ ekip; aynı rol tek sayılır. Devralma modu yoktur.
- **K3 Atama düzeyi:** `RoleAssignLevel` bayrak mantığına geçer: User=1, Unit=2, Team=4; geçerli değerler 1..7 (eski değerler değişmez). Üç kopya (Core.Contracts, Shared, `Role`) aynı değerleri taşır.
- **K4 Sistem rolü** ("Yönetici") ekibe atanamaz (409); düzeyi ekibi içermeyen rol atanamaz (409); ekibe atanmış rol Team bitini kaybedemez (409); ekibe atanmış rol silinirken departman atamasındaki gibi hedef role taşınır.
- **K5 Yükseltme koruması:** yönetici olmayan atayan, eklenen ve çıkarılan her rolün izin, kapsam ve istisnalarını taşımalıdır (`EnsureActorMayAssignRolesAsync`). Aynı kural rollü ekibe üye ekleme/çıkarma ve rollü ekibi silmede de uygulanır; yoksa rol atama yasağı üye ekleyerek aşılırdı.
- **K6 Destek erişimi** (`MembershipStatus.Support`) ekip rolünden izin almaz (ADR-0028).
- **K7 Önbellek:** `AccessCacheInvalidator` `Team`, `TeamMember` ve `TeamRole` değişikliğinde erişim önbelleğini düşürür; ekipten çıkarma ya da rol kaldırma hemen etkilidir.
- **K8 Denetim:** rol değişikliği ekibin kaydına (önce/sonra rol adları) aynı transaction'da yazılır. Uçlar `GET/PUT /api/teams/{id}/roles` (`core.users.manage`).

## Varsayılan ekip kararı

- Departman başına otomatik varsayılan ekip (sonraki dilim, `Teams.BusinessUnitId`) **`RecordScope.Team` kapsamına girmez**: "ekibinin kayıtları" yalnızca elle kurulan ekiplerden hesaplanır. Aksi halde bir departman ekibi kendiliğinden kayıt görünürlüğünü sessizce genişletirdi. Varsayılan ekip yalnızca rol dağıtımı içindir ve elle üye/ad/silme değişikliğine kapalıdır.

## Uygulama notu

- Eşleme `IDefaultTeamSync` (Core) / `DefaultTeamSync` (Infrastructure) ile yapılır; yöntemler `SaveChanges` çağırmaz, çağıranın transaction'ına katılır (departman oluşturma/ad/silme/taşıma, davet, `DefaultBusinessUnit`). Destek üyeliği ekibe girmez.
- Geri doldurma migration'da değil, `migrate` komutunun sonunda (`PersistenceSetup.BackfillDefaultTeamsAsync`) tenant başına kendi oturum bağlamı ve işlemiyle çalışır; eksik ekibi ve üyeliği ekler, artık geçersiz satırı siler, ikinci çalıştırmada 0 değişiklik döner.
- Ad çakışması: ekip adı tenant içinde tekil olduğundan departman adı doluysa "<ad> (Departman)", o da doluysa "<ad> (Departman N)" kullanılır; ad, ekip adı sınırına sığacak biçimde kısaltılır.

## Sonuçlar ve riskler

- Migration `AddTeamRoles` yalnızca yeni tablo ekler; geriye uyumludur.
- Etkin rol hesabı bir kaynak daha okur; sorgu önbellekli yolda kalır.
- Rol düzeyi etiketleri 5, 6, 7 birleşimleri için üç sözlükte (`admin.assign-level.*`) tanımlıdır.
- Tenant-export ve tenant-delete `TeamRoles` tablosunu `TenantId` ile kapsar.

## Ek: inceleme sonrası kararlar (13.12.2026)

- **Taşıma ve davet de rol verir.** Bir kullanıcıyı departmana taşımak ya da departmana davet etmek, o departmanın ekibine atanmış
  rolleri vermek (eski departmanınkileri geri almak) demektir. Bu yüzden iki yol da elle ekip üyeliğiyle aynı yükseltme
  korumasından geçer (`IRoleService.EnsureActorMayAssignRolesAsync`; yönetici olmayan kişi kendisinde olmayan izni bu yoldan da
  veremez, 403). Denetim kayıt kararı ve gerekçe denetimlerinden önce yapılır.
- **Yabancı anahtar basamaklı siler.** `core.Teams.BusinessUnitId` yabancı anahtarı `ON DELETE CASCADE`'dir. Servis departmanı
  silerken ekibi kendisi siler; basamak, sütunu bilmeyen önceki sürüm kodu içindir (geçiş sırasında eski sürüm departman silerse
  500 yerine ekip de silinir).
- **Geçiş penceresi.** Önceki sürüm kodu çalışırken açılan departmanın ekibi ve yapılan taşımaların ekip üyeliği eksik kalabilir;
  `migrate` sonundaki geri doldurma idempotenttir ve yeniden çalıştırılarak tamamlar. Yeni kod, taşıma ve rol atama sırasında
  eksik ekibi kendisi oluşturur.
- **Paylaşım ve şablon hedefi olarak departman ekibi.** Rapor paylaşımı ve şablon görünürlüğü ekip üyeliğini okur ve departman
  ekibini de hedef olarak sunar. Bu bilinçli bir seçimdir (hedefi yetkili kullanıcı kendisi seçer); kayıt kapsamı (`Team`)
  bundan etkilenmez. Sonuç: departman değiştiren kullanıcı, departman ekibiyle paylaşılmış rapor ve şablonları da değiştirir.

## Ek: ekip rollerinin kaynağı (27.12.2026)

Ekipten gelen rol kaynağıyla ayrılır: elle kurulan ekipte "Ekip: <ad>", departman ekibinde "Departman ekibi: <departman>". Ekip adı
departman adı olarak sunulmaz. Menü düzeni ekip rollerini de sayar; gösterim ve maskeleme kuralı ADR-0026 ekindedir.
