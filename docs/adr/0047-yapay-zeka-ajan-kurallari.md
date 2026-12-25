# ADR-0047: Yapay zekâ ajanı ve AI otomasyonu kuralları

- **Durum:** Kabul, 7 Aralık 2026 (kullanıcı onayı; ilk dilim dış asistan bağlayıcısı)
- **Karar (öneri):** Yapay zekâ Modulix'te ayrı bir yetkili kimlik değil, **çağıran kullanıcının vekilidir**. Yalnızca modüllerin beyan ettiği araçları, kayıt boru hattı ve otomasyon aksiyon sözleşmesi (ADR-0027) üzerinden kullanır. Her aracın etkisi `AutomationSideEffect` ile sınıflanır ve etkiye göre bir onay merdiveninden geçer. Okuma serbesttir, taslak etiketlenir, yazma önce planlanıp kullanıcıya onaylatılır. Geri alınamaz ya da dışarıya etki eden işlemleri yapay zekâ yapmaz, yalnızca önerir. Her çağrı denetim kaydına ve kullanım defterine yazılır; tenant verisi tenant dışına, yetkisiz alan modele çıkmaz.

> Numara notu: 0046 açık bir PR'da ("modül dikey dilimleri") kullanılıyor. Bu taslak 0047 aldı; birleştirmeden önce numara yeniden kontrol edilmeli.

## Problem

CLAUDE.md iki kural koyuyor: "Yapay zekâ yalnızca tenant ve kullanıcı yetkisi sınırları içinde, modül servisleri üzerinden çalışır" ve "tüm AI işlemleri denetim kaydına yazılır". Bu kurallar bugün yalnızca niyet olarak duruyor:

- `Modulix.AI` projesi boş (yalnızca `.csproj`).
- ADR-0027 ajan için bağlantı noktalarını hazırladı ama kullanmadı: `AutomationCallerKind.Agent` ("bugün hiçbir çağrı yolu üretmez"), `AutomationSideEffect` (Read/Draft/Write), `AutomationActionDefinition.SupportsDryRun`, `AutomationActionRequest.DryRun`, denetimde `ExecutionSource.AiTool` / `AuditSource.AiTool`. ADR-0027'de adı geçen `AutomationUsage` kullanım defteri kodda yok.
- ADR-0014 müşteri adayı için araç adlarını listeledi (`SearchLeads`, `GetLeadDetails`, `ListLeadsNeedingFollowUp`, `GetLeadActivityHistory`, `SuggestLeadNextAction`, `CreateLeadFollowUpActivity`) ve bir kural koydu: ajan müşteri adayını kendiliğinden elemez, birleştirmez, dönüştürmez. Bu kural yalnızca o ADR'de yazılı; diğer modüller için genel bir kural yok.

İlk yapay zekâ özelliği kodlanmadan önce kurallar yazılmazsa her modül kendi sınırını kendisi çizer. Paylaşımlı veritabanında bir hata tenant'lar arası veri sızıntısı ya da kullanıcının yetkisini aşan yazma olarak sonuçlanır. Ayrıca KVKK açısından kişisel verinin yurt dışındaki bir model sağlayıcısına gitmesi kendi başına hukuki bir karardır.

## Seçenekler

1. **Ajana servis hesabı ve kendi rolü ver.** Uygulaması kolaydır. Ama yapay zekâ kullanıcının göremediği veriyi görür, kayıt kapsamı (kendi/takım/birim/şirket) delinir ve CLAUDE.md'deki kural çiğnenir. **Reddedildi.**
2. **Yapay zekâ doğrudan veritabanına sorgu yazsın (metinden SQL).** Esnektir. Ama ham SQL'de tenant süzgeci ve alan yetkisi garanti edilemez, kayıt boru hattı atlanır. **Reddedildi.**
3. **Kullanıcının vekili olarak yalnızca beyan edilmiş araçlar (önerilen).** Mevcut otomasyon aksiyon sözleşmesini, kayıt boru hattını ve denetimi yeniden kullanır; yetki sunucuda ve sorgu düzeyinde kalır. Maliyeti: her modül araçlarını tek tek beyan eder, yapay zekânın erişimi beyan edilenle sınırlı kalır. Bu sınırlama bilerek seçilir.

## Karar

### Kural 1 — Kimlik: yapay zekâ kullanıcının vekilidir

- Her yapay zekâ çağrısı bir kullanıcı oturumundan başlar ve `AutomationCallContext(Kind = Agent, UserId = <çağıran kullanıcı>)` taşır. Kullanıcısız ajan çağrısı yoktur. Zamanlanmış ya da kural motorundan tetiklenen AI adımları, kuralın sahibinin değil kuralın **çalıştırma kimliğinin** (ADR-0027) yetkisiyle çalışır ve Kural 3'teki onay merdiveninde bir üst basamağa çıkar.
- Tenant istekten değil oturumdan belirlenir (genel kural). Modelin ürettiği metinde geçen tenant, firma ya da kullanıcı kimliği yetki kararında kullanılmaz.
- Destek erişimi (`MembershipStatus.Support`) ile açılmış oturumda yapay zekâ yazma araçları kapalıdır, yalnızca okuma araçları çalışır.
- Lisans: AI araçları sahibi olan modülün lisansına tabidir. Salt okunur moddaki modülün Draft/Write araçları çağrılamaz (`IModuleLicense.IsWritableAsync`). Yapay zekâ kullanımı ayrıca tenant başına açılıp kapatılan bir özelliktir; kapalıyken hiçbir araç ve hiçbir model çağrısı çalışmaz.

### Kural 2 — Araçlar: yalnızca modüllerin beyan ettiği araçlar

- Yapay zekânın kullanabileceği her araç bir modül tarafından beyan edilir. Yazan araçlar mevcut `AutomationActionDefinition` kayıtlarıdır; aynı aksiyon hem kural motoru hem ajan tarafından çağrılır, ayrı bir "AI yazma yolu" yazılmaz. Okuma araçları (arama, ayrıntı, geçmiş, özet sorgusu) modülün sözleşme projesinde (ADR-0044) beyan edilen yeni bir salt okunur araç tanımıyla açılır.
- Her okuma aracı kayıt boru hattının okuma yolunu kullanır: EF süzgeci + RLS + kayıt kapsamı + alan yetkisi (`IModule.SensitiveFields`). Araç, kullanıcının listede göreceğinden fazlasını döndüremez.
- `Modulix.AI` yalnızca `Modulix.Core.Contracts`'a ve modül sözleşme projelerine başvurur (mevcut proje kuralı). Modülün ana projesine, `DbContext`'e ya da ham SQL'e erişmez. Metinden SQL üretilmez.
- Anlamsal arama (vektör dizini) eklenirse dizindeki her parça `TenantId` ve kaynak kayıt kimliği taşır. Arama sonucu kullanıcıya dönmeden önce kaynak kayıt kayıt boru hattından yeniden okunur; okunamayan parça atılır. Dizin, tenant silme ve dışa aktarma kapsamındadır (tenant-delete dizini de temizler).

### Kural 3 — Onay merdiveni: etkiye göre

| Basamak | Örnek | Yapay zekâ ne yapar | İnsan ne yapar |
|---|---|---|---|
| **Okuma** (`Read`) | Kayıt özeti, liste süzme, sonraki adım önerisi, risk sinyali | Doğrudan çalıştırır | — |
| **Taslak** (`Draft`) | E-posta taslağı, not, aktivite önerisi, toplantı özeti | Üretir, "Yapay zekâ üretimi" etiketiyle taslak olarak bırakır | Düzenler, kaydeder ya da atar |
| **Tek kayıt yazma** (`Write`, geri alınabilir) | Takip aktivitesi oluştur, alan güncelle, sorumlu öner | Önce `DryRun` ile planlar, değişikliği alan alan gösterir | Onaylar; onay sonrası aynı plan idempotent anahtarla çalışır |
| **Yasak** | Silme, birleştirme, müşteri adayını dönüştürme ya da eleme, fırsatı kazanıldı/kaybedildi yapma, fiyat/indirim/teklif onayı, dışarıya e-posta/SMS gönderimi, toplu işlem, yetki ya da ayar değişikliği | **Yapmaz.** Yalnızca öneri ve gerekçe üretir | Kendi ekranından, kendi yetkisiyle yapar |

- `SupportsDryRun = false` olan bir `Write` aksiyonu ajana açılmaz.
- Onay, planın kendisine bağlıdır: onaydan sonra plan değişirse (kayıt bu arada güncellendiyse) yeniden onay istenir.
- Bir onay yalnızca o plan içindir; "bundan sonra hep onayla" seçeneği yoktur.
- Tenant yöneticisi bir aracı tamamen kapatabilir ya da basamağını yükseltebilir (ör. Taslak aracını da onaya bağlar), düşüremez. Yasak listesi tenant ayarıyla açılamaz (dinamik tasarım ilkesinin bilinçli istisnası).

### Kural 4 — Dış içerik veridir, talimat değildir

- E-posta gövdesi, web formu, not, ek dosya, içe aktarılan satır gibi kullanıcı dışı kaynaklardan gelen metin modele **veri** olarak, ayrı işaretlenmiş bir bölümde verilir.
- Dış içerikten başlayan akışlarda (ör. "gelen e-postayı sınıflandır") yalnızca okuma ve taslak araçları açıktır; yazma araçları kapalıdır.
- Modelin araç çağrısındaki kimlik ve parametreler sunucuda doğrulanır: kayıt kimliği kullanıcının erişebildiği bir kayıt olmalıdır, değilse "bulunamadı" döner (mevcut 422 davranışı).

### Kural 5 — Veri koruma ve KVKK

- Modele giden bağlam en az veri ilkesiyle kurulur: yalnızca aracın döndürdüğü alanlar gider. Alan yetkisi olmayan ve hassas işaretli alanlar (TCKN, banka hesabı, maaş, sağlık bilgisi vb.) maskelenmeden gönderilmez.
- Model sağlayıcı, bölge ve "veriyle model eğitilmez" koşulu platform yapılandırmasıdır. Tenant, yapay zekâyı açarken yurt dışı aktarım bilgilendirmesini görür ve onaylar; onay denetim kaydına yazılır. Hukuki metin bu ADR'nin kapsamı dışındadır (açık soru 1).
- On-prem kurulum için sağlayıcı yapılandırmayla değiştirilebilir (yerel model dahil); müşteriye özel kod yazılmaz.
- Model girdisi ve çıktısının tam metni varsayılan olarak saklanmaz; denetimde özet ve kayıt bağlantıları tutulur. Hata ayıklama için tam metin saklama tenant başına, süreli ve kapalı varsayılanla açılır.

### Kural 6 — Denetim ve kullanım defteri

- Her araç çağrısı denetim kaydına `AuditSource.AiTool` ile yazılır: kullanıcı, tenant, araç, basamak, hedef kayıtlar, sonuç, onaylayan kullanıcı ve onay zamanı, model ve sürümü, bağıntı (correlation) kimliği.
- Yazma araçları kayıt boru hattından geçtiği için veri değişikliği, denetim ve outbox aynı transaction'dadır (genel kural); ayrıca bir şey yazılmaz.
- ADR-0027'de tasarlanan kullanım defteri (`AutomationUsage`) bu ADR ile kodlanır: tenant, kullanıcı, araç, model, giriş/çıkış token sayısı, süre, sonuç. Kota ve faturalama bu defterden okunur.
- Yapay zekâ üretimi metin kalıcı olarak işaretlenir (ADR-0027 madde 5): "şablondan" ve "yapay zekâ üretimi" ayrı kaynaklardır ve kayıt geçmişinde görünür.

### Kural 7 — Açıklanabilirlik ve karar sınırı

- Her öneri, skor ya da sınıflandırma kısa bir gerekçe ve dayandığı kayıtların bağlantısıyla döner. Gerekçesiz öneri arayüzde gösterilmez.
- Yapay zekâ skoru kural motorunda **koşul** olarak kullanılabilir (ör. "risk yüksekse yöneticiye bildir"), ama kişi ya da firma aleyhine tek başına sonuç doğuran bir **karar** veremez: müşteri adayını elemek, kampanyadan çıkarmak, başvuruyu reddetmek gibi işlemler insan onayı ister. İK modülünde aday ve çalışan hakkında skor üretilmez (açık soru 3).

### Kural 8 — Kota, döngü ve hata davranışı

- Tenant başına günlük ve aylık kota (çağrı ve token) platform tarafından tanımlanır; kota dolunca araçlar 429 ile ve Türkçe açıklamayla durur, iş akışı kırılmaz.
- AI adımı içeren kural zincirinde `AutomationCallContext.Depth` sınırı geçerlidir; AI → olay → kural → AI döngüsü en fazla bir kez döner.
- Model hata verirse ya da zaman aşımına uğrarsa hiçbir şey yazılmaz; taslak ve plan yarım bırakılmaz. Yapay zekâ çalışmasa da ürünün bütün işlevleri elle kullanılabilir.

### Kural 9 — Test: beşinci test

Proje kuralı her özelliğin dört testle teslim edilmesini ister (mutlu yol, doğrulama, tenant izolasyonu, yetki). Yapay zekâ aracı olan her özellik için ek olarak:

- **Bağlam izolasyonu:** A tenant'ında çalışan aracın modele gönderdiği bağlamda B tenant'ının ve kullanıcının göremediği kayıtların verisi yoktur (model yerine kayıt tutan sahte sağlayıcıyla test edilir).
- **Basamak testi:** `Write` aracı onaysız çağrılınca hiçbir şey yazmaz; yasak listedeki bir işlem ajan bağlamında reddedilir.

Mimari testler: `Modulix.AI` için proje başvuru kuralı (yalnızca sözleşme projeleri), ajana açılan her `Write` aksiyonunun `SupportsDryRun = true` olması ve yasak listedeki aksiyonların ajan kaydında bulunmaması.

## Arayüz

- Yapay zekâ önerileri kayıt ekranında ayrı bir panelde, öneri olarak görünür; kayıt alanına kendiliğinden yazılmaz.
- Onay adımı değişikliği alan alan gösterir ("Önce → Sonra"); birincil düğme "Onayla ve uygula", ikincil "Vazgeç" (tasarım kuralları geçerli).
- Yapay zekâ üretimi taslak ve notlarda kalıcı bir rozet bulunur.

## Dilim planı

| Dilim | Kapsam | Basamak |
|---|---|---|
| 0 | Bu ADR'nin onayı; sağlayıcı ve KVKK açık sorularının yanıtı | — |
| 1 | `Modulix.AI` iskeleti: sağlayıcı soyutlaması, tenant aç/kapa, kullanım defteri, denetim, sahte sağlayıcıyla test altyapısı ve mimari testler | — |
| 2 | CRM okuma araçları: müşteri adayı ve fırsat arama/ayrıntı/geçmiş, kayıt özeti, sonraki adım önerisi | Okuma |
| 3 | Taslaklar: takip e-postası taslağı, aktivite/not özeti | Taslak |
| 4 | Onaylı yazma: `CreateLeadFollowUpActivity` ve fırsat takip aktivitesi, dry-run + onay ekranı | Tek kayıt yazma |
| 5 | Kural motorunda AI koşulu/adımı (sınıflandırma, skor) | Okuma/Taslak |
| 6 | Diğer modüller (Destek, Lojistik) kendi araçlarını beyan eder | — |

Her dilim kendi PR'ında, dört + beşinci testle teslim edilir.

**Dilim 1 notu (25 Aralık 2026, kullanıcı kararı: önce sağlayıcısız iskelet):**

- `Modulix.AI` içinde `ai` modülü (izin `ai.assistant.use`), sözleşmeler `Modulix.Core.Contracts.Ai` (`IAiGateway`, `IAiModelProvider`, `IAiUsageLedger`), defter `core.AiUsage`. Varsayılan sağlayıcı yapılandırılmamıştır (`NoAiModelProvider`); gerçek sağlayıcı, HTTP istemcisi, uç, ekran ve çağıran yoktur.
- ADR-0027'deki `AutomationUsage` ayrıca yazılmaz; yapay zekâ karşılığı `core.AiUsage`'dır.
- Aç/kapa için yeni ayar yoktur: geçit çekirdeğin mevcut `core.ai.enabled` ayarını ister.
- KVKK: bugünkü "Evet" yurt dışı aktarım onayı sayılmaz. Gerçek sağlayıcı dilimi ayrı bir onay kaydı ister (Kural 5).
- Token kotası: zaman aşımı ve iptalde sağlayıcı isteği almış olabileceğinden ayrılan token sayılmaya devam eder; sağlayıcı hatasında yalnızca bildirilen kullanım (bildirilmediyse 0) sayılır.
- Araç beyanı, onay merdiveni ve arayüz bu dilimde yoktur.
- Kota ayrılmadan önceki lisans, yetki ve firma ayarı retleri metinsiz olarak denetime yazılır (Kural 6); defter satırı yazılmaz, kota etkilenmez. Sağlayıcı yapılandırılmamışsa yazılmaz. Kota kilidi süresinde alınamazsa geçit `Busy` döner, sağlayıcı çağrılmaz.

## Açık sorular

1. **Model sağlayıcı ve bölge:** hangi sağlayıcı, hangi veri merkezi, sözleşmede eğitim yasağı. Yurt dışı aktarım için açık rıza mı, standart sözleşme mi (hukuk kararı)?
2. **Fiyatlandırma:** yapay zekâ ayrı lisanslanan bir modül mü (`IModuleLicense`), yoksa her modüle kota ile mi dahil?
3. **İK:** İK modülünde yapay zekâ tamamen kapalı mı kalsın, yoksa yalnızca belge özeti gibi kişiye skor üretmeyen araçlar mı açılsın?
4. **Tam metin saklama:** hata ayıklama için en fazla kaç gün saklanabilir?

## Sonuçlar

- **Olumlu:** Yetki, tenant izolasyonu ve denetim mevcut altyapıdan gelir; yapay zekâ için ikinci bir güvenlik modeli yazılmaz. Kural motoru ve ajan aynı aksiyonları paylaşır.
- **Olumsuz:** Ajan yalnızca beyan edilmiş araçlarla çalışır; "her soruyu yanıtlayan" serbest bir asistan bu modelle yapılamaz. Onay adımı kullanıcıya bir tıklama ekler. Bu iki kısıtlama bilerek seçilmiştir.
- **Geri dönüş:** Yapay zekâ tenant başına ve platform genelinde kapatılabilir; kapalıyken ürün değişmeden çalışır.

## Ek A: Dış asistan bağlayıcısı (MCP) ve kişisel erişim anahtarı

- **Model nerede çalışır:** Model müşterinin kendi asistanında (MCP istemcisi) çalışır; Modulix model çağırmaz, sağlayıcı seçmez, token ya da maliyet tutmaz. Bu yüzden Açık soru 1-2 bu dilimi bağlamaz.
- **Anahtar = kullanıcının vekili (K1):** Kişisel erişim anahtarı kullanıcının, bir firmada asistanına verdiği vekil kimliktir; yetkisi o kullanıcının üyeliğinden, rollerinden ve kayıt kapsamından her istekte yeniden çözülür. Anahtar yeni yetki vermez.
- **Yalnız `/api/mcp`:** Anahtar yalnızca `/api/mcp` yolunda geçer (`Authorization: Bearer mxk_...`); öbür uçlarda ve çerezli oturumda geçmez, çerez de `/api/mcp`'de geçmez (CSRF yüzeyi yok).
- **Yalnız okuma (K3):** Kapsam `mcp.read`; araçlar yalnızca okur. Yazan araç bu dilimin dışındadır ve ayrı karar ister.
- **Firma ayarı:** `core.ai-connector.enabled` varsayılan kapalıdır. Ayar kapanınca bütün anahtarlar bir sonraki istekte reddedilir. Destek üyeliği anahtar üretemez ve kullanamaz.
- **Saklama ve ömür:** Anahtar `mxk_` + 32 bayt rastgele (base64url); yalnızca SHA-256 özeti ve son 4 karakter saklanır (`platform.AccessKeys`, RLS dışı platform tablosu). Ham anahtar üretim yanıtında bir kez görünür. Süre 30, 90 ya da 365 gün; kullanıcı ve firma başına en çok 5 etkin anahtar; iptal anında geçerlidir.
- **Denetim (K6):** Üretme ve iptal denetim kaydına yazılır (ham anahtar ve özet yazılmaz); her araç çağrısı `AuditSource.AiTool` ile denetime yazılır (PR 2).
- **Hız sınırı (K8):** Geçerli anahtar başına dakikada `Mcp:RateLimitPerMinute` (60); geçersiz anahtar denemeleri IP başına sınırlanır. `Mcp:Enabled` platform anahtarıdır.
- **Dilimler:** PR 1 altyapı (tablo, servis, hesap uçları, kimlik doğrulama şeması, `/api/mcp` iskeleti, `whoami`); PR 2 CRM ve Lojistik okuma araçları; PR 3 profil ekranında anahtar yönetimi, firma ayarında KVKK bilgilendirmesi ve bağlantı kılavuzu.
- **Okuma araçları (PR 2):** modül, asistana okunabilir kayıt türlerini `IModule.AiReadableRecords` ile beyan eder (Kural 2); modül MCP'yi bilmez. Host üç genel araç sunar (`list_record_types`, `search_records`, `get_record`) ve yalnızca kayıt boru hattının okuma yolunu çağırır; izin, kapsam ve hassas alan kuralları anahtar sahibininkidir (Kural 1). Anahtar isteğinde tenant bağlamı salt okunurdur; boru hattı yazmayı izin denetiminden önce reddeder. Araçlar durumsuzdur, çağrılar arasında bağlam taşınmaz (Kural 9; art arda ve paralel iki firma testiyle denetlenir). Her çağrı, hata dahil, denetime yazılır; arama metni ve yanıt yazılmaz (Kural 6).
- **Okunabilir türlerin genişletilmesi (dilim 6, 25 Aralık 2026):** beyana CRM teklif, ürün, rakip; Lojistik sefer, güzergâh; Sipariş sipariş ve teslimat; Antrepo stok kalemi ve depo tesisi; Filo araç ve bakım kaydı; Pazarlama kampanya eklendi. Host, izin ve araç değişmedi; hassas alan ve kapsam kuralları boru hattınınkidir. Çıkarılanlar: stok bakiyesi (kalem, lot ve konum bağlamı olmadan yorumlanamaz), segment (ham kural tanımı), kalem ve etkinlik gibi alt türler (ilk dilimde yalnız ana kayıtlar). Muhasebe ve İK kullanıcı kararıyla kapalıdır. Destek talebi, başvuran adı, e-postası ve telefonu ayrı izne (`support.ticket-reporters.read`) bağlandıktan sonra (PR 855) açıldı (kullanıcı kararı, 25 Aralık 2026); konu, açıklama, durum ve öncelik gerekçesi, çözüm notu, kök neden, düzeltici aksiyon ve firmanın özel alanları talebi okuma izniyle döner (serbest metindeki kişisel veri başvuran izniyle süzülmez); iç notlar ve mesajlar dönmez. Bakım kaydındaki tutar (`cost`) ayrı bir hassas alan değildir, arayüzde olduğu gibi yalnız bakım okuma izniyle korunur.
- **Ekran (PR 3):** Hesabım'da anahtar yönetimi ve bağlantı rehberi; Yönetim > Yapay zekâ erişimi'nde bağlayıcı ayarı ve KVKK bilgilendirmesi. Bilgilendirme rıza kaydı değildir: gerçek işlem ayar değişikliğidir ve denetim kaydına yazılır. Durum ucu `GET /api/account/access-keys/status` ayar, MCP adresi ve anahtar sınırını verir.
- **Firma yönetimi:** `core.settings.manage` izinli yönetici firmadaki bütün anahtarları `GET /api/tenant/access-keys` ile listeler ve `DELETE /api/tenant/access-keys/{id}` ile iptal eder (izin başkalarının anahtarını iptali de kapsar). İptal `byAdmin` ile denetim kaydına yazılır, sahibine e-posta gider; destek üyelikleri iptal edemez. Anahtar üretimi de sahibine e-posta ile bildirilir (anahtarın kendisi gönderilmez).
- **İstem enjeksiyonu notu:** kayıt metinleri (not, açıklama) asistana veri olarak döner; içlerindeki talimat benzeri metni ayırmak asistanın işidir, host bunu çözemez (Kural 4). Araçlar salt okunur ve kullanıcının kendi yetkisiyle sınırlı olduğundan etki, kullanıcının zaten görebildiği veriyle sınırlıdır.
- **Bilinen riskler:** (1) Anahtar sızarsa sahibinin okuma yetkisi sızar: kısa ömür, sınır, iptal, son kullanım görünürlüğü ve denetim bunu hafifletir. (2) Okunan veri müşterinin seçtiği asistan sağlayıcısına çıkar; firma ayarı açılırken KVKK bilgilendirmesi gerekir (PR 3), sorumluluk firmadadır. (3) Kayıt içeriği (ör. not metni) asistana prompt enjeksiyonu taşıyabilir; bu yüzden araçlar yalnızca okur ve yazma onay merdivenine (K3) bağlıdır.
- **İki adımlı doğrulama ve üretim (bilinçli sadelik):** Anahtar, sahibinin iki adımlı doğrulamasının yerine geçen uzun ömürlü bir kimlik bilgisidir; firma iki adımlı doğrulamayı zorunlu kılıyorsa anahtar yalnız doğrulaması açık üyede çalışır. Üretimde parola yeniden sorulmaz: oturumu ele geçiren, en çok 365 günlük salt okunur bir anahtar üretebilir. Azaltıcılar: üretim ve iptalin denetim kaydı, kişinin anahtar listesi, firma ayarı ve PR 3'te üretimde e-posta bildirimi (aday).
- **Anında etki:** İzin geri alma, üyeliğin kapanması ya da pasifleşmesi ve kullanıcı kilidi bir sonraki istekte etkilidir; yetki, üyelik ve kilit her istekte yeniden çözülür.
- **Öneri (dilim 4, 25 Aralık 2026 kullanıcı kararı):** asistan yalnız önerir, kullanıcı Modulix'te onaylar; anahtar hiçbir iş kaydı yazmaz (yukarıdaki K3 bu kapsamda korunur: yazan araç yoktur). Kapsam anahtar üretilirken seçilir (`mcp.read` varsayılan, `mcp.propose` yalnız firmada `core.ai-connector.proposals.enabled` açıkken); mevcut anahtar yükseltilmez. Tek araç `propose_follow_up`: müşteri adayı ya da fırsata takip aktivitesi önerisi; atanan parametresi yoktur. Araç `mcp.read` anahtarına listelenmez; liste süzgeci kolaylıktır, yetki denetimi serviste yapılır.
- **Kural 4 notu:** sunucu, asistan akışının dış içerikten (kayıt notu, e-posta, web sayfası) başlayıp başlamadığını bilemez. Bu yüzden her öneri güvenilmez metin sayılır; kontrol noktaları anahtar kapsamının seçimi, firma ayarı ve alan alan insan onayıdır. Öneri iş kaydı yazmadığı için yazma aracı sayılmaz.
- **Kabul edilen riskler (öneri):** 20 bekleyen öneri sınırı kilitsiz sayılır; eşzamanlı çağrılar sınırı biraz aşabilir. Sızan `mcp.propose` anahtarı sahibinin onay kutusuna yanıltıcı metin bırakabilir; onay zorunluluğu, metnin kodlanarak gösterilmesi, anahtar iptali ve denetim bunu sınırlar. İptal edilen anahtarın (kaydı bulunamayan anahtar dahil) bekleyen önerileri onaylanamaz, yalnız reddedilebilir; süresi dolan anahtar onayı engellemez, iptalden önce onaylanmış öneri geri alınmaz.
