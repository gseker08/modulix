# ADR-0013: Mükerrer önerisi, mevcut ortak kaydı seçme ve güvenli birleştirme

- **Durum:** Kabul edildi ve uygulandı, 28 Ekim 2026
- **Karar:** Eşleşme önerilir, otomatik birleştirilmez. Vergi numarası tek kesin eşleşmedir; ad, e-posta ve telefon yalnızca olası eşleşmedir. Birleştirme ayrı izinli, önizlemeli, sürüm denetimli ve tek işlemli bir kayıt boru hattı komutudur; kaynak kaldırılır, eski kimlik hedefe izlenir

## Problem

Aynı firma ya da kişi iki kez açılabiliyordu (farklı yazılmış ünvan, farklı modülde açılmış taraf). Vergi numarası çakışması zaten reddediliyordu, ama kullanıcı mevcut kaydı görmeden "zaten kayıtlı" hatası alıyordu; vergi numarasız firmalarda ve kişilerde hiçbir uyarı yoktu. Oluşmuş mükerrerleri temizlemenin yolu da yoktu: biri silinirse fırsat, aktivite, ilişki ve iletişim kayıtları da gidiyor ya da bağlı kayıtlar yüzünden silinemiyordu.

## Karar

### Eşleşme: kesin ve olası ayrı

- **Kesin eşleşme yalnızca vergi numarasıdır** (ADR-0006). Aynı numarayla yeni firma açılırken mevcut ortak taraf kullanılır, yeni taraf açılmaz.
- **Olası eşleşme:** ünvan benzerliği (büyük/küçük harf, aksan, noktalama ve "A.Ş./Ltd./Anonim Şirketi" gibi hukuki ekler yok sayılır), aynı e-posta, aynı telefon; kişide ayrıca aynı ad ve soyad. Olası eşleşme **hiçbir zaman otomatik birleştirilmez ya da bağlanmaz**; yalnızca gösterilir.
- **Paylaşılan değer kanıt değildir** (ADR-0012): `isShared` işaretli santral/ortak e-posta noktaları eşleşme sayılmaz. Farklı kişilerin aynı e-postayı/telefonu paylaşması serbest kalır.
- Öneri uçları (`GET /api/crm/companies|contacts/duplicates`) kayıt boru hattından geçer: çağıran yalnızca kapsamındaki CRM kayıtlarını görür, düzenlenen kaydın kendisi (`excludeId`) önerilmez. Kapsam dışında ya da başka bir modülde (CRM uzantısı olmayan) kayıtlı kesin eşleşme için yalnızca `sharedId` ve asgari kimlik (ünvan) döner; ayrıntılar görünmez.

### Mevcut ortak kaydı seçerek CRM uzantısı açma

Tipli istekler `partyId` (firma) ve `personId` (kişi) taşır (ADR-0006'dan beri depolarda vardı; bu aşamada arayüz ve testle tamamlandı). Yeni CRM kaydı seçilen ortak kayda bağlanır, yeni taraf/kişi açılmaz; mevcut kayda bağlanırken boş gönderilen ortak alanlar kayıttaki değeri silmez. Sunucu seçimi her seferinde yeniden denetler: kayıt yoksa ya da zaten CRM uzantısı varsa 422 (öneride görünmesi izin vermek anlamına gelmez). Kullanıcının yeni firmayı "kullan" demesi için öneri satırında "Bu kaydı kullan" düğmesi vardır; yalnızca CRM kaydı olmayan (başka modülde açılmış) kesin eşleşmelerde görünür.

### Birleştirme

**Kimler:** ayrı izin `crm.companies.merge` / `crm.contacts.merge`; yazma izni yetmez, hazır hiçbir role verilmez (yönetici dışında rolle açıkça atanır). Kaynak ve hedef çağıranın veri kapsamında olmalıdır; birini göremeyen "bulunamadı" (404) alır, kayıtların varlığı belli edilmez. Başka tenant'ın kaydı 404'tür. Görme yetkisi olmayan (hassas) alanı bulunan kayıt türü birleştirilemez (`PermissionDenied`).

**Akış:** `POST …/{targetId}/merge/preview` (yazmaz: alan farkları, etki listesi, engeller) → `POST …/{targetId}/merge`. İstek her iki kaydın sürümünü ister; ekranın gördüğünden farklıysa 409 ve hiçbir şey yazılmaz. Önizleme güncel sürümleri döndürür.

**Atomiklik:** kaynağın bağlı kayıtlarının taşınması, kaynağın (ve ortak kaydının) kaldırılması, birleştirme izi, hedefin sürüm artışı, iki kayıt için audit ve olaylar **tek `SaveChanges`'tadır**. Depo hiçbir şey kaydetmez; boru hattı kaydeder. Engel, sürüm uyuşmazlığı, benzersizlik/yabancı anahtar çakışması ya da yetki hatasında işlem tümüyle geri alınır (kısmi birleştirme yoktur).

**Alan seçimi:** `fieldChoices` alan → `source`/`target`; verilmeyen alan hedeften kalır. Önizleme, hedef boşken kaynağı önerir (`suggested`). Bilinmeyen alan ya da geçersiz değer 422'dir. Özel alanlar: hedefte olmayan anahtar kaynaktan gelir, ikisinde de varsa hedef kalır, açık `custom.anahtar = source` seçimi kaynağı yazar. Kişide notlar kaybolmasın diye hedef notun altına kaynağınki eklenir (kaynak seçilmişse yalnızca kaynağınki). Vergi numarası hedefe geçerken kaynağınki aynı işlemde boşaltılır (benzersizlik).

**Firma birleştirmesinde taşınanlar** (kaynak → hedef):

| Kayıt | Kural |
| --- | --- |
| Firma–kişi ilişkisi | Aynı kişinin iki aktif ilişkisi tek kalır (roller birleşir, karar verici/başlangıç korunur, ilişkiye özel iletişim noktaları ikize geçer); diğerleri taşınır. Firmada tek ana irtibat: hedefinki kalır. Kişilerin birincil firması (ADR-0011) yeniden türetilir |
| Lokasyon | Taşınır. Aynı kod iki firmada da varsa **engel** (birleştirme reddedilir) |
| Adres, iletişim noktası | Taşınır; aynı değer (aynı tür/kanal) tek kalır. Ana kayıt varsayılan olarak hedefinki; eski alan (`phone`, `email`, `city`, `address`) "source" seçilirse kaynağın ana kaydı öne geçer |
| Firma–firma ilişkisi | Taşınır; kendine dönen ve yinelenen aktif ilişki kaldırılır; sonuçta aktif ilişkilerde **döngü** oluşuyorsa engel |
| Fırsat, aktivite | `companyId` hedefe geçer |
| Teklif | Her durumda taşınır; müşteri adı ve hizmet kapsamı anlık görüntüsü, tutar ve satırlar değişmez |
| Müşteri adayı | `companyId` ve `convertedCompanyId` taşınır; serbest metin firma adı değişmez |
| Müşteriye özel fiyat listesi | Taşınır |
| E-posta (BCC) bağı | Taşınır; aynı iletide hedefe aynı bağ varsa kaynak satırı silinir |
| Hızlı kampanya hedefi | Taşınır (hedef adı değişmez); aynı kampanyada hedef zaten varsa kaynak satırı olduğu gibi kalır |
| Birleştirme izi | Kaynağa birleştirilmiş kayıtların izi hedefe çevrilir (A→B→C zinciri) |
| Ortak taraf (Party) | Kaynağınki kaldırılır; tarafa başka modüllerin başvuruları aşağıdaki sözleşmeyle taşınır |

Tüzel kişi ile gerçek kişi firması birleştirilmez (engel). **Kişi birleştirmesinde** ilişkiler, iletişim noktaları (aynı kanal/değer/ilişkide tek kalır), fırsat/aktivite/lokasyon yetkilisi başvuruları hedef kişiye geçer; ortak kişi kaydı kaldırılır. Teklif, müşteri adayı (`contactId`, `convertedContactId`), BCC bağı, hızlı kampanya hedefi ve birleştirme izi firmadaki kurallarla taşınır. Fırsat kişisi: aynı fırsatta iki kişi de varsa tek satır kalır (roller birleşir, notlar alt alta yazılır ve 500 karakterde kesilir, ana irtibat işareti korunur).

**Ana kayıt işaretini çevirmeden içerik takası.** Kaynağın ana adresi/telefonu öne geçecekse iki satırın "ana" işareti çevrilmez, **içerikleri takas edilir** (hedefin ana satırı kaynağın değerini alır, taşınan satır hedefin eski değeriyle ikincil olur). Sebep: tek ana kayıt indeksi filtrelidir ve EF'in güncelleme sırası iki satırın bayrağını çevirirken geçici olarak iki ana satır üretip indeksi ihlal edebilir (gerçekte yaşandı); içerik takası hiçbir sırada iki ana satır oluşturmaz.

### Birleştirme izi ve tekrar koruması

`crm.MergedRecords` (tenant tablosu, RLS'li): `EntityKey`, `SourceId`, `TargetId`, kim, ne zaman. `(TenantId, EntityKey, SourceId)` benzersizdir. Böylece:

- **Eski kimlik hedefe çözülür:** `GET …/merged/{oldId}`; arayüz firma/kişi sayfası eski kimlikle açılırsa hedefe yönlendirir. Hedefi göremeyen çağıran 404 alır (eski kimliğin varlığı da belli edilmez).
- **Tekrarlanan istek** sessizce başarılı olmaz: kaynak yoksa ve iz varsa 409 "zaten birleştirilmiş (hedef …)".
- **Eşzamanlı** iki birleştirme (aynı kaynak, iki hedef) sürüm denetimi ve izin benzersiz indeksiyle yarışır; yalnızca biri geçer, ötekisi 404/409/422 alır (test).

### Audit ve olay

Hedef için `AuditAction.Merged` (değişen alanlar + `mergedFrom`) ve olay `RecordUpdated`; kaynak için `AuditAction.Merged` (son hali + `mergedInto`) ve **yeni olay türü `RecordMerged`** (sürüm 1). Kaynak kaydı silinmiş gibi görünmez: olayı eski kimliğe başvuran modüller `mergedInto` ile kendi başvurularını yenileyebilir.

### Başka modüllerin başvuruları: genişletilmiş başvuru sözleşmesi

`SharedRecordReference` (ADR-0006) başvuruyu yalnızca saymak (silme koruması) içindi. Birleştirme için başvuran kayıt deposu `IReferenceMover` uygular:

- `PlanRepointAsync(field, fromId, toId)` yazmadan taşınacak sayıyı ve engelleri (`ReferenceMovePlan`) verir. Sayım ve engel yalnızca taşıyıcıdan gelir; çağıranın izni, veri kapsamı ve şirket süzgeci uygulanmaz (tenant süzgeci ve RLS geçerlidir), tenant'ın bütün şirketlerindeki kayıtlar taşınır. Modül kapalı ya da salt okunur olsa da taşınır. Engel metni yalnızca kayıt türünü, sayıyı ve yapılacak işi söyler.
- `RepointAsync(field, fromId, toId)` başvuruyu hedefe çevirir (kaydetmez; birleştirmeyle aynı işlemde). Yalnızca kimlik değişir ve kaydın sürümü artar (kilitli ya da kapalı kayıt dahil); kopyalanmış bilgiler (sipariş müşteri adı ve adresleri, destek talebi müşteri adı, sözleşme anlık görüntüsü) eski haliyle kalır. Taşınan kayıtlar tek tek audit ve olay yazmaz; etki sayıları yanıttadır.

Taşıyıcı olmayan depoda başvuru varsa birleştirme **engellenir** ("N sevkiyat bu kayda başvuruyor ve taşınamıyor"); eski kayda bakar kalan başvuru oluşmaz. `SharedRecordReference.BlocksDelete = false` bildirimi ortak kaydın silinmesini engellemez, yalnızca birleştirmede taşınır (pazarlama gönderim/yanıt izi). Birleştiren modülün kendi başvuruları (`crm.*`) deposunca taşınır; yalnızca diğerleri bu mekanizmaya girer. Çekirdek bunu `ISharedReferenceMerger` ile yapar, kayıt türlerini ve tablolarını bilmez.

| Taşıyan | Alanlar |
| --- | --- |
| Çekirdek | `core.person.partyId` |
| Destek | talep `partyId`/`personId`; SLA politikası ve yönlendirme kuralı `partyId` |
| Sipariş | sipariş `partyId`/`personId` |
| Sözleşme | sözleşme ve sözleşme tarafı `partyId`/`personId` |
| Filo | araç `carrierPartyId`, bakım `supplierPartyId` |
| Pazarlama | kampanya yanıtı ve teslimat satırı `personId` (`BlocksDelete = false`) |
| Muhasebe | cari `partyId` (fatura, tahsilat, yevmiye ve kopyalanmış cari bilgileri değişmez) |
| İK | çalışan kartı `personId` |
| Lojistik | sürücü `personId`/`carrierPartyId`; taşıyıcı anlaşması, güzergâh; taşıma talebi ve sevkiyatın müşteri, gönderen, alıcı alanları; sefer taşıyıcısı; sefer masrafı tedarikçisi |
| Depo | vekâlet ve gümrük beyannamesi ithalatçı/müşavir; parti malik/faturalanan taraf (stok hareketi değişmez) |

Bütün modüller taşır; tamlık testi her modül bildiriminin taşıyıcısı olduğunu denetler.

### Notlar ve dosyalar

Kaynağın notları (`core.RecordNotes`) ve dosyaları (`StoredFile`) hedefe taşınır: hem uzantı kimliğine (`crm.company`, `crm.contact`) hem ortak kayda (`core.party`, `core.person`) bağlı olanlar. Çekirdek bunu `IRecordAttachmentMover` ile aynı işlemde yapar; önizleme ve yanıt "Not taşınır" / "Dosya taşınır" sayılarını verir. Yalnızca bağlı kayıt kimliği değişir: notun yazarı, tarihi ve sürümü, dosyanın depo anahtarı ve içeriği aynı kalır. Not ekleri nota bağlı olduğundan notla gelir. Modüle ait (`ModuleOwned`) dosyalar da taşınır, ama sayıya girmez. İki tarafta aynı içerikli dosya varsa ikisi de kalır. Satır başına denetim kaydı yazılmaz.

### Çakışma engelleri

Benzersizlik ya da iş kuralını bozacak taşıma yapılmaz; engeller birlikte listelenir, engel varsa hiçbir şey yazılmaz.

| Kayıt | Engel koşulu |
| --- | --- |
| Cari | İki kayıtta da aynı şirket ve para biriminde cari var (durumdan bağımsız) |
| Çalışan kartı, sürücü kartı | İki kişinin de kartı var |
| Güzergâh | İki tarafta etkin ve aynı rol, çıkış, varış, ülke ve taşıma türü |
| Taşıyıcı anlaşması | Aynı dolu anlaşma numarası ya da kesişen etkin dönem |
| Vekâlet, gümrük beyannamesi | Birleşince ithalatçı ile müşavir aynı taraf olur |

### Çekirdek mi CRM mi

Birleştirme **sözleşmesi** çekirdekte (`IMergeableRecordStore`, `MergeRequest`, `RecordOperation.Merge`, boru hattı adımları): izin/kapsam/sürüm/audit/olay her modül için aynı olmalı ve bir modül başkasının tablosuna dokunmamalı. Taşınacak kayıtların **kuralları ve iz tablosu CRM'de** (firma/kişi uzantısı, lokasyon, adres, ilişki CRM kavramlarıdır; ADR-0012). Başka modüller CRM projesine bağlanmaz.

## Migration ve geri alma

`MergedRecords` migration'ı tek yeni tablo ve RLS politikasını ekler; mevcut veriye dokunmaz. Geri alma tabloyu kaldırır (izler kaybolur, birleştirmenin kendisi geri alınmaz).

## Sonuçlar

- Mükerrer kayıt oluşmadan önce görünür; oluşmuş olanlar kayıp olmadan birleştirilir.
- Birleştirme **geri alınamaz**: kaynak kaydın son hali audit'te kalır, ama kayıt yeniden oluşturulmaz. Arayüz bunu açıkça onaylatır.
- Taşınan alt kayıtlar (fırsat, aktivite, adres, ilişki...) tek tek audit satırı yazmaz; etki sayıları API yanıtındadır, hedefin audit satırında `mergedFrom` ve alan farkları vardır.

## Bilinen sınırlar / kalan iş

- Mükerrer önerisi yalnızca CRM kayıtlarını ve (vergi numarası için) ortak taraf kaydını arar; kişi için ortak kişi (CRM'siz) araması yoktur, o yüzden arayüzde kişi için "Bu kaydı kullan" yoktur (API'de `personId` ile mümkün).
- Ünvan benzerliği basit bir ön-ek/eşitlik kuralıdır (bulanık/yazım hatası eşleşmesi yok); olası eşleşmeler kaçabilir, yanlış pozitifler kullanıcı kararına bırakılır. Arama, ünvandaki en uzun sözcükle yapılır.
- İletişim tercihindeki "son bilinen" taraf/kişi kimliği (`CommunicationEntities`) birleştirmede eski kimlikte kalır; izin kararı adres üzerinden verildiği için davranış değişmez.
- Aynı sözleşmede kaynak ve hedef ayrı taraf satırlarıysa birleştirme sonrası aynı taraf iki satırda görünür (benzersiz dizin yok, tekilleştirilmez).
- Engel ve etki metinleri, ilgili modülde yetkisi olmayan birleştiriciye kayıt türünü ve sayısını söyler (ör. iki kişinin de çalışan kartı var); ad, tutar ve kayıt içeriği verilmez. Bilinçli kabul: engelin anlaşılması için gereklidir, birleştirme izni hazır hiçbir role verilmez.
- Başvuru taşımada hedefin eksik ilişki rolü (taşıyıcı, ithalatçı...) eklenmez; taşınan kayıt sonraki düzenlemede rol denetimine takılabilir.
- Önizleme/plan ile kayıt arasında kaynağa açılan yeni başvuru taşınmaz; yabancı anahtar varsa birleştirme 409 ile reddedilir, yoksa (ör. pazarlama teslimatı) eski kimlikte kalır.
- Taşınan kayıt başına audit satırı ve olay yoktur.
- Not ve dosya taşımada hedefte kayıt başına dosya sınırı (20) aşılabilir; sınır yalnızca yeni yüklemede denetlenir.
- Bu özellikten önce yapılmış birleştirmelerde eski kimlikte kalan yetim not ve dosyalar geri gelmez.
- Teklif paylaşım belgesindeki vergi numarası ve şehir ile kabul anlık görüntüsündeki adres canlı okunur; birleştirme sonrası hedef firmanın bilgisi görünebilir.
- İki firmanın da müşteriye özel fiyat listesi varsa hedefte iki liste oluşur.
- Lokasyon kodu çakışması ve döngü kullanıcıya engel olarak gösterilir ama arayüzde çözüm aracı yoktur (kullanıcı kodu yeniden adlandırır / ilişkiyi kaldırır, sonra tekrar dener).
- Birleştirmenin geri alınması ve toplu (arka plan) birleştirme yoktur.
- Arayüz (öneri paneli, birleştirme sihirbazı) derlenir ve API'si entegrasyon testlerinden geçer; tarayıcıda elle denenmedi.


## Ek: yapılandırılabilir kurallar (14.12.2026)

Sabit ad/e-posta/telefon eşleşmesi, firmanın tanımlayabildiği mükerrer kurallarıyla genişletildi (`crm.DuplicateRules` + `crm.DuplicateRuleConditions`, RLS'li). Kural bir kayıt türüne bağlıdır; 1-3 koşul VE, kurallar VEYA ile birleşir, sonuç en çok 10 kayıttır. Eşleşme biçimleri: tam, ilk N, son N (N 1-50), benzer (yalnız firma unvanı ve kişi ad/soyadı). Kural Taslak/Yayında olur; yayınlı kural salt okunurdur ve tür başına en çok 5 yayınlı kural bulunur (sayım ve yazma tenant kilidi altında aynı işlemde). Türde yayınlı kural yoksa bu kararın sabit davranışı aynen sürer; varsa o tür için ad/e-posta/telefon bloğu yerine kurallar çalışır, vergi numarası kesin eşleşmesi değişmez. Denetim yine uyarıdır, kaydı engellemez; aramalar kayıt boru hattından (kapsam, alan yetkisi) geçer. Ayarlar `crm.duplicate-detection.on-save` ve `on-lead-convert`.

Aday havuzu: kuralın ana (süzgeç) koşuluyla boru hattından en çok 20 kayıt çekilir, diğer koşullar bu havuzda bellekte değerlendirilir; ana koşula uyan 20'den fazla kayıt varsa havuzun dışında kalanlar önerilmez (yanlış negatif kabul edilen bir sınırdır). Firma/kişide e-posta ve telefon iletişim noktasında aranır: yalnız tam eşleşme, kural başına en çok bir tane ve varsa ana koşul odur. Durum yalnız yayınlama/yayından kaldırma uçlarından değişir; kural adı (tenant, tür, ad) bazında benzersizdir.

## Ek: Toplu tarama (dilim 2, 19.12.2026)

Kayıt kaydedilirken değil, tenant'ın mevcut kayıtları üzerinde yayınlı kurallarla toplu mükerrer taraması yapılır. Karar: tarama **kullanıcının isteği içinde senkron** çalışır, `IModuleJob` ile arka planda çalışmaz. Neden: zamanlanmış iş sistem kimliğiyle çalışır (`ModuleJobRunner` kullanıcı/üyelik taşımaz); kayıt kapsamı ve alan yetkisi ise yalnızca çağıranın oturumuyla kayıt boru hattından doğru uygulanır. Kuyruklu sürüm için kullanıcı yetkisinin işe devri gerekir; bu ayrı bir karardır. Tek istekteki iş sınırlıdır: en çok 20.000 kayıt okunur (1000'lik sayfalar), 60 sn; aşılırsa tarama "Tamamlandı (kısmi)" olur.

Tablolar (`crm`, RLS'li, kayıt boru hattına girmeyen salt sistem tabloları): `DuplicateScans` (tür, durum Running/Completed/Partial/Failed, başlatan üyelik, sayılar, kural özeti, kısmi nedeni), `DuplicateScanGroups` (tarama FK cascade, sıra, güç Exact/Possible, kural adları, en çok 20 üye kimliği; adlar okurken çağıranın kapsamıyla çözülür), `DuplicateDismissals` ("mükerrer değil" sıralı çift, `UNIQUE(TenantId, EntityType, LowId, HighId)`). `StartedByMembershipId` modül Core'un üyelik türüne başvuramadığı için yabancı anahtarsız değerdir (silinen üyelikte sarkan kimlik zararsızdır); sahiplik serviste denetlenir.

Sınırlar: saklama 30 gün (günlük `crm.duplicate-scan-cleanup` işi daha eski taramaları, grupları cascade, siler; "mükerrer değil" işaretleri kalıcıdır), tür başına son 10 tarama (yeni tarama açılırken fazlası silinir), taramada 500 grup, grupta 20 üye, `Running` kaydı 10 dakikadan uzunsa Failed (zaman aşımı) sayılır; tür başına tek eşzamanlı tarama (çakışma 409). Yeni izinler `crm.duplicate-scans.run` ve `crm.duplicate-scans.read`; `core.settings.manage` sahibi rollere migration ile verilir. Tarama motoru, uçlar ve ekran sonraki dilimlerdedir (A2, B).
