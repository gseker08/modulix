# Çeviri anadil kontrolü: Lojistik masraf ekranları (ADR-0034, aşama 4)

Bu belge, Lojistik ekranlarının (Masraflar listesi, "Başka sefere aktar" paneli, sefer masraf paneli, teslim kanıtı paneli) sözlüğe taşınmasıyla eklenen **İngilizce (en)** ve **Azerice (az)** metinleri anadili konuşan bir gözden geçiren için toplar. Türkçe (tr) metinler kaynaktır; en/az metinleri taslaktır. Nasıl gözden geçirileceği için [ceviri-anadil-kontrol-e8.md](ceviri-anadil-kontrol-e8.md) belgesine bakın (yer tutucular `{0}`, `{1}` aynı sayıda kalır; anahtar adları değişmez). Lojistik'in kalan ekranları taşındıkça aynı belgeye eklenir.

Toplam 195 anahtar (24a: masraf listesi ve aktarma paneli; 24b: sefer masraf paneli ve teslim kanıtı; 24c: taşıma talepleri ve sevkiyat listesi ile formu; 24d: Lojistik panosu ve güzergâh haritası).

**Gözden geçirenin bilmesi gerekenler:** (1) İngilizce metinlerde çoğul biçim yoktur; sayı alan cümleler "1 deliveries failed", "1 documents have expired", "1 records" gibi tekil durumda hatalı okunur. Yeni çoğul altyapısı ayrı iştir; bu cümleler gözden geçirilirken sayıdan bağımsız bir ifade önerilebilir. (2) Pano yüzdesi `%95,6` biçimiyle yazılır (sayı ve yüzde biçimi dilden değil bölgesel ayardan gelir). (3) Ülke adları (`CountryCatalog.NameTr`), şehir adları (yer kataloğu) ve sunucudan gelen belge türü etiketleri Türkçe kalır.

| Anahtar | Türkçe (kaynak) | English | Azərbaycanca | Öneri |
|---|---|---|---|---|
| `logistics.expenses.title` | Masraflar | Expenses | Xərclər | |
| `logistics.expenses.subtitle` | Onay bekleyen sefer masraflarını karara bağlayın. | Decide on trip expenses awaiting approval. | Təsdiq gözləyən reys xərcləri barədə qərar verin. | |
| `logistics.expenses.count` | {0} masraf | {0} expenses | {0} xərc | |
| `logistics.expenses.section` | Masraf | Expense | Xərc | |
| `logistics.expenses.trip-cancelled` | Sefer iptal edildi | Trip cancelled | Reys ləğv edildi | |
| `logistics.expenses.f.trip` | Sefer | Trip | Reys | |
| `logistics.expenses.f.date` | Tarih | Date | Tarix | |
| `logistics.expenses.f.amount` | Tutar | Amount | Məbləğ | |
| `logistics.expenses.f.vat` | KDV | VAT | ƏDV | |
| `logistics.expenses.f.supplier` | Tedarikçi | Supplier | Təchizatçı | |
| `logistics.expenses.f.liters` | Litre | Liters | Litr | |
| `logistics.expenses.f.unit-price` | Litre fiyatı | Price per liter | Litr qiyməti | |
| `logistics.expenses.f.odometer` | Kilometre sayacı | Odometer | Kilometr sayğacı | |
| `logistics.expenses.f.charge` | Sürücüye rücu | Charge to driver | Sürücüyə geri tələb | |
| `logistics.expenses.charge-badge` | Rücu edilecek (bilgi) | To be charged back (info) | Geri tələb olunacaq (məlumat) | |
| `logistics.expenses.reason.approved` | Onay gerekçesi | Approval reason | Təsdiq əsaslandırması | |
| `logistics.expenses.reason.rejected` | Ret gerekçesi | Rejection reason | Rədd əsaslandırması | |
| `logistics.expenses.reason.transfer` | Aktarma gerekçesi | Transfer reason | Köçürmə əsaslandırması | |
| `logistics.expenses.files.title` | Makbuz ve fiş | Receipt and slip | Qəbz və çek | |
| `logistics.expenses.files.empty` | Makbuz ya da fiş eklenmedi. | No receipt or slip attached. | Qəbz və ya çek əlavə edilməyib. | |
| `logistics.expenses.views` | Masraf görünümleri | Expense views | Xərc görünüşləri | |
| `logistics.expenses.new-view` | Görünüm | View | Görünüş | |
| `logistics.expenses.search.label` | Masraflarda ara | Search expenses | Xərclərdə axtar | |
| `logistics.expenses.search.placeholder` | Açıklama ara | Search by description | Təsvirə görə axtar | |
| `logistics.expenses.empty` | Bu görünüme uyan masraf yok. | No expenses match this view. | Bu görünüşə uyğun xərc yoxdur. | |
| `logistics.expenses.caption` | Sefer masrafları | Trip expenses | Reys xərcləri | |
| `logistics.expenses.row-actions` | {0} eylemleri | {0} actions | {0} əməliyyatları | |
| `logistics.expenses.view.pending` | Bekleyenler | Pending | Gözləyənlər | |
| `logistics.expenses.view.approved` | Onaylananlar | Approved | Təsdiqlənənlər | |
| `logistics.expenses.view.rejected` | Reddedilenler | Rejected | Rədd edilənlər | |
| `logistics.expenses.view.all` | Tüm masraflar | All expenses | Bütün xərclər | |
| `logistics.expenses.summary` | Bu sayfada — onaylı: {0} · beklemede: {1} | On this page — approved: {0} · pending: {1} | Bu səhifədə — təsdiqlənmiş: {0} · gözləyən: {1} | |
| `logistics.expense-status.pending` | Beklemede | Pending | Gözləmədə | |
| `logistics.expense-status.approved` | Onaylandı | Approved | Təsdiqləndi | |
| `logistics.expense-status.rejected` | Reddedildi | Rejected | Rədd edildi | |
| `logistics.expense-transfer.start` | Başka sefere aktar | Transfer to another trip | Başqa reysə köçür | |
| `logistics.expense-transfer.target` | Hedef sefer | Target trip | Hədəf reys | |
| `logistics.expense-transfer.trip-placeholder` | Sefer numarasıyla arayın… | Search by trip number… | Reys nömrəsi ilə axtarın… | |
| `logistics.expense-transfer.reason-placeholder` | ör. yakıt depoda alındı, sevkiyat bu sefere atandı | e.g. fuel was bought at the depot, the shipment was assigned to this trip | məs., yanacaq anbarda alındı, göndəriş bu reysə təyin edildi | |
| `logistics.expense-transfer.submit` | Aktar | Transfer | Köçür | |
| `logistics.expense-transfer.done` | Masraf başka sefere aktarıldı. | Expense transferred to another trip. | Xərc başqa reysə köçürüldü. | |
| `logistics.trip-expenses.form-add` | Masraf ekle | Add expense | Xərc əlavə et | |
| `logistics.trip-expenses.form-edit` | Masrafı düzenle | Edit expense | Xərci redaktə et | |
| `logistics.trip-expenses.desc-placeholder` | ör. Osmangazi Köprüsü geçişi | e.g. Osmangazi Bridge crossing | məs., Osmanqazi körpüsündən keçid | |
| `logistics.trip-expenses.amount-vat` | Tutar (KDV dahil) | Amount (incl. VAT) | Məbləğ (ƏDV daxil) | |
| `logistics.trip-expenses.currency` | Para birimi | Currency | Valyuta | |
| `logistics.trip-expenses.vat-amount` | KDV tutarı | VAT amount | ƏDV məbləği | |
| `logistics.trip-expenses.supplier-placeholder` | İstasyon, işletme… | Station, business… | Stansiya, müəssisə… | |
| `logistics.trip-expenses.doc-no` | Belge no | Document no. | Sənəd № | |
| `logistics.trip-expenses.doc-placeholder` | Fiş ya da fatura no | Receipt or invoice no. | Çek və ya faktura № | |
| `logistics.trip-expenses.charge-question` | Sürücüye rücu edilecek mi? | Charge back to the driver? | Sürücüyə geri tələb olunsun? | |
| `logistics.trip-expenses.charge-help` | Yalnızca bilgidir; borç kaydı üretmez. | For information only; it does not create a debt record. | Yalnız məlumat üçündür; borc qeydi yaratmır. | |
| `logistics.trip-expenses.save-changes` | Değişikliği kaydet | Save changes | Dəyişikliyi yadda saxla | |
| `logistics.trip-expenses.empty` | Bu sefer için masraf girilmedi. | No expenses entered for this trip. | Bu reys üçün xərc daxil edilməyib. | |
| `logistics.trip-expenses.doc-label` | Belge: {0} | Document: {0} | Sənəd: {0} | |
| `logistics.trip-expenses.receipts` | Makbuz | Receipt | Qəbz | |
| `logistics.trip-expenses.unit-price` | Litre fiyatı ≈ {0} | Price per liter ≈ {0} | Litr qiyməti ≈ {0} | |
| `logistics.trip-expenses.unit-price-help` | Tutar ve litre girilince litre fiyatı hesaplanır. | The price per liter is calculated once amount and liters are entered. | Məbləğ və litr daxil edildikdə litr qiyməti hesablanır. | |
| `logistics.trip-expenses.summary` | Onaylı: {0} · Beklemede: {1} | Approved: {0} · Pending: {1} | Təsdiqlənmiş: {0} · Gözləmədə: {1} | |
| `logistics.delivery-proof.title` | Teslim | Delivery | Təhvil | |
| `logistics.delivery-proof.form` | Teslimi kaydet | Record delivery | Təhvili qeyd et | |
| `logistics.delivery-proof.outcome` | Sonuç | Outcome | Nəticə | |
| `logistics.delivery-proof.receiver` | Teslim alan | Received by | Təhvil alan | |
| `logistics.delivery-proof.receiver-placeholder` | Ad soyad ya da unvan | Full name or title | Ad, soyad və ya vəzifə | |
| `logistics.delivery-proof.damaged-question` | Hasar var mı? | Any damage? | Zədə var? | |
| `logistics.delivery-proof.shortage-question` | Eksik var mı? | Anything missing? | Çatışmazlıq var? | |
| `logistics.delivery-proof.failure-reason` | Teslim edilememe nedeni | Reason for failed delivery | Təhvil verilə bilməmə səbəbi | |
| `logistics.delivery-proof.failure-placeholder` | ör. alıcı yerinde yoktu, adres bulunamadı | e.g. the recipient was not there, address not found | məs., alıcı yerində yox idi, ünvan tapılmadı | |
| `logistics.delivery-proof.note` | Not | Note | Qeyd | |
| `logistics.delivery-proof.note-partial` | Neyin teslim edilmediğini açıklayın | Explain what was not delivered | Nəyin təhvil verilmədiyini izah edin | |
| `logistics.delivery-proof.note-optional` | İsteğe bağlı | Optional | İstəyə bağlı | |
| `logistics.delivery-proof.help` | Teslim zamanı sunucuda verilir ve kayıt değiştirilemez. Fotoğraf ve imzayı teslimden sonra kanıta ekleyebilirsiniz. | The delivery time is set by the server and the record cannot be changed. You can add the photo and signature to the proof after delivery. | Təhvil vaxtı serverdə verilir və qeyd dəyişdirilə bilməz. Foto və imzanı təhvildən sonra sübuta əlavə edə bilərsiniz. | |
| `logistics.delivery-proof.none-in-transit` | Teslim henüz kaydedilmedi. | Delivery has not been recorded yet. | Təhvil hələ qeyd edilməyib. | |
| `logistics.delivery-proof.none` | Bu sevkiyat için teslim kanıtı yok. | There is no delivery proof for this shipment. | Bu göndəriş üçün təhvil sübutu yoxdur. | |
| `logistics.delivery-proof.proof` | Teslim kanıtı | Delivery proof | Təhvil sübutu | |
| `logistics.delivery-proof.damage` | Hasar | Damage | Zədə | |
| `logistics.delivery-proof.damaged-badge` | Hasarlı teslim | Damaged delivery | Zədəli təhvil | |
| `logistics.delivery-proof.shortage` | Eksik | Shortage | Çatışmazlıq | |
| `logistics.delivery-proof.shortage-badge` | Eksik teslim | Incomplete delivery | Natamam təhvil | |
| `logistics.delivery-proof.reason` | Neden | Reason | Səbəb | |
| `logistics.delivery-proof.files-title` | Fotoğraf ve imza | Photo and signature | Foto və imza | |
| `logistics.delivery-proof.files-empty` | Teslim fotoğrafı ya da imzası henüz eklenmedi. | No delivery photo or signature added yet. | Təhvil fotosu və ya imzası hələ əlavə edilməyib. | |
| `logistics.cargo-list.title.requests` | Taşıma talepleri | Transport requests | Daşıma sorğuları | |
| `logistics.cargo-list.title.shipments` | Sevkiyatlar | Shipments | Göndərişlər | |
| `logistics.cargo-list.subtitle.requests` | Müşterilerin taşıma isteklerini kaydedin; onaylanan talep sevkiyata dönüşür. | Record customers' transport requests; an approved request becomes a shipment. | Müştərilərin daşıma sorğularını qeyd edin; təsdiqlənən sorğu göndərişə çevrilir. | |
| `logistics.cargo-list.subtitle.shipments` | Onaylanan taleplerden doğan yükleri planlamadan yola çıkışa kadar izleyin. | Follow the cargo created from approved requests from planning to departure. | Təsdiqlənən sorğulardan yaranan yükləri planlaşdırmadan yola çıxışa qədər izləyin. | |
| `logistics.cargo-list.count` | {0} kayıt | {0} records | {0} qeyd | |
| `logistics.cargo-list.views.requests` | Taşıma talepleri görünümleri | Transport request views | Daşıma sorğuları görünüşləri | |
| `logistics.cargo-list.views.shipments` | Sevkiyatlar görünümleri | Shipment views | Göndərişlər görünüşləri | |
| `logistics.cargo-list.search.requests` | Taşıma talepleri ara | Search transport requests | Daşıma sorğularında axtar | |
| `logistics.cargo-list.search.shipments` | Sevkiyatlar ara | Search shipments | Göndərişlərdə axtar | |
| `logistics.cargo-list.search-placeholder` | Müşteri, şehir veya yük tanımı ara | Search by customer, city or cargo description | Müştəri, şəhər və ya yük təsvirinə görə axtar | |
| `logistics.cargo-list.new-request` | Yeni talep | New request | Yeni sorğu | |
| `logistics.cargo-list.empty.requests` | Bu görünüme uyan taşıma talebi yok. | No transport requests match this view. | Bu görünüşə uyğun daşıma sorğusu yoxdur. | |
| `logistics.cargo-list.empty.shipments` | Bu görünüme uyan sevkiyat yok; sevkiyat talep onaylanınca açılır. | No shipments match this view; a shipment is created when a request is approved. | Bu görünüşə uyğun göndəriş yoxdur; göndəriş sorğu təsdiqləndikdə yaranır. | |
| `logistics.cargo-list.listed` | {0} kayıt listelendi. | {0} records listed. | {0} qeyd siyahılandı. | |
| `logistics.cargo-list.view.new` | Onay bekleyen | Awaiting approval | Təsdiq gözləyən | |
| `logistics.cargo-list.view.approved` | Onaylanan | Approved | Təsdiqlənən | |
| `logistics.cargo-list.view.rejected` | Reddedilen | Rejected | Rədd edilən | |
| `logistics.cargo-list.view.all-requests` | Tüm talepler | All requests | Bütün sorğular | |
| `logistics.cargo-list.view.open` | Açık sevkiyatlar | Open shipments | Açıq göndərişlər | |
| `logistics.cargo-list.view.pending` | Planlama bekleyen | Awaiting planning | Planlaşdırma gözləyən | |
| `logistics.cargo-list.view.road` | Yolda | On the road | Yolda | |
| `logistics.cargo-list.view.closed` | Kapanan | Closed | Bağlanan | |
| `logistics.cargo-list.view.all-shipments` | Tüm sevkiyatlar | All shipments | Bütün göndərişlər | |
| `logistics.cargo-list.col.customer` | Müşteri | Customer | Müştəri | |
| `logistics.cargo-list.col.route` | Güzergâh | Route | Marşrut | |
| `logistics.cargo-list.col.mode` | Taşıma türü | Transport mode | Daşıma növü | |
| `logistics.cargo-list.col.pickup` | Yükleme | Loading | Yükləmə | |
| `logistics.cargo-list.col.delivery-by` | En geç teslim | Deliver by | Ən gec təhvil | |
| `logistics.cargo-list.col.cargo` | Yük | Cargo | Yük | |
| `logistics.cargo-list.col.weight` | Ağırlık | Weight | Çəki | |
| `logistics.cargo-editor.noun.request` | Taşıma talebi | Transport request | Daşıma sorğusu | |
| `logistics.cargo-editor.noun.shipment` | Sevkiyat | Shipment | Göndəriş | |
| `logistics.cargo-editor.heading-new` | Yeni taşıma talebi | New transport request | Yeni daşıma sorğusu | |
| `logistics.cargo-editor.tabs-label` | {0} formu bölümleri | {0} form sections | {0} formasının bölmələri | |
| `logistics.cargo-editor.customer-placeholder` | Müşteri firma seçin… | Select a customer company… | Müştəri şirkətini seçin… | |
| `logistics.cargo-editor.sender-placeholder` | Boşsa müşteri | The customer if empty | Boşdursa müştəri | |
| `logistics.cargo-editor.receiver-placeholder` | Alıcı firma seçin… | Select a receiver company… | Alıcı şirkətini seçin… | |
| `logistics.cargo-editor.mode-help` | Komple: araç tek müşteriye; parsiyel: araç paylaşılır. Türleri firma ayarlarından yönetebilirsiniz. | Full load: the vehicle serves a single customer; part load: the vehicle is shared. You can manage the types in the company settings. | Tam yük: nəqliyyat vasitəsi tək müştəriyə xidmət edir; hissəli yük: vasitə paylaşılır. Növləri şirkət parametrlərindən idarə edə bilərsiniz. | |
| `logistics.cargo-editor.ref-help` | Müşterinin sipariş ya da yük numarası; aynı referansla ikinci talep açılmaz. | The customer's order or cargo number; a second request cannot be opened with the same reference. | Müştərinin sifariş və ya yük nömrəsi; eyni istinadla ikinci sorğu açılmaz. | |
| `logistics.cargo-editor.cargo-placeholder` | ör. 24 palet ambalajlı gıda, istiflenebilir | e.g. 24 pallets of packaged food, stackable | məs., 24 palet qablaşdırılmış qida, üst-üstə yığıla bilən | |
| `logistics.cargo-editor.locked.request` | Bu talep kapandı (onaylandı, reddedildi ya da iptal edildi); bilgileri değiştirilemez. | This request is closed (approved, rejected or cancelled); its details cannot be changed. | Bu sorğu bağlandı (təsdiqləndi, rədd edildi və ya ləğv edildi); məlumatları dəyişdirilə bilməz. | |
| `logistics.cargo-editor.locked.shipment` | Yüklemesi başlamış ya da kapanmış sevkiyatın yük bilgisi değiştirilemez. | The cargo details of a shipment whose loading has started or that is closed cannot be changed. | Yüklənməsi başlamış və ya bağlanmış göndərişin yük məlumatı dəyişdirilə bilməz. | |
| `logistics.cargo-editor.layout-error` | Form düzeni yüklenemedi; sayfayı yenileyip yeniden deneyin. | The form layout could not be loaded; refresh the page and try again. | Forma düzəni yüklənə bilmədi; səhifəni yeniləyib yenidən cəhd edin. | |
| `logistics.dashboard.title` | Lojistik panosu | Logistics dashboard | Logistika paneli | |
| `logistics.dashboard.subtitle-empty` | Operasyonun bugünkü durumu | Today's operations status | Əməliyyatların bugünkü vəziyyəti | |
| `logistics.dashboard.subtitle` | {0} · talepten teslime operasyonun durumu | {0} · operations status from request to delivery | {0} · sorğudan təhvilə qədər əməliyyatların vəziyyəti | |
| `logistics.dashboard.refresh` | Yenile | Refresh | Yenilə | |
| `logistics.dashboard.trips-link` | Seferler | Trips | Reyslər | |
| `logistics.dashboard.retry` | Tekrar dene | Try again | Yenidən cəhd et | |
| `logistics.dashboard.hero.label` | Bugünün operasyonu | Today's operations | Bugünkü əməliyyatlar | |
| `logistics.dashboard.hero.trips-on-road` | {0} sefer yolda | {0} trips on the road | {0} reys yolda | |
| `logistics.dashboard.hero.trips-note` | {0} hazır · {1} sefer bugün başlıyor | {0} ready · {1} trips starting today | {0} hazır · {1} reys bu gün başlayır | |
| `logistics.dashboard.hero.shipments-on-road` | {0} sevkiyat yolda | {0} shipments on the road | {0} göndəriş yolda | |
| `logistics.dashboard.hero.summary` | Operasyon özeti | Operations summary | Əməliyyat xülasəsi | |
| `logistics.dashboard.hero.deliveries30` | Son 30 günde {0} teslim kaydı | {0} delivery records in the last 30 days | Son 30 gündə {0} təhvil qeydi | |
| `logistics.dashboard.hero.damaged` | {0} hasar işaretli | {0} flagged as damaged | {0} zədə qeyd olunub | |
| `logistics.dashboard.stat.awaiting` | Onay bekleyen talep | Requests awaiting approval | Təsdiq gözləyən sorğu | |
| `logistics.dashboard.stat.pending` | Planlama bekleyen sevkiyat | Shipments awaiting planning | Planlaşdırma gözləyən göndəriş | |
| `logistics.dashboard.stat.late` | Teslim günü geçmiş | Past delivery date | Təhvil günü keçmiş | |
| `logistics.dashboard.kpi.oldest-today` | En eskisi bugün açıldı | The oldest was opened today | Ən köhnəsi bu gün açılıb | |
| `logistics.dashboard.kpi.oldest-days` | En eskisi {0} gündür bekliyor | The oldest has been waiting {0} days | Ən köhnəsi {0} gündür gözləyir | |
| `logistics.dashboard.kpi.no-waiting` | Bekleyen talep yok | No waiting requests | Gözləyən sorğu yoxdur | |
| `logistics.dashboard.kpi.pickup-soon` | {0} tanesinin yüklemesi yarına kadar | {0} of them load by tomorrow | {0} dənəsinin yüklənməsi sabaha qədərdir | |
| `logistics.dashboard.kpi.no-pickup-soon` | Yarına kadar yüklemesi olan yok | None load by tomorrow | Sabaha qədər yüklənən yoxdur | |
| `logistics.dashboard.kpi.trips-on-road` | Yoldaki sefer | Trips on the road | Yoldakı reyslər | |
| `logistics.dashboard.kpi.trips-detail` | {0} hazır · {1} planlanıyor | {0} ready · {1} in planning | {0} hazır · {1} planlaşdırılır | |
| `logistics.dashboard.kpi.success` | Teslim başarısı | Delivery success | Təhvil uğuru | |
| `logistics.dashboard.kpi.no-data` | Veri yok | No data | Məlumat yoxdur | |
| `logistics.dashboard.kpi.success-detail` | 30 gün: {0} teslim · {1} kısmi · {2} başarısız | 30 days: {0} delivered · {1} partial · {2} failed | 30 gün: {0} təhvil · {1} qismən · {2} uğursuz | |
| `logistics.dashboard.active.title` | Yoldaki ve yaklaşan seferler | On-the-road and upcoming trips | Yoldakı və yaxınlaşan reyslər | |
| `logistics.dashboard.active.link` | Seferlere git | Go to trips | Reyslərə keç | |
| `logistics.dashboard.active.empty` | Yolda, hazır ya da bugün-yarın başlayacak sefer yok. | No trips on the road, ready or starting today or tomorrow. | Yolda, hazır və ya bu gün-sabah başlayacaq reys yoxdur. | |
| `logistics.dashboard.active.help` | Çubuk, varış girilen durakların oranıdır; sefer adının üzerine gelince araç ve sıradaki durak görünür. | The bar is the share of stops with a recorded arrival; hover over the trip name to see the vehicle and the next stop. | Zolaq, gəliş daxil edilmiş dayanacaqların nisbətidir; reys adının üzərinə gələndə nəqliyyat vasitəsi və növbəti dayanacaq görünür. | |
| `logistics.dashboard.open.link` | Sevkiyatlara git | Go to shipments | Göndərişlərə keç | |
| `logistics.dashboard.open.empty` | Açık sevkiyat yok. | No open shipments. | Açıq göndəriş yoxdur. | |
| `logistics.dashboard.open.chart` | Açık sevkiyatların duruma göre dağılımı | Open shipments by status | Açıq göndərişlərin statusa görə bölgüsü | |
| `logistics.dashboard.open.caption` | açık sevkiyat | open shipments | açıq göndəriş | |
| `logistics.dashboard.deliveries.title` | Son {0} günün teslimleri | Deliveries of the last {0} days | Son {0} günün təhvilləri | |
| `logistics.dashboard.deliveries.empty` | Bu günlerde teslim kaydı yok. | No delivery records on these days. | Bu günlərdə təhvil qeydi yoxdur. | |
| `logistics.dashboard.deliveries.chart` | Günlere göre teslim edilen ve kısmi teslim edilen sevkiyat | Delivered and partially delivered shipments by day | Günlərə görə təhvil verilən və qismən təhvil verilən göndərişlər | |
| `logistics.dashboard.deliveries.failed` | Son 30 günde {0} teslim başarısız oldu. | {0} deliveries failed in the last 30 days. | Son 30 gündə {0} təhvil uğursuz oldu. | |
| `logistics.dashboard.late.title` | Teslim günü geçenler | Past their delivery date | Təhvil günü keçənlər | |
| `logistics.dashboard.late.all` | {0} sevkiyatın tümü | All {0} shipments | Bütün {0} göndəriş | |
| `logistics.dashboard.late.empty` | En geç teslim günü geçmiş açık sevkiyat yok. | No open shipments past their latest delivery date. | Ən gec təhvil günü keçmiş açıq göndəriş yoxdur. | |
| `logistics.dashboard.late.item` | En geç {0} · {1} | By {0} · {1} | Ən gec {0} · {1} | |
| `logistics.dashboard.late.days` | {0} gün | {0} days | {0} gün | |
| `logistics.dashboard.credentials.title` | Sürücü belgeleri | Driver documents | Sürücü sənədləri | |
| `logistics.dashboard.credentials.link` | Belgelere git | Go to documents | Sənədlərə keç | |
| `logistics.dashboard.credentials.empty` | Önümüzdeki 30 günde süresi dolan sürücü belgesi yok. | No driver documents expire in the next 30 days. | Növbəti 30 gündə müddəti bitən sürücü sənədi yoxdur. | |
| `logistics.dashboard.credentials.summary` | {0} belgenin süresi dolmuş · {1} belge 30 gün içinde doluyor | {0} documents have expired · {1} documents expire within 30 days | {0} sənədin müddəti bitib · {1} sənədin müddəti 30 gün ərzində bitir | |
| `logistics.dashboard.credentials.expired` | Süresi doldu | Expired | Müddəti bitdi | |
| `logistics.dashboard.trip.no-vehicle` | Araç seçilmedi | No vehicle selected | Nəqliyyat vasitəsi seçilməyib | |
| `logistics.dashboard.trip.next-stop` | sıradaki durak: {0} | next stop: {0} | növbəti dayanacaq: {0} | |
| `logistics.dashboard.trip.all-arrived` | bütün duraklara varıldı | all stops reached | bütün dayanacaqlara çatılıb | |
| `logistics.dashboard.trip.no-stops` | durak yok | no stops | dayanacaq yoxdur | |
| `logistics.route-map.title` | Güzergâh haritası | Route map | Marşrut xəritəsi | |
| `logistics.route-map.view-label` | Harita görünümü | Map view | Xəritə görünüşü | |
| `logistics.route-map.view.auto` | Otomatik | Automatic | Avtomatik | |
| `logistics.route-map.view.tr` | Türkiye | Turkey | Türkiyə | |
| `logistics.route-map.view.europe` | Avrupa | Europe | Avropa | |
| `logistics.route-map.view.world` | Dünya | World | Dünya | |
| `logistics.route-map.failed` | Harita yüklenemedi. | The map could not be loaded. | Xəritə yüklənə bilmədi. | |
| `logistics.route-map.loading` | Harita yükleniyor… | Loading the map… | Xəritə yüklənir… | |
| `logistics.route-map.approx` | {0}: şehir katalogda yok, ülkenin yaklaşık merkezi | {0}: city not in the catalog, approximate center of the country | {0}: şəhər kataloqda yoxdur, ölkənin təxmini mərkəzi | |
| `logistics.route-map.legend` | Güzergâhlar | Routes | Marşrutlar | |
| `logistics.route-map.unmapped` | Haritada gösterilemeyen güzergâh: {0} (şehir adı yer kataloğunda yok). | Routes that cannot be shown on the map: {0} (the city name is not in the place catalog). | Xəritədə göstərilə bilməyən marşrut: {0} (şəhər adı yer kataloqunda yoxdur). | |
| `logistics.route-map.none` | Yolda ya da planlı sevkiyat olmadığı için çizilecek güzergâh yok. | There is no route to draw because there are no shipments on the road or planned. | Yolda və ya planlı göndəriş olmadığı üçün çəkiləcək marşrut yoxdur. | |
| `logistics.route-map.subtitle-empty` | Etkin sevkiyatların yükleme ve teslim şehirleri | Loading and delivery cities of active shipments | Aktiv göndərişlərin yükləmə və təhvil şəhərləri | |
| `logistics.route-map.subtitle` | {0} etkin sevkiyat · {1} güzergâh | {0} active shipments · {1} routes | {0} aktiv göndəriş · {1} marşrut | |
| `logistics.route-map.subtitle-international` | uluslararası açık sevkiyat: {0} | open international shipments: {0} | beynəlxalq açıq göndəriş: {0} | |
| `logistics.route-map.desc-empty` | Güzergâh haritası, çizilecek güzergâh yok | Route map, no route to draw | Marşrut xəritəsi, çəkiləcək marşrut yoxdur | |
| `logistics.route-map.desc` | Güzergâh haritası: {0} | Route map: {0} | Marşrut xəritəsi: {0} | |
| `logistics.route-map.desc-item` | {0} {1} {2} sevkiyat | {0} {1} {2} shipments | {0} {1} {2} göndəriş | |
