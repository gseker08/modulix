# ADR-0085: Gümrük modülü (Depo'dan ayrılma)

- **Durum:** Kabul edildi, 30 Aralık 2026 (kullanıcı kararı). ADR-0032 K1'i ("tek modül, ayrık uzantı") ve bölüm 6'daki "iki ayrı proje" reddini değiştirir.
- **Bağlam:** Depo/antrepo iş listesinde çekiş, teminat, elleçleme ve gümrük defteri gibi ikinci bir gümrük tüketicisi kümesi çıktı. ADR-0032 bölüm 6 bu durumda ayrımın yeniden değerlendirileceğini söylüyordu. Modül kataloğu izin, kayıt türü, liste, lookup ve form anahtarlarında modül önekini, `ModulixDbContext` de tablo şemasının modül anahtarı olmasını zorunlu tutar; bu yüzden taşıma yalnız dosya taşıma değildir.

## Kararlar

- **K1 Yeni modül:** `customs` ("Gümrük"), `Modulix.Modules.Customs` ve `Modulix.Modules.Customs.Contracts`. Beyanname ve satırları, vekâlet, rejim bağı, GTİP kuralları ile rejim profili sözleşmeleri buraya geçer. Tesis, alan, lokasyon, stok kartı, parti, hareket ve bakiye Depo'da kalır; tesisin gümrük uzantısı bayrağı ve gümrük denetimli alan türü de Depo'dadır.
- **K2 Hak:** Depo hakkı olan her firma ve Depo'yu içeren her plan, aynı durumla Gümrük hakkını alır (`CustomsEntitlementSql`, tekrar çalıştırılabilir). Mevcut müşterinin ekranı, rolü ve izni kesintisiz sürer.
- **K3 Tablolar:** dört tenant tablosu `ALTER SCHEMA TRANSFER` ile `customs` şemasına geçer; eski `warehouse` adıyla bir sürüm boyunca `SYNONYM` kalır (önceki sürümün kodu çalışmaya devam eder). RLS politikası yeni şemada yeniden kurulur. GTİP kataloğu ve rejim profili tabloları `platform` şemasında kalır.
- **K4 Anahtarlar:** saklı `warehouse.*` gümrük anahtarları (kayıt türü, liste, lookup, ekran, menü) tek veri adımıyla `customs.*` olur; izinler ve haklar eklenir, eskisi bir sürüm kalır. Denetim kaydı yeniden yazılmaz, eski anahtar okurken tanınır.
- **K5 Depo ile bağ:** iki modül yalnız sözleşme üzerinden konuşur, bağımlılık iki yönde isteğe bağlıdır (ADR-0051). Parti ile beyanname satırı arasındaki veritabanı kısıtı kalır, EF ilişkisi kalkar.
- **K6 Gümrüklü mal koruması:** Gümrük kapalı ya da salt okunurken beyanname satırına bağlı partide stok azaltan hareket reddedilir; depo içi transfer serbesttir. Gümrük kapalı olmak veri silmez.
- **K7 Dilimler:** (A) Depo içinde ayırma, (B1) boş modül ve hak kopyası, (B2) GTİP ve rejim profili sözleşmeleri, (C) tenant tabloları, anahtarlar ve koruma tek atomik adımda, (D) sonraki sürümde sinonim ve eski izin temizliği ile ayrı menü.

## Dağıtım notları

- Hak kopyası tek seferliktir ve yalnız eksik satırı ekler: B1 ile C arasında Depo hakkı verilen firma ya da Depo'lu yeni plan Gümrük almaz; kapalı Depo'dan kopyalanan kapalı Gümrük hakkı Depo sonradan açılınca kapalı kalır. Adım C, dağıtımdan önce kopyayı yeniden koşar ve Depo'su açık, Gümrük'ü plan ya da kopya kaynaklı kapalı kalan firmaları eşitler; ayrıca Depo ile Gümrük'ün birlikte verilmesi kuralını (yeni firma, plan) ele alır.
- Haklar migration ile verilir; platform denetim kaydına satır yazılmaz, kayıt bu migration'dır.
- Geçiş penceresinde (eski ve yeni sürüm birlikte çalışırken) plan düzenleme ve plan atama yapılmaz: eski sürüm `customs` anahtarını tanımaz, Depo'lu planı kaydederken işlemi yarıda bırakabilir. Sürüm geri alınırsa sonrasında `CustomsEntitlementSql.CopyFromWarehouse` yeniden koşulur.
- Migration'ın geri alınması (`Down`) bütün `customs` hak ve plan satırlarını siler; şema ve GRANT kalır.

## Doğrulanmadı

- Antrepo mevzuatı (süreler, çıkış beyannamesi türleri, durum geçişleri) uzmanla doğrulanmadı (ADR-0032 bölüm 9 geçerlidir).
