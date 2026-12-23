# ADR-0074: Sistem işleri (iş geçmişi, duraklatma, bekleyen işler)

- **Durum:** Kabul edildi, 23 Aralık 2026.
- **Bağlam:** Firma yöneticisi arka planda çalışan zamanlanmış modül işlerini görmek, duraklatmak ve geçmişini incelemek istiyor (Dynamics "Sistem işleri" karşılığı). İşler `IModuleJob` ile bildirilir ve host'taki tek zamanlayıcı (`ModuleJobRunner`) tarafından çalıştırılır (ADR-0046).

## Kararlar

- **K1 İki tablo:** `core.JobRuns` (çalışma geçmişi) ve `core.JobStates` (iş başına duraklatma ve son durum), ikisi de tenant tablosudur (`ITenantEntity`, RLS). Duraklatma firma başınadır; platform düzeyindeki kapatma (`Jobs:<anahtar>:Enabled`) ayrıdır ve ekranda "Platformda kapalı" görünür.
- **K2 Geçmiş sıkıştırılır (`JobHistoryRules.Decide`):** boş geçen başarılı turlar satır yazmaz; yalnız Başarısız, iş yapan (`ProcessedCount`/özet), durum değiştiren ve elle çalıştırılan turlar satır olur. Durum satırı dakikada en çok bir kez yoklama günceller; iş yapan tur satırları 30 sn'de bir ile sınırlanır (`BusyRowInterval`). Hata metni sabit kodlardan üretilir, istisna iletisi ya da özet yazılmaz.
- **K3 Duraklatma sırası:** lisans denetiminden sonra, kilit alınmadan önce bakılır; duraklatılan iş `Paused` olarak kaydedilir. Duraklatılamayan işler `NotPausable` ile işaretlenir (geçmiş temizleme işi). Kayıt, kilit bırakıldıktan sonra yeni kapsamda yazılır; kayıt hatası işi etkilemez.
- **K4 Şimdi çalıştır:** yalnız `core.jobs.manage`; iş başına 60 sn'de 1, firma başına 5 dk'da 10 elle çalıştırma (sayım veritabanından). 30 sn içinde bitmezse 202. Yarış penceresi kodda belgelidir.
- **K5 Yetki:** okuma `core.jobs.read` ya da `core.jobs.manage`, yazma `core.jobs.manage` (`core.settings.manage` sahiplerine verilir). Denetim kayıtları iptalden etkilenmez (`CancellationToken.None`).
- **K6 Saklama:** geçmiş 30 gün; `core.job-history-cleanup` işi siler. Ekrandaki "Geçmişi temizle" iş durumunu ve duraklatmayı korur.
- **K7 Bekleyen işler:** `IPendingWorkProvider` (`Core.Contracts.Modules`) ile modüller sayı ve en eski zamanı bildirir; `PendingWorkAggregator` kapalı modülü atlar, hatalı sağlayıcıyı yutar. Sekme salt okunurdur; durdurma/iptal sahibi ekranda kendi iziniyle yapılır. Uç yalnız jobs izni istediği için başka alanların yalnız sayısı görünür (kayıt verisi yok); bilinçli karardır.

## Kapsam dışı

Zamanlayıcı dışındaki işçiler (rapor, onay, otomasyon, dosya temizliği, içe aktarma, e-posta ve olay dağıtımı) geçmişe yazmaz.
