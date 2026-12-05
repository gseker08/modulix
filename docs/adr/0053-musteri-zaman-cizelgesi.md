# ADR-0053: Birleşik müşteri zaman çizelgesi

- **Durum:** Dilim 1 (kaynak sözleşmesi, CRM kaynakları, uç nokta, firma kartında sekme) 17 Kasım 2026'da teslim edildi (PR #468).
  Dilim 2a (Sipariş kaynağı) ve 2b (Sözleşme kaynağı) 17 Kasım 2026'da, 2c (Destek kaynağı) 21 Kasım 2026'da, 2d (Pazarlama kaynağı) 22 Kasım 2026'da (PR #511), dilim 3 (kaynak süzgeci PR #515, özet şeridi) ve dilim 4 (durum satırları) 22 Kasım 2026'da teslim edildi. Diğer dilimler öneridir.
- **Kaynak:** [CRM eksik süreç epic listesi](../crm-eksik-surecler-epicleri.md) E9.

## Bağlam

Firma kartında aktiviteler, fırsatlar, teklifler, siparişler, destek talepleri ve kampanyalar ayrı sekme ve listelerde duruyor. "Bu müşteriyle en
son ne oldu" sorusunun cevabı için kullanıcı sekmeleri tek tek geziyor. Rakip CRM'ler bütün geçmişi tek akışta gösteriyor.

Sınırlar:

- Modüller birbirinin tablosunu okumaz (ADR-0044); CRM, Sipariş ya da Destek tablosuna sorgu atamaz.
- Yetki sunucuda ve sorgu seviyesinde uygulanır: her satır kullanıcının o modüldeki izni ve veri kapsamıyla süzülmelidir.
- Lisansı kapalı modülün satırı gelmemelidir; erişim olmayan veri "kayıt yok" gibi gösterilmemelidir (ADR-0010 ilkesi).

## Karar

### Kaynak sözleşmesi

Kart CRM'e aittir. `Modulix.Modules.Crm.Contracts/Timeline` altında `ICustomerTimelineSource` tanımlanır; kendi kayıtlarını çizelgede göstermek
isteyen her modül bu sözleşmeyi uygular ve DI'a kaydeder. CRM kayıtlı kaynakları birleştirir, hiçbirinin tablosuna dokunmaz.

- Sorgu: CRM firma kimliği, ortak taraf (`PartyId`) kimliği, imleç (`Before`) ve satır sayısı (`Take`). Kaynak kendi kayıtlarını hangisine
  bağlıyorsa onu kullanır.
- Satır: kayıt türü (`EntityKey`), kimlik, an (`OccurredAt`), başlık, durum ve tür kodu, sorumlu, kısa tanıtıcı (belge numarası).
- Kaynak çağıranın kimliğiyle ve kendi kurallarıyla çalışır. Okuyamıyorsa (izin yok, modül kapalı) `null` döner; boş dilim "okunabilir ama
  kayıt yok" demektir. Yanıttaki `sources` listesi okunabilen kaynakları sayar.

### CRM kaynakları (dilim 1)

Üç kaynak kayıt boru hattından okur; izin, veri kapsamı, lisans ve özel aktivite maskesi orada uygulanır:

| Kaynak | Kayıt | Satırın anı |
|---|---|---|
| `crm.activities` | Firmaya, kişilerine ve fırsatlarına bağlı aktiviteler | Kapanış, yoksa başlangıç, yoksa son tarih, yoksa oluşturulma |
| `crm.opportunities` | Firmanın fırsatları | Oluşturulma |
| `crm.quotes` | Firmanın teklifleri (her revizyon ayrı satır) | Oluşturulma |

Boru hattı oluşturulma anını dışarı vermez. Bu an, boru hattının görünür bulduğu kayıt kimlikleriyle modülün kendi tablosundan okunur; kayıt
türlerine yeni alan eklenmez (alan listesi özelleştirme, içe aktarma ve otomasyon kataloglarına yansıdığı için). Aktivite deposuna
`sort=-occurred` ve `occurredBefore`, teklif deposuna `createdBefore` süzgeci eklendi.

### Uç nokta ve sayfalama

`GET /api/crm/companies/{id}/timeline?before=&take=` (`crm.companies.read`). Firma çağıranın kapsamında değilse 404. `take` 1–100 arasıdır
(varsayılan 20). Sayfalama imleçlidir: her kaynak imleçten önceki en yeni `take` satırını verir, uç birleştirip en yeni `take` satırı döndürür;
daha eski satır varsa `nextBefore` son satırın anıdır. İmleç sınırı hariçtir: aynı ana (aynı zaman damgasına) denk gelen iki satır sayfa
sınırına düşerse ikincisi atlanabilir; pratikte zaman damgası çözünürlüğü bunu önler, kabul edilen sınırdır.

### Arayüz

Firma detayına "Zaman çizelgesi" sekmesi eklendi (`CustomerTimeline` bileşeni). Mevcut `activity-timeline` sınıfları kullanılır, yeni CSS ya da
token yoktur. Fırsat ve teklif satırı kendi sayfasına bağlanır; "Daha eski kayıtları göster" düğmesi sonraki sayfayı ekler.

## Dilimler

1. **Kaynak sözleşmesi + CRM kaynakları + uç nokta + sekme** (bu teslim).
2. Sipariş, Sözleşme, Destek ve Pazarlama kaynakları (her modül kendi PR'ında; taraf kimliğiyle).
   - **2a Sipariş (17 Kasım 2026):** `OrderTimelineSource` (`orders.orders`), Sipariş modülünde. Siparişler ortak taraf kaydına (`partyId`)
     bağlıdır; satırın anı oluşturulma anıdır, tanıtıcı sipariş numarasıdır. Sipariş deposuna `createdBefore` süzgeci eklendi (varsayılan
     sıra zaten en yeniden eskiyedir). Modül kapalıysa ya da okuma izni yoksa kaynak `sources` listesinde yoktur.
   - **Görünen ad kararı:** sözleşme değişmedi; durum ve tür kodlarının görünen adını arayüz verir (`OrderLabels` gibi modül etiket
     yardımcılarıyla, okurun dilinde). Kaynak görünen ad üretmez: çeviri altyapısı (ADR-0034) arayüzdedir. Arayüzün henüz tanımadığı
     kayıt türü genel adla ("Kayıt") ve bağlantısız çizilir; satır kaybolmaz.
   - **2b Sözleşme (17 Kasım 2026):** `ContractTimelineSource` (`contracts.contracts`), Sözleşme modülünde. Siparişle aynı kalıp: taraf
     kimliğiyle süzülür, satırın anı oluşturulma anıdır, tanıtıcı sözleşme numarasıdır; durum olarak yürürlük durumu (`effectiveStatus`)
     verilir. Sözleşme deposuna `createdBefore` süzgeci eklendi.
   - **2c Destek (21 Kasım 2026):** `TicketTimelineSource` (`support.tickets`), Destek modülünde. Aynı kalıp: talepler ortak taraf
     kimliğiyle süzülür, satırın anı açılış anıdır, başlık konu, tanıtıcı talep numarasıdır; durum talep durumudur. Destek deposuna
     `createdBefore` süzgeci eklendi. Destek modülü CRM sözleşme projesine başvurur (mimari kural tablosu güncellendi) ve bunu
     `IModule.Dependencies` ile isteğe bağlı bağımlılık olarak beyan eder (ADR-0051); CRM kapalıyken ya da Destek yokken çalışma
     zamanı davranışı değişmez. Arayüzde talep satırı ikon, durum rozeti ve talep sayfası bağlantısıyla çizilir.
   - **2d Pazarlama (22 Kasım 2026):** `CampaignTimelineSource` (`marketing.touches`), Pazarlama modülünde; yeni migration yoktur. Müşteriye giden
     kampanya iletileri (`marketing.campaign-delivery`) ve gelen yanıtlar (`marketing.campaign-response`) iki satır türüdür; kaynak mevcut
     hedef geçmişini (`ICampaignReports.HistoryAsync`) imleçli dilimle kullanır, böylece rapor ve alıcı görüntüleme izni, kampanya veri kapsamı
     ve yanıt izni (yoksa yanıt satırı gelmez) aynen uygulanır; izin yoksa kaynak `sources` listesinde yoktur. Satırın kayıt kimliği kampanyadır
     (kampanya sayfasına bağlanır), başlık kampanya adı, durum teslimat ya da yanıt durumu, tür kodu yanıt türüdür; adres ve ileti içeriği
     satıra girmez. Yanıt deposuna `receivedBefore` süzgeci eklendi. Teslimat satırının anı kayıt oluşturulma anıdır (gönderim anı değil).
   - **2e Muhasebe (5 Aralık 2026):** `SalesInvoiceTimelineSource` (`accounting.sales-invoices`), `PurchaseInvoiceTimelineSource` (`accounting.purchase-invoices`),
     `ReceiptTimelineSource` (`accounting.receipts`) ve `DisbursementTimelineSource` (`accounting.disbursements`), Muhasebe modülünde; yeni migration yoktur.
     Belgeler cari üzerinden ortak taraf kaydına (`partyId`) bağlanır; fatura ve makbuz depolarına `partyId` (cari alt sorgusu) ve `createdBefore` süzgeci eklendi.
     Satır tutar taşımaz (belge no, durum, ödeme durumu/yöntem). Açık iş yalnız satış faturasında: kesilmiş ve tamamen tahsil edilmemiş. Fatura bölümü (ADR-0062)
     kapalıysa ya da izin yoksa kaynak yoktur. Muhasebe, CRM'e `Optional` bağımlıdır; firma kartında `RelatedInvoices` bileşeni eklendi. Cari bakiye şeridi sonraya kaldı.
   - **2f Lojistik (5 Aralık 2026):** `TransportRequestTimelineSource` (`logistics.transport-requests`) ve `ShipmentTimelineSource` (`logistics.shipments`); müşteri `customerPartyId` süzgeciyle, `createdBefore` ile sayfalanır. Satır başlığı güzergâhtır ("İstanbul → Ankara"), navlun taşınmaz. Açık iş: yeni talep, teslime ulaşmamış sevkiyat. Firma kartında `RelatedShipments`.
   - **2g Depo/Antrepo (5 Aralık 2026):** `warehouse.customs-declarations` (ithalatçı `importerPartyId`; başlık tescil numarası, durum ve tür seçim listesi kodları) ve `warehouse.lots` (malın sahibi `ownerPartyId`; başlık parti numarası). Depolara `createdBefore` süzgeci eklendi; açık iş bildirilmez (durum kodları tenant'ın seçim listesindendir). Firma kartında `RelatedCustomsDeclarations` (beyannameler ve depodaki partiler).
   - **2h Filo (5 Aralık 2026):** `fleet.maintenance` (servis firması `supplierPartyId`; başlık aracın plakası, tür bakım türü kodu; maliyet taşınmaz). Taşeron araçlar (`carrierPartyId`) çizelgeye girmez, firma kartında `RelatedVehicles` listesindedir.
   - **Dilim 2i, arayüz (5 Aralık 2026), sunucu değişikliği yok:** firma kartında faturaların üstünde **cari bakiye** şeridi: firmanın carileri `partyId` süzgeciyle okunur, her cari kendi para biriminde yazılır ve ekstreye bağlanır; bakiye yalnızca sunucunun `balance` alanını doldurduğu kullanıcıya (dört hareket türünü okuyan ve kapsamı "tümü" olan) çizilir, diğerlerinde şerit yoktur. Kaynak süzgeç çipleri modüle göre gruplandı (CRM kaynakları tek tek, diğer modüller tek çip; çip o modülün okunabilen bütün kaynaklarını seçer). Detay sayfası olmayan sevkiyat, taşıma talebi, parti, beyanname, araç ve bakım kayıtlarına liste sayfasının `?ac={id}` parametresiyle bağlanılır (sayfa kaydın panelini açar).
3. Kaynak türüne göre süzgeç ve özet şeridi (son temas, açık iş sayısı).
   - **Süzgeç (22 Kasım 2026):** `GET .../timeline?sources=a,b` kaynak anahtarlarıyla süzer; seçilmeyen kaynak hiç okunmaz, yanıttaki `sources`
     listesi yalnızca sorgulananlardan okunabilenleri sayar. Tanınmayan anahtar 400 döner; izni ya da lisansı olmayan kaynağın anahtarı geçerlidir
     ama kaynak listede ve satırlarda yoktur (süzgeç yetkiyi genişletmez). Arayüzde çizelgenin üstünde çok seçimli `chip` süzgeci vardır ("Tümü" ya da
     seçilen türler); çipler süzgeçsiz yüklemenin `sources` listesinden kurulur, tek kaynak okunabiliyorsa gösterilmez. Süzgeç değişince çizelge
     baştan yüklenir.
   - **Özet şeridi (22 Kasım 2026):** `GET .../timeline/summary` son hareketi ve kaynak başına açık iş sayısını verir. Sözleşmeye geriye uyumlu,
     varsayılan uygulamalı `ICustomerTimelineSource.CountOpenAsync` eklendi (`null` = kaynak açık iş bildirmiyor ya da çağıran okuyamıyor; sıfır =
     "okunabilir, açık iş yok"); sayılar kayıt boru hattının `TotalCount` değeriyle, kaynağın kendi izin, kapsam ve lisans kurallarıyla hesaplanır. Açık iş
     bildirenler: aktivite (açık durumlar), fırsat (durum Açık), destek talebi (iptal/kapalı/birleştirilmiş hariç) ve sipariş (taslak, onay bekleyen,
     onaylı). Sözleşme, teklif ve pazarlama açık iş bildirmez. **"Son temas" yerine "son hareket":** şerit müşteriyle gerçekleşmiş bir temas değil,
     okunabilen kaynaklardaki şimdiden önceki en yeni kaydı gösterir (belge oluşturma da hareket sayılır); ileri tarihli planlı kayıt sayılmaz. Gerçek
     "son temas" (yalnızca tamamlanmış aktivite, gelen/giden ileti) için kaynak bazlı temas türü tanımı gerekir ve sonraya bırakıldı. CRM'in açık
     fırsat ve aktivite sayıları firma kartının yan özetinde de vardır; şerit onları çizelgenin içinde, diğer modüllerin sayılarıyla birlikte gösterir.
4. Durum değişikliği satırları (fırsat kazanıldı/kaybedildi, teklif kabul edildi) ve müşteri adayı geçmişi (dönüşen aday).
   - **Dilim 4 (22 Kasım 2026), migration yok:** durum satırları mevcut tarihçelerden okunur. *Fırsat kazanıldı/kaybedildi* `OpportunityHistory`
     (`ToStatus` Won/Lost; yeniden açılıp tekrar kapanan fırsat her kapanışta ayrı satır verir; iptal ve beklemeye alma satır vermez), *teklif kabul edildi*
     `QuoteEvent` (`ToStatus` Accepted; her revizyonun kabulü ayrı satır), *müşteri adayı dönüştü* adayın `ConvertedAt` değeridir (yeni `crm.leads`
     kaynağı; yalnızca bu firmaya dönüşen adaylar). Satır türleri `CrmTimelineKeys`'tedir (`crm.timeline.opportunity-closed`, `...quote-accepted`,
     `...lead-converted`); satırın kayıt kimliği fırsat, teklif ya da adaydır. **Yetki:** durum satırı yalnızca kaydın kendisi çağıranın kayıt boru hattında
     görünürse (izin ve veri kapsamı) üretilir; görünmeyen fırsatın kapanışı çizelgeye girmez. Satırlar tutar ve gerekçe taşımaz (`OpportunityHistory.Details`
     hassas tutar içerir, okunmaz). Durum satırları kayıt satırının kendi kaynağındadır: süzgeçte "Fırsatlar" ve "Teklifler" çipi hem kayıt hem durum
     satırını getirir. Sınır: durum satırı için firmanın kayıtlarının görünür kısmı okunur, en çok 1000 fırsat ya da teklif.
   - **Dilim 5 (25 Kasım 2026), migration yok:** teklifin diğer sonuçları da `QuoteEvent` tarihçesinden satır verir: *reddedildi*, *süresi doldu*, *iptal edildi*
     (yeni `crm.timeline.quote-outcome`; `Status` ve `Type` nihai teklif durumudur, tür etiketi duruma göre yazılır). Yetki ve kaynak süzgeci kabul satırıyla aynıdır.
     Taslak, sunuldu, onay ve yerine geçildi geçişleri satır vermez (rozet güncel durumu gösterir).

## Yapılmadı / sınırlar

- Firma kartındaki ilişkili sipariş, destek ve kampanya listeleri yerinde duruyor (Sipariş 2a, Sözleşme 2b, Destek 2c, Pazarlama 2d satırları çizelgeye geldi).
- Kişiye ya da müşteri adayına giden kampanya iletileri firma çizelgesinde yalnızca kişi, firmanın ortak taraf kimliğiyle eşleşiyorsa görünür; kişi kartında çizelge yoktur (öneri: [ADR-0059](0059-kisi-zaman-cizelgesi.md)).
- Bir kayıt, kayıt satırının yanında yalnızca şu durum değişikliklerinde ek satır üretir: fırsat kazanıldı/kaybedildi, teklif kabul edildi/reddedildi/süresi doldu/iptal edildi, aday dönüştü; diğer geçişler (fırsat aşaması, teklif onay adımları) satır vermez ve rozet güncel durumu gösterir.
- Sipariş, sözleşme, destek talebi ve pazarlama satırları (dilim 2a–2d), özet şeridi, kaynak çipleri ve durum satırları (dilim 3 ve 4) 23 Kasım 2026'da
  açık ve koyu temada, 1440 px ve 390 px genişlikte gözle doğrulandı; ancak **gerçek veriyle değil, sahte API ile**: `Modulix.Web` yayınlanıp tarayıcıda
  (Playwright) API çağrıları sabit yanıtlarla karşılandı. Bu turda özet şeridinin 390 px'te "Son hareket" tarihini kırptığı bulundu ve düzeltildi (PR #570).
  Gerçek veriyle çıkma, izinle süzülme ve veri kapsamı gözle doğrulanmadı; bunlar CI'daki entegrasyon testleriyle sınanır (`CustomerTimelineContractTests`, `CustomerTimelineFilterTests` ve kaynak testleri).
- Ekran 17 Kasım 2026'da açık ve koyu temada, 1440 px ve 390 px genişlikte gözle doğrulandı. Yeni sekmeyle firma detayının sekme çubuğu
  1440 px'te taşıyordu; "Fırsatlar ve müşteri adayları" sekmesinin adı "Satış" olarak kısaltıldı (kişi detayında da aynı etiket).
