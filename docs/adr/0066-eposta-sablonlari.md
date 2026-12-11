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
- **İmzalar dilim d1b'dedir:** `{{gonderen.imza}}` alanı ve `ITemplateSignatureProvider` d1a'da tanımlıdır, sağlayıcı yoksa boş metin verir; imza yönetimi ve arayüz d1b ile gelir.

## Sonuçlar

- Yeni bir modülün kayıt türü otomasyona beyan edilince şablonlarda da kullanılabilir.
- Temizleyici listesi testlerle sabittir; yeni etiket eklemek bilinçli bir karardır.
- Firma başına en çok 500 şablon; gövde en çok 100.000 karakter, konu en çok 300.

## Testler

`tests/Modulix.Core.Tests/Templates` (kurallar, temizleyici, doldurucu) ve `tests/Modulix.IntegrationTests/EmailTemplateTests.cs` (CRUD, doğrulama, 409, tenant izolasyonu, kapsam, yetki, kaydı göremeyen kullanıcı, deneme e-postası kuyruğu, gövdesiz denetim).
