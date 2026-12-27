# ADR-0077: Masrafların muhasebeye aktarımı

- **Durum:** Kabul edildi, 26 Aralık 2026.
- **Bağlam:** Modüller arası aktarım denetimi (25 Aralık 2026) İK masraf beyanının, sefer masrafının ve filo bakım giderinin Muhasebe'ye geçmediğini gösterdi. Bordro tahakkuk fişi (ADR-0063) aynı ihtiyacı modül sözleşmesiyle çözmüştü.

## Kararlar

- **K1 Tek sözleşme:** `Modulix.Modules.Accounting.Contracts.IExpenseJournalPoster` (`PostAsync`, `ReplaceAsync`, `ReverseAsync`). Çağıranın işlemi içinde çalışır ve kendisi kaydetmez. Sonuç `Posted`, `Skipped` (kaynak işlem sürer) ya da `Failed` (çağıran işlemi geri alır). İK, Lojistik ve Filo Muhasebe'ye isteğe bağlı bağımlıdır (ADR-0051); sözleşme kayıtlı değilse fiş adımı yoktur.
- **K2 Tetikleyiciler:** masraf beyanı onayı, sefer masrafı onayı; bakım kaydında oluşturma, mali alan (tutar, para birimi, tarih) değişimi ve silme. Onay geri alınamadığı için İK ve seferde ters kayıt tetikleyicisi yoktur. Geçmiş kayıtlar için geriye dönük fiş yazılmaz.
- **K3 Fiş:** borç gider (brüt - KDV) + indirilecek KDV (mevcut alış KDV eşlemesi) / alacak karşı hesap (brüt). Varsayılanlar İK 770 / 335, sefer 740 / 336, filo 740 / 320; ayarla değişir. 740 TDHP şablonuna eklendi.
- **K4 Kaynak başına ayar:** İK varsayılan açık; sefer ve filo varsayılan kapalı, çünkü aynı gider tedarikçi faturası olarak alış faturasına da girilebilir (çifte kayıt).
- **K5 Şirket:** sefer masrafı seferin şirketine yazılır. Masraf beyanı ve bakım kaydı `ICompanyShared` kalır (görünürlük değişmez) ama isteğe bağlı `companyId` alanı taşır (migration `ExpenseCompanyFields`: iki nullable sütun; yabancı anahtar, indeks ve geriye doldurma yok). Yeni kayıtta istekte anahtar yoksa ve kullanıcının erişebildiği tek şirket varsa o yazılır; yeni ya da değişen değer erişilebilir olmalıdır. Kayıtta şirket doluysa fiş o şirkete yazılır (o şirkette hesap planı yoksa atlanır); boşsa yedek kural uygulanır: hesap planı yüklü tek şirket varsa o, birden çoksa `accounting.journal.expense-company` ayarındaki şirket; belirlenemiyorsa fiş atlanır. Bunun için `SettingType.Company` ayar türü eklendi (değer tenant'ın kendi şirketi olmalıdır). Bakım kaydında şirket değişince fiş terslenip yeni şirkete yazılır. Riskler: hiç fişi olmamış kaydın şirketi düzeltilince fiş yazılmaz (`ReplaceAsync` önceki fiş bulamaz); yeni şirkette hesap planı yoksa eski fiş terslenir, yenisi yazılmaz.
- **K6 Değişiklik ve silme:** `ReplaceAsync` geçerli fişi asıl fişin tarihiyle tersler, sonra yenisini yazar (yenisi atlanabilir). Ters kayıt otomatik fiş ayarı kapalıyken de yazılır; muhasebe yazılamıyorken (kapalı, salt okunur) yazılmaz. Güncellemede tutar ilk kez giriliyorsa (yok/0 iken pozitif) `PostAsync`, aksi halde `ReplaceAsync` çağrılır; `ReplaceAsync` hiç fişi olmamış kayda (özellikten önce girilmiş ya da fişi atlanmış) fiş yazmaz, `Skipped` döner.
- **K7 Silme işlemi:** kayıt boru hattının silmesi artık oluşturma ve güncelleme gibi işlem açar; silmeye bağlı ters fiş ve belge numarası silmeyle birlikte kesinleşir ya da birlikte geri alınır.
- **K8 Kişisel veri:** fişe çalışan adı ve beyan başlığı yazılmaz; açıklama yalnız belge numarasıdır (seferde fiş/fatura numarası).

- **K9 İK ödeme fişi (ek karar):** "pay" eylemi `PostPaymentAsync` ile `hr-expense-payment` fişini aynı işlemde yazar. Borç hesabı ve tutar güncel eşlemeden değil tahakkuk fişinin alacak satırından, şirket tahakkuktan alınır; alacak yönteme göre banka ya da kasadır. Yöntem `hr.ExpenseClaims.PaymentMethod` sütununda saklanır (migration `ExpensePaymentMethod`, tek nullable sütun). Sefer ve filo ödemeleri kapsam dışıdır, ödemeyi geri alma yoktur, tahakkuk elle terslenirse ödeme fişi açıkta kalır, geriye dönük fiş yazılmaz.

## Kabul edilen riskler ve açık noktalar

- Onaylayan kişi, erişimi olmayan bir şirketin defterine fiş yazdırabilir (bordrodaki gibi bilinçli): şirket istemciden alınmaz, yanıtta yalnız fiş numarası ya da atlama nedeni döner.
- Otomatik fişlerin ayrı denetim satırı yoktur (fatura ve bordro fişleri dahil); kaynak kaydın denetim kaydı ve fişteki kaynak bağı izlenebilirliği sağlar. Ayrı denetim satırı bütün otomatik fişler için ayrı iştir.
- Otomatik fişi açık firmada eşlenen hesap (ör. 740) planda yoksa onay durur; ileti hangi hesabın eksik olduğunu söyler.
- Sefer ve filo masrafında ödeme fişi yoktur (İK için K9). Dövizli masraf, sürücüye rücu (136) ve KKEG ayrımı kapsam dışıdır.
- Elle terslenen İK ya da sefer fişi yeniden üretilemez (yeniden tetikleyici yok).
