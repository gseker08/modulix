# ADR-0073: Platform sistem duyuruları

- **Durum:** Kabul edildi, 22 Aralık 2026.
- **Bağlam:** Platform ekibinin firmalara bakım, kesinti, sürüm ve bilgi duyurusu iletmesi gerekiyor. İK "Duyurular"ı firma içidir; bu ayrı bir kavramdır ("Sistem duyurusu", kodda `SystemAnnouncement`).

## Kararlar

- **K1 Üç tablo:** `platform.SystemAnnouncements` (global içerik), `platform.SystemAnnouncementTargets` (`AnnouncementId`, `TenantId`; firma dışa aktarma/silme kapsamında) ve `core.SystemAnnouncementReads` (üye başına okundu/kapatıldı; `ITenantEntity` + `ICompanyShared`, RLS, `Memberships`'e bileşik yabancı anahtar). Zil bildirimine (`core.Notifications`) yazılmaz.
- **K2 Hedef tek yerden çözülür:** içerik tabloları RLS dışıdır; firmaya görünürlük yalnızca `SystemAnnouncementVisibility` ile hesaplanır (yayında, başlamış; bütün firmalar, seçili firmalar ya da modülü açık firmalar). Modül hedefi okuma anında değerlendirilir (ek süre ve salt okunur dahil); çekirdek hedef olamaz. Boş "seçili" hedef "bütün"e dönüşmez. Firma yanıtlarında hedef bilgisi yoktur.
- **K3 Durumlar:** Taslak, Yayında, Geri çekildi. Yayınlananın başlık, metin, tür, bitiş, bant ve kapatılabilirliği düzenlenir; hedef, kimler görsün, başlangıç ve e-posta kilitlidir. Yayınlanan silinmez, geri çekilir. Eski sürümle kayıt 409.
- **K4 Yetki:** platform yazma Operasyon rolündedir, okuma her platform rolüne açıktır. Firmada liste, ayrıntı ve "tümünü okundu say" yönetim izinlerinden birini ister (yeni izin yok). Bant, tek okundu ve kapatma her üyeye açıktır: yalnız kendi satırı, yalnız görebildiği duyuru (yoksa 404). Destek oturumu satır yazmaz. "Kimler görsün" yalnız bandı sınırlar.
- **K5 E-posta:** isteğe bağlıdır ve "Yayınla" isteğinde bir kez, ayrı iş olmadan kuyruğa yazılır. Alıcı, erişime açık (`TenantStatusRules.Operational`) hedef firmaların etkin "Yönetici"leridir; kişi başına tek e-posta. Alıcılar firma kapsamlarında yalnız okunur; e-postalar, yayın durumu ve denetim kaydı tek `SaveChanges` ile yazılır (`IEmailQueue` tek tek kaydettiği için kullanılmaz).

## Kabul edilen risk

Firma sayısı büyüdükçe "Yayınla" isteği firma başına sorgu yaptığı için yavaşlar. Gerekirse e-posta üretimi bir arka plan işine taşınır; `EmailQueuedAt` bunun için ayrıdır.
