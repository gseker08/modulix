# ADR-0061: Teklif (indirim) onayının genel onay servisine bağlanması

- **Durum:** Kabul edildi; dilim 1 ve dilim 2 uygulandı (2 Aralık 2026; sahip dilim 2 migration'ını aynı gün onayladı). Dilim 3 karar bekliyor (aşağıda "Sonraki dilimler").
- **Kaynak:** `docs/oncelikli-isler.md` A-12 ("indirim onayının genel onay servisine bağlanması"); [ADR-0018](0018-urun-hizmet-fiyat-yonetimi.md) "Onay kuyruğu"; [ADR-0019](0019-teklif-yonetimi.md) iç onay; [ADR-0027](0027-kural-ve-is-akisi-altyapisi.md) Dilim 4a–4c-3 (genel onay, kayda bağlı onay, onay kapısı). Sahip 2 Aralık 2026'da A-12 bağlarından önce bunun yapılmasını seçti.

## Bağlam

İki onay sistemi yan yana duruyor:

1. **CRM teklif onayı (ADR-0019):** `QuoteApprovalRule` (indirim yüzdesi ve genel toplam eşiği, çok adım, adlı onaylayan), `QuoteApprovalDelegation`, teklif üzerindeki `ApprovalStatus`. Onay merkezi CRM'in kendi ekranıdır (`crm/teklif-onaylari`).
2. **Genel onay (ADR-0027):** firma süreç tanımlar (kişi ya da rol adımları, tutar eşiği, süre, eskalasyon, vekâlet, uygulama içi bildirim), kayda bağlı talep açılır, `IApprovalGate` ile modül işlemi onaya bağlanır. Fırsatın "kazanıldı" işlemi bugün bu yolla bağlanabiliyor.

Teklif genel onaya hiç bağlanamıyordu: eskalasyon, genel vekâlet, rol onaycısı ve tek onay merkezi teklif için yoktu.

## Karar

Teklifin onayı **aşamalı** olarak genel onaya taşınır. Mevcut CRM kuralları bir anda kaldırılmaz; firma genel süreci seçtiğinde iki sistem bir süre birlikte çalışır.

### Dilim 1 (uygulandı): teklif genel onaya bağlanabilir, migration yok

- **Onay hedefi:** CRM `crm.quote` kayıt türünü `IModule.ApprovalTargets` ile beyan eder: etiket `title`, tutar `grossTotal`, para birimi `currency`, işlem `present` ("Müşteriye sunma").
- **Kapı:** `QuoteWorkflow.PresentAsync`, CRM'in kendi kural denetiminden sonra `IApprovalGate.BlockReasonAsync(teklif, "present")` sorar. Firma sunmayı bir sürece bağladıysa onaylanmamış teklif 422 ile reddedilir; bağlamadıysa davranış değişmez. CRM'in kendi onay kuralları ayrıca geçerlidir (ikisi birden tanımlıysa ikisi de sağlanmalıdır).
- **Kalem değişikliği onayı bozar:** teklifin genel toplamı kalem deposunda yeniden hesaplanır ve teklif kaydının olayına girmez; bu yüzden genel onayın "tutar değişince geçersizleşir" kuralı kalem değişikliğini görmüyordu (dilim testinde yakalandı). Çözüm: Core.Contracts'a `IRecordApprovalInvalidation` eklendi (`Approvals` ad alanı, yeni ad alanı yok); Infrastructure'daki `ApprovalService` uygular. CRM `QuoteLineApprovalSubscriber` (`crm.quote-line-approval`) kalemin oluşturma, güncelleme ve silme olayında teklifin `grossTotal` alanı değişmiş gibi bildirir. Teklif başlığındaki belge indirimi teklif kaydının olayına zaten girdiği için mevcut abone yakalar.
- **Arayüz:** teklif ayrıntısına `RecordApprovalPanel` eklendi. Firma teklif için süreç tanımlamadıysa panel hiç çizilmez.
- **Değişmeyenler:** `QuoteApprovalRule`, `QuoteApprovalDelegation`, `crm/teklif-onaylari`, teklifin `ApprovalStatus` alanı. Şema değişmedi.

### Dilim 2 (uygulandı): indirim yüzdesiyle otomatik talep

- **Kalıcı sütun:** `crm.Quotes.DiscountPercent` (`decimal(5,2)`), `ListTotal` ve `DiscountTotal`'dan hesaplanan **hesaplanmış sütundur** (kalıcı değil: `PERSISTED` tablonun tamamını yeniden yazar ve paylaşımlı veritabanında bütün firmaları kilitlerdi; kalıcı olmayan sütun yalnızca şemayı değiştirir, okumada hesaplanır): toplam indirim / liste toplamı × 100, 2 haneye yuvarlanır, 0-100 aralığına sıkıştırılır (`QuoteDiscount.PercentSql`). Hesaplanan sütun seçildi çünkü tek paylaşımlı veritabanında migration'dan veri doldurma RLS altında satır göremez; sütun eski tekliflerde de doğrudan dolu gelir. Bellekte aynı formül `QuoteDiscount.Percent` ile `QuoteTotals` içinde yazılır (kayıt olayı ve yanıt aynı değeri taşır; veritabanı yazılan değeri yok sayar). Onay genel toplama bağlıdır: genel toplam değişmeden yalnızca indirim oranı değişirse (liste fiyatı ve indirim birlikte artarsa) verilmiş onay bozulmaz. Kayıt alanı `discountPercent` sistem alanıdır, istemci yazamaz. Migration geriye uyumludur (eski kod sütunu bilmez, INSERT'ler etkilenmez); `Down` sütunu düşürür ve veri kaybı yoktur (değer yeniden hesaplanabilir).
- **Kural kayıt türü:** CRM `crm.quote`'u kural altyapısına beyan eder (`QuotesRead`; etiket `title`, sorumlu `ownerId`; tarama kaynağı yok, zamanlanmış tetikleyici doğrulayıcıda reddedilir). Alanlar: başlık, durum, sorumlu, genel toplam (para), indirim (%). Olaylar: teklif oluşturuldu, güncellendi ve **teklif toplamı değişti**.
- **"Teklif toplamı değişti" iş olayı (`crm.quote.totals-changed`):** kalem değişikliği teklif kaydının olayına girmediği için "teklif güncellendi" indirim kuralını tetikleyemezdi. Dilim 1'in kalem abonesi (`QuoteLineApprovalSubscriber`) önce onayı geçersiz kılar, sonra teklifi boru hattından okuyup olayı yayınlar; ikinci abonelik (`crm.quote-totals`) başlık güncellemesinde fark `grossTotal` ya da `discountPercent` içeriyorsa aynısını yapar. Önce geçersiz kılma şarttır: "Onaya gönder" aksiyonu bekleyen talep varken ikincisini açmaz. Yalnızca ad, sıra, açıklama gibi toplamı değiştirmeyen kalem alanları değiştiyse ne geçersiz kılma ne olay olur.
- **Tutar karşılaştırması (genel onay, inceleme bulgusu):** geçersiz kılma olay aboneliğinde sonradan çalıştığı için iki boşluk vardı: (1) onaylı teklife kalem eklenip olay işlenmeden sunulabiliyordu; (2) bir kaydetmenin ürettiği birkaç kalem olayı aynı talebi tekrar tekrar bozabiliyordu. `ApprovalService` artık iki yerde kaydın güncel tutarını ve para birimini talebin bağlı olduğu değerle karşılaştırır: `BlockReasonAsync` onaylı talepte tutar değiştiyse kapıyı hemen kapatır; `InvalidateForRecordAsync` tutarı aynı kalan talebi bozmaz. Tutar okunamıyorsa (alan gizli) eski davranış sürer. Bu davranış fırsat onayı için de geçerlidir.
- **Örnek kural:** tetikleyici "Teklif toplamı değişti", koşul `crm.quote.discountPercent > 10`, aksiyon "Onaya gönder" (teklife bağlı süreç). Onaydan sonra indirim değişirse onay geçersizleşir ve kural yeni talep açar.

### Sonraki dilimler (karar bekliyor)

- **Dilim 3: CRM kurallarının emekliye ayrılması.** Firma tercih ettiğinde `QuoteApprovalRule` satırları genel süreç tanımlarına çevrilir, teklif onay merkezi genel onay merkezine yönlendirilir, `QuoteApprovalDelegation` genel vekâlete taşınır. Veri taşıması ve eski uçların kaldırılması geri alınamaz adımlar içerdiği için ayrıca onay istenir.

## Sonuçlar

- Firma bugün teklif sunumunu kişi ya da rol onaycılı, eskalasyonlu, bildirimli bir genel sürece bağlayabilir; talepler genel onay merkezinde (`/onaylar`) görünür.
- İki sistem birlikte tanımlanabildiği için ayar ekranında açıklama gerekir: teklif kuralları ekranı genel sürece bağlantı vermez (dilim 3'e kadar).
- `IRecordApprovalInvalidation` başka modüllerin alt kayıtla değişen tutarlarında da (sipariş kalemi, masraf satırı) aynı sorunu çözmek için kullanılabilir.

## Testler (dilim 2)

`QuoteDiscountApprovalTests` (SQL Server): mutlu yol (%20 indirim tek talep açar, tutar ve talep sahibi kayıttan; %5 açmaz; bekleyen talep varken ikincisi açılmaz; hesaplanan sütun bellekteki değerle aynı), hata (istemcinin yazdığı yüzde yok sayılır; onaydan sonra indirim artınca onay `Invalidated`, kural yeni talep açar), tenant izolasyonu (A'nın kuralı B'nin teklifine talep açmaz), yetki (teklif okuma izni olmayan indirim kuralı yayınlayamaz). Birim: `QuoteDiscountTests` (yuvarlama ve sınırlar).

## Testler (dilim 1)

`QuoteApprovalGateTests` (SQL Server): mutlu yol (bağlı süreçte sunum reddedilir, talep açılır, onaylanınca sunulur), hata (onaydan sonra kalem eklenince onay `Invalidated` olur, sunum yine reddedilir), tenant izolasyonu (A'nın süreci B'nin teklifini engellemez, B A'nın teklifinin onay görünümünü okuyamaz), yetki (`core.approvals.request` izni olmayan talep açamaz, kapı kapalı kalır). Mevcut `ApprovalGateTests` (fırsat) değişmeden geçer.
