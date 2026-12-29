# ADR-0066: E-posta şablonları (dilim d1a, sunucu)

- **Durum:** Kabul edildi, 11 Aralık 2026 (Dilim d1a bu belgeyle birlikte teslim edilir; arayüz ve imza dilim d1b).
- **Karar:** Firma, kayıt alanlarıyla doldurulan çok dilli e-posta şablonları tanımlar. Alan kataloğu yeni bir mekanizma olmaz, Otomasyon alan kataloğu (ADR-0027) yeniden kullanılır; görünürlük kapsama bağlıdır; HTML gövde kendi temizleyicimizle arındırılır.

## Seçenekler

| Seçenek | Artı | Eksi |
| --- | --- | --- |
| Yeni alan kataloğu | Şablona özel alan adları | İkinci bir katalog; modül beyanı ve izin kuralları çoğalır |
| **Otomasyon alan kataloğunu yeniden kullan (seçildi)** | Modüllerin beyanı, okuma izni ve hassas alan kuralları tek yerde; yeni modül ek iş yapmadan şablona açılır | Kayıt türleri otomasyonun beyan ettikleriyle sınırlı |
| HTML temizleme için NuGet paketi | Olgun, geniş kapsam | Yeni paket yasak (CI açık denetimi, on-prem tek imaj); yüzey küçük |
| **Kendi HTML temizleyicimiz (seçildi)** | Paket yok; izinli etiket/öznitelik listesi küçük ve testle sabit | Bakımı bizde; liste dışı her şey atılır |

## Karar

- **Veri:** `core.EmailTemplates` ve `core.EmailTemplateTexts` (tenant tablosu, RLS, `ICompanyShared`). Dil başına bir metin (tr, en, az); en az bir dilde konu ve gövde. Sürüm alanıyla eşzamanlılık (eski sürüm 409). Kapsam içinde ad benzersizdir (`NameKey`: kırpılmış, boşlukları teke inmiş, büyük/küçük harfe ve Türkçe noktalı/noktasız I farkına duyarsız).
- **Alanlar:** `{{alan.<ad>}}` yalnızca şablonun kayıt türünün (`entityKey`) Otomasyon alan kataloğundaki alanlarından olabilir; kayıt türü yoksa yalnızca `{{gonderen.ad}}`, `{{gonderen.eposta}}`, `{{gonderen.imza}}`. Bilinmeyen alan kayıtta 400. Katalog ve kayıt türü yalnızca kullanıcının modülü açık ve okuma izni olduğu türlerle sınırlıdır.
- **Kapsam görünürlüğü** sorguda uygulanır: `Organization` herkese, `Team` ekip üyelerine (ve `core.templates.manage` sahiplerine), `Personal` yalnızca sahibine (yönetici dahil başkası göremez). Görünmeyen şablon 404'tür, varlığı sızmaz. Kuruluş ve ekip şablonunu yazmak `core.templates.manage`, kişisel şablonu yönetmek `core.templates.read` ister; kapsama göre denetim serviste yapılır (`PermissionCheckedInService`).
- **Doldurma:** kayıt, çağıranın kayıt izni ve alan görünürlüğü altında okunur (göremediği kayıt 404). Gövdede değerler `HtmlEncode` ile kodlanır ve sonuç yeniden temizlenir; konuda değer düz metindir, satır sonu atılır (başlık enjeksiyonu yok). Boş ya da bulunamayan değer boş metindir. Dil: istenen, firma varsayılanı, `tr`, ilk dolu dil.
- **HTML temizleme:** izinli etiket/öznitelik listesi dışındaki her şey atılır; `script`, `style`, `iframe`, `object`, `embed`, `svg` içeriğiyle birlikte düşer; olay öznitelikleri, `style` özniteliği, yorumlar ve `http`, `https`, `mailto`, `tel` dışındaki adresler (`javascript:`, `data:`) kaldırılır. Temizleme hem kayıtta hem doldurmadan sonra çalışır.
- **Deneme e-postası yazma sayılır:** `POST /{id}/test-email` e-posta kuyruğuna satır yazar; salt okunur lisansta ve destek erişiminde çalışmaz, alıcı her zaman çağıranın kendi adresidir (istekten adres alınmaz), kullanıcı başına saatte 5 ile sınırlıdır (kuyruk satırının `Reference` değeri `core.template-test:<kullanıcı>:<şablon>`). Önizleme yazmaz, yolu `/preview` ile biter.
- **Denetim:** oluşturma, değiştirme ve silme `core.email-template` kaydına yazılır; konu ve gövde kayda girmez.
- **İmzalar (dilim d1b):** `core.EmailSignatures` (tenant tablosu, RLS, `ICompanyShared`): `Kind` Organization (firmada tek; filtreli benzersiz dizin) ya da User (kullanıcı başına en çok 10; kullanıcı başına tek `IsDefault`, filtreli benzersiz dizin). Yeni varsayılan aynı işlemde eskisini kaldırır; eşzamanlı ihlal 409. `core.signatures.manage` kuruluş imzasını ve ayarı yönetir; kendi imzası `core.templates.read`, etkin üyelik ve `core.signatures.user-enabled` ayarı ister (kapalıyken yazma 403, kayıtlar saklanır ama kullanılmaz). `ITemplateSignatureProvider`: kullanıcının varsayılanı (ayar açıksa), yoksa kuruluş imzası; `{{gonderen.ad|eposta}}` kodlanarak doldurulur, sonuç temizlenir. Denetim kaydı `core.email-signature`, gövdesiz.
- **d1a inceleme bulguları (d1b'de kapatıldı):** deneme e-postası denetim kaydına yazılır; hız sınırı sayımı ile kuyruğa yazma arasındaki yarış belgelenmiş kabuldür (alıcı yalnızca çağıran, kilit çok örnekte güvence vermez); konudaki tüm denetim ve satır ayırıcı karakterler (`\p{Cc}`, `\p{Zl}`, `\p{Zp}`) boşluğa çevrilir; ölü `EmailTemplate.Touch` kaldırıldı; şablon sınırı firma geneli sayılır (kişisel dahil), eşzamanlı oluşturmada birkaç şablon aşabilir (kabul).

## Sonuçlar

- Yeni bir modülün kayıt türü otomasyona beyan edilince şablonlarda da kullanılabilir.
- Temizleyici listesi testlerle sabittir; yeni etiket eklemek bilinçli bir karardır.
- Firma başına en çok 500 şablon; gövde en çok 100.000 karakter, konu en çok 300.

## Testler

`tests/Modulix.Core.Tests/Templates` (kurallar, temizleyici, doldurucu) ve `tests/Modulix.IntegrationTests/EmailTemplateTests.cs` (CRUD, doğrulama, 409, tenant izolasyonu, kapsam, yetki, kaydı göremeyen kullanıcı, deneme e-postası kuyruğu, gövdesiz denetim).

## Dilim d2: kullanım

PR-A (listeden etkinleştirme ve sahip değiştirme; migration ve yeni izin yok):

- `POST /{id}/activate` ve `/{id}/deactivate` yalnızca durumu değiştirir; devre dışı şablon Taslak'tır. Zaten istenen durumdaysa sürüm denetlenmeden 200 döner, sürüm ve denetim kaydı değişmez.
- `PUT /{id}/owner` sahibi firmanın etkin üyesine devreder (pasif, destek ve başka firmanın üyesi 400). Yazma kuralı şablonun yazma kuralıdır: kuruluş ve ekip `core.templates.manage` (sahiplik bilgi amaçlıdır), kişisel yalnızca sahibi; destek erişimi 403.
- Kişisel devirde yeni sahibin `core.templates.read` izni şarttır ve adı yeni sahipte boş olmalıdır (409). Devreden artık göremediği için yanıt 204'tür; yönetici başkasının kişisel şablonunu göremez ve atayamaz.
- Denetim özetine `ownerUserId` eklendi.

PR-B (teklif gönderimi ve destek yanıtında kullanım; migration ve yeni izin yok):

- Modüller şablonu `IEmailComposer` (`Modulix.Core.Contracts.Notifications`) ile kullanır. Composer yalnız denetler: `core.templates.read`, görünürlük (görünmeyen 404), Etkin durum, kayıt türü (boş ya da eşleşen), tek satır konu (en çok 300), temizlenmiş ve boş olmayan gövde (en çok 100.000), doldurulmamış `{{...}}` kalmaması. Yeniden doldurmaz ve imza eklemez.
- Doldurma ve imza seçimi önizlemededir: `POST /{id}/preview` isteğinde `signatureId` (yalnız kendi imzası, ayar açıksa, ya da kuruluş imzası; diğeri 404) ve `withoutSignature`; yanıtta düz metin karşılığı `bodyText`. Tarih alanları e-postaya `gg.aa.yyyy` yazılır.
- Teklif: şablon alanları isteğe bağlıdır; verilmezse standart e-posta değişmez. Şablonlu gönderimde içerik bağlantıdan önce denetlenir (reddedilirse belge ve bağlantı oluşmaz); sunucu gövdenin sonuna seçilen dilde bağlantı, geçerlilik ve alt bilgiyi ekler. Paylaşım belirteci önizlemeye ve tarihçeye girmez. Teklif tarihçe notuna (`ShareLinkCreated`) şablon kimliği ve dil yazılır; konu ve gövde yazılmaz.
- `crm.quote` alan kataloğuna teklif no, müşteri adı (sunumda sabitlenen) ve geçerlilik tarihi eklendi. Teklifin zamanlanmış tarama kaynağı olmadığı için tarihe bağlı tetikleyici açılmaz.
- Tarih alanları bütün şablonlarda (önizleme ve deneme e-postası dahil) okunur yazılır: tarih alanı `gg.aa.yyyy`, tarih-saat alanı `gg.aa.yyyy ss:dd` (değerin kendi ofsetiyle, saat dilimi çevrilmez). Önceden ham ISO metni basılıyordu.
- Destek yanıtı: sunucu değişmez; arayüz yalnız genel şablonları listeler (PR-C ile talebe bağlı olanlar da), doldurulmuş düz metni (imza dahil, konu olmadan) yanıtın sonuna ekler; başka şablon seçilince önceki şablonun metni (kullanıcı değiştirmediyse) yenisiyle yer değiştirir, yazılan ya da düzenlenen metin silinmez. Mesaj bugünkü yoldan gider.

PR-C (otomasyon eylemi "Şablonla e-posta gönder"; migration, yeni izin ve `Core.Contracts` değişikliği yok):

- Eylem `core.email-template.send` (`core.templates.read`, dry-run destekli): şablon, isteğe bağlı alıcı ve dil. Alıcı yalnız firmanın etkin üyesidir; boşsa kaydın sorumlusudur. Kayıt alıcının yetkisiyle okunur; göremiyorsa adım atlanır. Kural e-postası yalnız üyeliği Active olana yazılır (destek üyeliği seçilse ya da kaydın sorumlusu olsa da adım başarısız olur). Not: `core.notify` aynı açığı taşıyor (`INotificationRecipients` süresi dolmamış destek üyeliğini de döndürür), ayrı iş.
- Sistem yolu yalnız kuruluş kapsamlı etkin şablonu okur (kayıt türü boş ya da kuralınki); kişisel ve ekip şablonu hiç sorgulanmaz. Gönderen adı firma adı, e-postası boş, imza kuruluş imzasıdır. Dil: kuraldaki, yoksa alıcının dili.
- Yayında şablon denetlenir; sonradan silinen ya da taslağa dönen şablonda adım başarısız olur ve tekrar denenmez. Kayıt türünün modülü salt okunursa gönderilmez.
- Aynı yayın sürümü, adım, kayıt ve alıcı için bir kez gönderilir (kuyruk satırının `Reference` özeti). Firma başına saatte 500 kural e-postası; aşılırsa adım 15 dakika bekler.
- `support.ticket` otomasyon kataloğuna beyan edildi (olaylar: açıldı, güncellendi; alanlar: numara, konu, durum, öncelik, sorumlu, müşteri adı, başvuran, çözüm hedefi). Açıklama, iç not, mesaj, e-posta ve telefon beyan edilmez. Beyan "Bildirim gönder", onay ve akış adımlarını da talebe açar. Destek yanıtında talebe bağlı şablonlar da listelenir ve kayıtla doldurulur.
- Yayın denetimi iletileri diğer adım denetimleri gibi Türkçedir.

PR-D1 (ek dosya altyapısı; migration yalnız ekleme yapar, ek yükleyen kullanıcı yolu henüz yok):

- `core.EmailTemplateAttachments` (RLS) şablonun ek üst verisidir; içerik dosya deposunda değişmez bir anahtarla durur (`StoredFiles` kullanılmaz). Şablon başına en çok 5 ek ve toplam 10 MB.
- `platform.EmailAttachments` kuyruk satırının ekidir (kuyruk gibi RLS dışı; her sorguda açık `TenantId`). İçerik kopyalanmaz, anahtar paylaşılır. Çağıran yalnız `EmailMessage.AttachmentIds` verir; kuyruk kimlikleri tenant süzgecinde çözer, bulunamayanı reddeder.
- Gönderimde içerik depoda yoksa e-posta kalıcı başarısız olur, depoya erişilemezse yeniden denenir; hiçbir durumda eksiz gönderilmez. Ekli iletide firma SMTP zaman aşımı 120 saniyedir.
- Yetim içerik temizliği şablon eklerini ve gönderilmemiş (bekleyen ya da başarısız) e-postaların eklerini korur. Başarısız e-postanın içeriği tutulmaya devam eder (yeniden gönderilebilsin diye; bilinçli kabul). Dar bir yarış kalır: ek şablondan silindikten sonra, temizlik turu ile aynı anda kuyruğa yazılan e-postanın içeriği silinmiş olabilir; bu durumda e-posta eksiz gönderilmez, kalıcı başarısız olur. Deponun ham hata iletisi kuyruk satırına yazılmaz (sabit ileti; ayrıntı günlükte).
- Ertelenen: zararlı içerik taraması (tarayıcı yok; tarama durumu alanı açılmadı).

PR-D2 (ek yükleme ve gönderim yolları; yeni migration yok):

- `POST /api/templates/{id}/attachments` (multipart `file` + `version`), `GET` ve `DELETE .../{attachmentId}` (`?version=`). Yazma şablon yazma kuralıdır, indirme görünürlüktür; ek her zaman görünür şablon üzerinden bulunur. Ekleme ve silme sürümü artırır, denetime ad ve boyut yazar. Depo anahtarı hiçbir yanıtta yoktur; indirme `attachment` olarak sunulur.
- Teklif gönderiminde `attachmentIds`: verilmezse şablonun bütün ekleri, boş listede hiçbiri; o şablonda olmayan kimlik 422 ile reddedilir. Pencerede ekler tek tek çıkarılabilir. Deneme e-postası ve otomasyon eylemi bütün ekleri ekler; Destek yanıtına ek girmez.
- Kesintisiz dağıtımda PR-D1 öncesi sürümün işleyicisi ekli e-postayı eksiz gönderebilir; bu yüzden D1 yayımlanmadan D2 yayımlanmaz.

## Dilim d4: belge şablonları

Kayıttan PDF belge üretmek için e-posta şablonundan ayrı bir şablon türü eklenir. Konu, imza ve `{{gonderen.*}}` alanı yoktur; kayıt türü zorunludur; üst/alt bilgi metni, sayfa ayarı ve isteğe bağlı "Belge türü" vardır. Ayrı tablo seçilir: alanlar ve doğrulama kuralları farklıdır, e-posta tablosuna boş geçilebilir sütun eklemek mevcut davranışı riske sokar.

PR1 (veri katmanı ve izin; uç nokta ve ekran yok):

- `core.DocumentTemplates` ve `core.DocumentTemplateTexts` (RLS, `ICompanyShared`). Ad, `(TenantId, ScopeKey, NameKey)` ile kapsam içinde benzersizdir; metin `(TenantId, TemplateId, Language)` ile tekildir ve şablonla silinir. Migration yalnız yeni tablo ekler. Tenant dışa aktarma ve silme kapsamındadır.
- Kapsam kuralları e-posta şablonuyla ortaktır: `ITemplateScoped` ve `TemplateRules.ScopeKey`. E-posta şablonunun davranışı değişmez.
- İzin `core.templates.generate` (belge üretme). Yönetim izni sayılmaz; sistem rolü kendiliğinden alır, hazır rollere otomatik eklenmez. Şablon yönetimi mevcut `core.templates.read` / `core.templates.manage` izinleriyle olur.
- Denetim anahtarları `core.document-template` (gövdesiz) ve `core.document-generation` tanımlıdır; yazan yollar sonraki dilimlerdedir.

PR2 (yönetim API'si): `/api/templates/documents` (liste, katalog, okuma, oluşturma, güncelleme, silme, kopyalama, etkinleştirme). Görünürlük ve yazma kuralları `TemplateGuard`'da e-posta şablonuyla ortaktır. `DocumentTemplateText.TemplateId` istemciden alınmaz (yabancı anahtar tenant taşımaz); metinler yalnız görünürlük kuralıyla yüklenen şablon üzerinden yazılır. Gövde `HtmlSanitizer`'dan geçer ve `img` silinir. Üst/alt bilgi düz metindir: olduğu gibi saklanır (satır sonları ve kontrol karakterleri boşluğa çevrilir); PDF üreticisi ve arayüz HTML olarak yorumlamaz, kodlayarak basar. Kopya kaynağın kapsamını korur.

PR3 (örnek PDF): `GET /api/templates/documents/{id}/sample-pdf?language=` A4 dikey PDF üretir (QuestPDF, gömülü Lato; Lato'da olmayan karakter için gömülü Noto Sans, OFL; dış kaynak indirilmez).

- Desteklenen etiketler: `p`, `div`, `br`, `hr`, `h1`-`h4`, `b`/`strong`, `i`/`em`, `u`, `ul`/`ol`/`li`, `table`/`tr`/`th`/`td` (`colspan`, `rowspan`). Hizalama `align` özniteliğiyle verilir; `style` yok sayılır. Üst ve alt bilgi düz metindir.
- Sınırlar: 20 sayfa, 500 satır, 12 sütun, derinlik 8. Sayfa sayısı ancak yerleşimden sonra bilindiği için çizimden önce ön sınır uygulanır: gövde en çok 200.000 karakter, blok + hücre + satır sonu en çok 25.000. Aynı anda iki çizim; 30 saniyede sıra gelmezse 503.
- Lato'da olmayan karakter (ör. ₼) Noto Sans ile basılır; iki yazı tipinde de olmayan karakter (ör. emoji) belgeyi 400 ile reddettirir.
- Katalogdaki kayıt türü ve alan adları çağıranın arayüz dilinde, örnek PDF'teki `[Alan]` yer tutucuları belgenin dilindedir (Türkçede ve sözlükte anahtar yoksa koddaki Türkçe metin).

PR4 (kayıttan üretim): `GET /available?entityKey=`, `POST /{id}/generate/preview`, `POST /{id}/generate`.

- Kayıt e-posta şablonuyla aynı kaynaktan (`INotificationRecipients.ReadRecordAsync`) çağıranın yetkisiyle okunur; görünmeyen kayıt 404, görünmeyen alan boştur. İstemci değer ya da HTML göndermez. `core.templates.generate` yanında serviste `core.templates.read` aranır; destek erişimi ve salt okunur oturum 403.
- Biçim (`DocumentValueFormatter`): tarih `gg.aa.yyyy`, sayı ve para Türkiye biçimi; para biriminde simge değil kod. Seçim alanı etiketi, kişi/kayıt alanı `ILookupLabels` adı; çözülemeyen boş. `sirket.ad` varsayılan şirkettir.
- Dil: istenen, yoksa muhatabın yazışma dili, yoksa firma varsayılanı. Muhatabı kayıt türünün modülü `IRecordCorrespondent` ile bildirir (CRM teklif ve fırsat).
- Lisans serviste denetlenir (şablon uçları modül grubunda değildir): salt okunur modülde indirme serbest, dosyalara ekleme `IFileStore` kuralıyla 403; kapalı modülün türü kullanılamaz. Ekleme ek izin açmaz (kaydı güncelleme izni, kayıt başına 20 dosya).
- Her üretim `core.document-generation` olarak yazılır (gövde ve değer yok). Eklemede denetim girdisi dosya kaydıyla aynı `SaveChanges`'tedir; ekleme reddedilirse ikisi de yazılmaz.
- Bilinen sınırlama: teklifte müşteri adı yalnız `customerNameSnapshot` alanından gelir (taslakta boş).

Kalem satırları (ilk tür `crm.quote`): gövdede metninde `{{satir.<alan>}}` geçen `<tr>` her kalem için yinelenir (`DocumentLineRows`, temiz HTML üzerinde tek geçiş; değerdeki `{{…}}` yeniden doldurulmaz). Kalemleri kayıt türünün modülü `IRecordLineItems` ile verir. Sözleşme yetki denetlemez: yalnız kayıt çağıranın yetkisiyle okunduktan sonra çağrılır. Döngü/koşul dili eklenmez. CRM satır kümesi müşteri PDF'iyle aynı bileşiciden (`QuoteDocumentComposer`) canlı kalemlerle kurulur; maliyet ve iç bilgi değerlerde yoktur. Grup başlığı, alt toplam ve sayfa kırılımında tablo başlığını yineleme kapsam dışıdır.

Zengin düzenleyici (22.12.2026 onaylı önizleme): İçerik sekmesindeki HTML metin alanının yerini kâğıt görünümlü `contenteditable` düzenleyici alır (`wwwroot/js/document-editor.js`, harici kütüphane yok). Saklanan biçim, sunucu sözleşmesi ve sunucu temizleyicisi değişmez. İstemci, yüzeye giren her HTML'i ayrık belgede sunucuyla aynı izin listesine (img hariç) göre yeniden kurar; CSP `script-src` yalnız report-only olduğu için istemcideki tek engel budur. Hizalama `align` özniteliğiyle `p`/`div`/`td`/`th`'ye yazılır. Gövde yalnız kullanıcı düzenleyince yeniden yazılır; sürükle-bırak kapalıdır. Kenar boşluğu, logo ve sayfa numarası İçerik sekmesinin "Sayfa" panelindedir. Bilinen sınırlar: Ctrl+Z tablo, hizalama ve çip eklemeyi geri almayabilir; `rowspan` içeren tabloda satır ekle/sil düzeni bozabilir (HTML kaynağından düzeltilir); sütun ekle/sil ve hücre birleştirme arayüzü yoktur.
