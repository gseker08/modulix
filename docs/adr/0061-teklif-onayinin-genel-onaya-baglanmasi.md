# ADR-0061: Teklif (indirim) onayının genel onay servisine bağlanması

- **Durum:** Kabul edildi, dilim 1 uygulandı (2 Aralık 2026). Dilim 2 ve 3 karar bekliyor (aşağıda "Sonraki dilimler").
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

### Sonraki dilimler (karar bekliyor)

- **Dilim 2: indirim yüzdesiyle otomatik talep.** Genel sürecin eşiği yalnızca tutardır. İndirim yüzdesine göre otomatik talep açmak için teklif otomasyon kayıt türü olur ve "indirim yüzdesi" alanı koşulda kullanılabilir hâle gelir (kural: "teklif güncellenince, indirim % > X ise onaya gönder"). Yüzde bugün kaydedilmiyor (liste toplamı ve indirim toplamından türüyor); koşulda sorgulanabilmesi için **kalıcı bir sütun ve migration** gerekir. Sahip onayı beklenir.
- **Dilim 3: CRM kurallarının emekliye ayrılması.** Firma tercih ettiğinde `QuoteApprovalRule` satırları genel süreç tanımlarına çevrilir, teklif onay merkezi genel onay merkezine yönlendirilir, `QuoteApprovalDelegation` genel vekâlete taşınır. Veri taşıması ve eski uçların kaldırılması geri alınamaz adımlar içerdiği için ayrıca onay istenir.

## Sonuçlar

- Firma bugün teklif sunumunu kişi ya da rol onaycılı, eskalasyonlu, bildirimli bir genel sürece bağlayabilir; talepler genel onay merkezinde (`/onaylar`) görünür.
- İki sistem birlikte tanımlanabildiği için ayar ekranında açıklama gerekir: teklif kuralları ekranı genel sürece bağlantı vermez (dilim 3'e kadar).
- `IRecordApprovalInvalidation` başka modüllerin alt kayıtla değişen tutarlarında da (sipariş kalemi, masraf satırı) aynı sorunu çözmek için kullanılabilir.

## Testler (dilim 1)

`QuoteApprovalGateTests` (SQL Server): mutlu yol (bağlı süreçte sunum reddedilir, talep açılır, onaylanınca sunulur), hata (onaydan sonra kalem eklenince onay `Invalidated` olur, sunum yine reddedilir), tenant izolasyonu (A'nın süreci B'nin teklifini engellemez, B A'nın teklifinin onay görünümünü okuyamaz), yetki (`core.approvals.request` izni olmayan talep açamaz, kapı kapalı kalır). Mevcut `ApprovalGateTests` (fırsat) değişmeden geçer.
