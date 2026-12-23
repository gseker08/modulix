# ADR-0075: Okuma denetimi ve başarılı giriş kaydı anahtarı

- **Durum:** Kabul edildi, 23 Aralık 2026.
- **Bağlam:** Denetim kaydı yazmaları tutuyor, bir kaydı kimin gördüğünü tutmuyor. Firmalar bunu hassas kayıt türlerinde istiyor; her okumayı yazmak ise hacim ve gürültü üretir. Başarılı giriş satırları da bazı firmalar için gürültüdür.

## Kararlar

- **K1 Tür bazında, varsayılan kapalı:** modül başına `<modül>.audit.viewed` ayarı (virgülle ayrılmış kayıt türü anahtarları). Ayar tanımını katalog, okuma denetimine girebilen kayıt türü olan her modül için üretir; modül dosyaları yazmaz. Kural `ReadAuditRules`'tadır ve iki yazma yolunda (`PUT /api/settings`, genel kayıt ucu) uygulanır. Yeni tablo ve migration yoktur.
  - Çekirdekte (`core.audit.viewed`) yalnız ortak ana veri türleri girer: `core.party`, `core.person`, `core.partyrelationship`, `core.place`. Rol, ayar, ekip gibi yönetim türleri girmez. Modül uzantı kaydı (ör. `crm.company`) okunurken ortak kayıt için ayrı satır yazılmaz.
  - Yazılan değer kanoniktir (sıralı, virgülle). Kayıtlı değerde de duran, katalogdan kalkmış anahtar yazarken sessizce ayıklanır; kayıtlı değerde olmayan tanınmayan anahtar reddedilir.
- **K2 Okuma kaydı boru hattında değildir:** `IRecordPipeline.GetAsync` yetki, lookup, onay, otomasyon ve içe aktarma için de çağrılır. Kayıt yalnız kaydı kullanıcıya veren uçlarda `.AuditsRecordView(...)` ile (200 yanıtında) ve MCP `get_record` aracında `IRecordViewAudit` ile yazılır. Kimliğiyle tek kayıt veren her modül ucunun bunu taşıdığını mimari testi denetler. İstemciden "sayma" işareti kabul edilmez.
- **K3 Tekilleştirme:** aynı firma, üye, kayıt ve kaynak için 15 dakikada bir satır; yazmadan önce mevcut `(TenantId, EntityKey, RecordId, OccurredAt)` dizininden sorulur. Eşzamanlı çift satır kabul edilir. Kaynak ayrıdır: arayüz okumasından sonraki yapay zekâ okuması ayrı satırdır.
- **K4 Hata okumayı bozmaz:** satır ayrı kapsamda yazılır; yazılamazsa hata günlüğe düşer ve kayıt yine gösterilir.
- **K5 `Viewed` değişiklik değildir:** kayıt geçmişinde gösterilmez, kayıt adı çözümünde okunmaz, içe aktarma geri alınırken "sonradan değişti" sayılmaz.
- **K6 Başarılı giriş anahtarı:** `core.audit.sign-ins` (varsayılan Evet) yalnız `SignedIn` satırını kapatır. Destek erişimiyle giriş ve diğer oturum olayları her zaman yazılır. Denetimin kendisi kapatılamaz; günlük silme yoktur.

## Kabul edilen riskler ve açık noktalar

- İlişkili kayıt çekimleri de "Görüntüledi" sayılır (veri istemciye verilmiştir).
- Açık türlerde satır hacmi artar; `core.settings.manage` sahibi başarılı giriş kaydını kapatabilir (ayar değişikliği denetlenir).
- Çalışan izleme boyutunun KVKK hukuk değerlendirmesi yapılmamıştır.
- Çekirdeğin yönetim kayıt türleri, dosya/PDF indirme, birleştirilen kayıt ve alt kaynak uçları kapsam dışıdır.
- Önceki sunucu sürümüne dönülürse `Viewed` satırları "23" görünür ve içe aktarma geri alınırken değişiklik sayılır.
