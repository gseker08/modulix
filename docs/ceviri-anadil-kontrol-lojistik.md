# Çeviri anadil kontrolü: Lojistik masraf ekranları (ADR-0034, aşama 4)

Bu belge, Lojistik ekranlarının (Masraflar listesi, "Başka sefere aktar" paneli, sefer masraf paneli, teslim kanıtı paneli) sözlüğe taşınmasıyla eklenen **İngilizce (en)** ve **Azerice (az)** metinleri anadili konuşan bir gözden geçiren için toplar. Türkçe (tr) metinler kaynaktır; en/az metinleri taslaktır. Nasıl gözden geçirileceği için [ceviri-anadil-kontrol-e8.md](ceviri-anadil-kontrol-e8.md) belgesine bakın (yer tutucular `{0}`, `{1}` aynı sayıda kalır; anahtar adları değişmez). Lojistik'in kalan ekranları taşındıkça aynı belgeye eklenir.

Toplam 82 anahtar (24a: masraf listesi ve aktarma paneli; 24b: sefer masraf paneli ve teslim kanıtı).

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
