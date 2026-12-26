# ADR-0063: İK bordro — ücret kartı, mevzuat tablosu, bordro dönemi ve brütten nete hesap

- **Durum:** Kabul edildi (5 Aralık 2026), dilim 1.
- **Karar sahibi seçimleri (5 Aralık 2026):** ilk dilim "girdiler + brütten nete hesap" (yol haritası K5'teki "önce yalnız girdi ve dışa aktarım" önerisi yerine); plan, migration ve sistem rolü "Yönetici"nin bordroyu görmesi onaylandı.

## Bağlam

ADR-0042 bordroyu kapsam dışı bırakmıştı (M4.6–M4.7, D4) ve ücret bilgisinin hiçbir dilimde rehber izniyle açılmayacağını söylüyordu (K4). Yol haritası (K5) mevzuat parametrelerinin koda değil yıllık tabloya yazılmasını istiyor. Muhasebe modülü (dilim 3) yevmiye ve otomatik fiş altyapısını kurdu; bordro tahakkuk fişi bunun üstüne sonraki dilimde gelir.

## Kararlar

**K1 — Bordro İK modülündedir** (`hr` şeması, `Modulix.Modules.Hr`). Ayrı modül açılmaz; ayrı lisans ihtiyacı doğarsa kayıt türleri taşınabilir.

**K2 — Ayrı izin ailesi:** `hr.payroll.view` (ücret kartı, mevzuat tablosu, dönem, satır, hesap), `hr.payroll.manage` (yazma, çalışanları getir, izinden öner, kilitle, iptal), `hr.payroll.export` (kilitli dönemin CSV'si; dönem okunduğu için `read` de gerekir). Hiçbir mevcut rol şablonuna eklenmez (İK uzmanı dahil); yeni şablon `hr.payroll-specialist` "Bordro uzmanı" (`hr.employees.read` + üç bordro izni). Tenant sistem rolü "Yönetici" açık modüllerin bütün izinlerini aldığı için bordroyu görür (kullanıcı onayı). Migration izin ya da rol satırı yazmaz.

**K3 — Ücret, çalışan kartına yazılmaz.** Ayrı kayıt türleri: `hr.salary-card`, `hr.payroll-parameter-set`, `hr.payroll-period`, `hr.payroll-line`, `hr.payroll-line-item`. Rehber, çalışan API'si, rapor veri kümeleri, otomasyon alanları, özel alanlar ve arama bu türleri içermez. Denetim kaydı okuma izni `hr.payroll.view`'dir.

**K4 — Görev ayrımı:** oturum kullanıcısı, kendi çalışan kartına bağlı ücret kartını, bordro satırını ya da kalemini yazamaz ve kendi satırı olan dönemi kilitleyemez (403); "Çalışanları getir" kendi satırını açmaz.

**K5 — Şirket kapsamı:** dönem, satır ve kalem `ICompanyScoped`'dir (`HrCompanyScopedEntity`; satır ve kalem şirketi dönemden alır); ücret kartı ve mevzuat tablosu tenant geneli (`ICompanyShared`). Çalışan kartında işveren şirket olmadığından çalışan–şirket eşleşmesi doğrulanmaz (bilinen boşluk; işveren şirket alanı geldiğinde kapanır). Kümülatif vergi matrahı aynı yıl, aynı şirket, aynı çalışanın kilitli dönemlerinden okunur.

**K6 — Mevzuat değerleri veridir.** `hr.payroll-parameter-set` geçerlilik başlangıcı (ayın 1'i) ile tutulur; yıl içi değişiklik yeni kayıtla. Alanlar: brüt asgari ücret, SGK işçi / işsizlik işçi, SGK işveren, işveren indirim puanı, işsizlik işveren oranları (kesir), SGK tavan katsayısı, damga vergisi oranı, gelir vergisi dilimleri (JSON, artan üst sınır, son dilim sınırsız). Kilitli dönemde kullanılan kayıt değişmez. `POST /api/hr/payroll/parameter-sets/template/preview` 2026 şablonunu döner, yazmaz; kullanıcı kaydeder. Hesap kodu sabit değer taşımaz.

2026 şablonu: asgari ücret brüt 33.030,00 TL; SGK işçi %14, işsizlik işçi %1; SGK işveren %21,75, indirim 2 puan (imalatta 5 puan, kullanıcı değiştirir), işsizlik işveren %2; tavan asgari ücretin 9 katı (297.270,00 TL); damga binde 7,59; gelir vergisi 190.000 %15 / 400.000 %20 / 1.500.000 %27 / 5.300.000 %35 / üstü %40. Kaynaklar (5 Aralık 2026'da okundu): Gelir Vergisi Genel Tebliği Seri No: 332 (PwC Vergi Bülteni 2026/02), kolayik.com "2026 bordro parametreleri", alomaliye.com "2026 yılı vergi dilimleri". Sağlama: asgari ücret neti 28.075,50, GV istisnası 4.211,33, damga istisnası 250,70.

**K7 — Hesap (`PayrollCalculator`, saf fonksiyon):**
1. Ödenecek gün: çalışılan + ücretli izin ayın takvim gününe eşitse 30, değilse en çok 30. Brüt = aylık brüt × gün / 30; brüt ek ödemeler eklenir.
2. SGK matrahı = toplam brüt, günlük asgari ve günlük tavan × gün arasına çekilir; işçi SGK ve işsizlik payı matrahtan.
3. GV matrahı = toplam brüt − işçi SGK − işsizlik; vergi = tarife(kümülatif) − tarife(önceki kümülatif).
4. Asgari ücret istisnası: asgari ücretin (gün oranlı) kümülatif matrahı üzerinden aynı yöntemle, hesaplanan vergiyi aşmaz. Damga = (toplam brüt − asgari ücret × gün/30) × oran, en az 0.
5. Net = toplam brüt − işçi SGK − işsizlik − ödenecek GV − damga − kesintiler. İşveren maliyeti = toplam brüt + matrah × (işveren SGK − indirim) + matrah × işveren işsizlik.
6. Net ücret kartında brüt, hedef neti veren tutar ikili aramayla bulunur (tam ay, ek ödeme ve kesinti hariç).
7. Tutarlar kuruşa yuvarlanır (`MidpointRounding.AwayFromZero`).

Basitleştirmeler: ek ödemeler yalnız brüt, kesintiler netten; fazla mesai yalnız saat olarak tutulur (tutar ek ödeme kalemiyle girilir); engelli indirimi, teşvikler (indirim puanı dışında), kısmi süreli SGK gün kuralı, yemek/yol istisnası, BES, icra, kıdem/ihbar yoktur.

**K8 — Dönem akışı:** taslak → kilitli → iptal. Taslakta hesap canlı gösterilir; önceki ay kilitli değilse uyarı verilir. Kilit önkoşulları: en az bir satır, her satırda dönemin son gününde geçerli ücret kartı (yoksa 409 ve eksik çalışan listesi), mevzuat kaydı, gün toplamı ayı aşmaz, aynı yıl ve şirkette sonraki ay kilitli değil (dönemler artan sırayla kilitlenir). Kilitte kart, aylık brüt ve bütün sonuçlar satıra kopyalanır; sonradan eklenen kart ya da mevzuat kaydı kilitli dönemi değiştirmez. Kilit açılmaz; düzeltme iptal (gerekçe zorunlu) ve yeni dönemle yapılır. Aynı yıl ve şirkette sonraki bir ay kilitliyken kilitli dönem iptal edilemez (409; önce sonraki aylar iptal edilir, kümülatif matrah zinciri bozulmasın); taslak dönem iptali serbesttir. Kilitlendikten sonra iptal edilen dönemde de dondurulmuş sonuç gösterilir. Kilit; satırları, kalemleri ve hesabı tek işlemde okur. Silme yoktur (ADR-0042 K9); yalnız taslak dönemin satırı ve kalemi silinir.

**K9 — İzinden öneri:** onaylı izinler ay sınırına bölünür ve ayın **takvim günü** olarak sayılır (yarım gün izin 0,5; iş günü değil, çünkü çalışılan gün de takvim günüdür ve çalışılan + ücretli + ücretsiz = ayda çalışılan takvim günü tutar); `unpaid` ücretsiz, diğer kategoriler ücretli sayılır. Yalnız gün sayıları yazılır ve döner; bordro kullanıcısına `hr.leaves.*` gerekmez.

**K10 — CSV:** `GET /api/hr/payroll/periods/{id}/export.csv` yalnız kilitli dönem; UTF-8 BOM, `;`, virgüllü ondalık, `CsvText.Escape`. T.C. kimlik no sütunu yalnız `hr.employees.personal` olan kullanıcıda doludur; IBAN yoktur. Her dışa aktarım `IRecordExportAudit` ile denetime yazılır (tutar içermez).

## Bilinen sınırlar

- Kayıt olaylarının (outbox) alan farkı tutar alanlarını içerir; abonelere izin süzgeciyle gider. Olay yükünden alan çıkarma kancası Core'da yoktur.
- Kalem yazımında satırın dönemi şirket kapsamı süzgeci olmadan bulunur: erişilemeyen şirketin kilitli dönemindeki satıra kalem denemesi 404 yerine 409 döner (kayıt yazılmaz; yalnız kimliğin varlığı anlaşılabilir). İK deposuna şirket erişim bilgisi verildiğinde kapanır.
- CSV belleğe alınarak yazılır (akış değil); 2000+ çalışanlı dönemde gözden geçirilmeli.
- Ay ortası zamda tek kart (dönem son günü) kullanılır, kıst hesap yoktur; satırda uyarı çıkar.

## Doğrulanmadı (mevzuat)

Bu hesap resmi bordro yerine geçmez; ekranda mali müşavir doğrulaması notu vardır. Doğrulanması gerekenler: asgari ücret istisnasının kısmi ay ve ücretsiz izinde gün oranlaması, rapor (hastalık) günlerinin ücret ve SGK günü etkisi, SGK prim günü ile 30 gün kuralı, ay ortası işe giriş/çıkışta matrah, yıl içi parametre değişikliğinin kümülatife etkisi, KVKK açısından ücret verisinin saklama süresi.

## Sonraki dilimler

2. Bordro pusulası (PDF) ve çalışanın kendi pusulasını görmesi (self servis).
3. (Yapıldı, aşağıdaki "Dilim 3" bölümü.) Kilitli dönemin muhasebe yevmiyesine tahakkuk fişi.

## Dilim 2: bordro pusulası ve çalışanın kendi pusulası (5 Aralık 2026)

- **Karar sahibi seçimi (5 Aralık 2026):** çalışanlar kendi pusulalarını varsayılan olarak görür; yeni izin `hr.payroll.own-payslips` "Çalışan (rehber)" ve "Yönetici (izin onayı)" şablonlarındadır.
- **Güvenlik düzeltmesi (K2 değişti):** bordro okuma izni `hr.payroll.read` idi. ".read" ile biten izinler platformun "Salt okur" hazır rolüne (`ModuleCatalog.TemplatesFor`) ve destek erişim rolüne (`SupportAccessService`, yalnız `SensitiveFields` izinlerini dışlar) kendiliğinden girdiğinden, o rolleri alan biri maaşları görebilirdi. Anahtar `hr.payroll.view` oldu; hiçbir `hr.payroll.*` izni ".read" ile bitmez (birim testle sabit). Dilim 1 hiçbir ortama dağıtılmadığı için rol verisi taşınmadı. Kural: hassas yeni izinler ".read" ile bitmez.
- **Pusula PDF** (QuestPDF): yalnız kilitlenmiş dönemin dondurulmuş satırlarından (kilitlenip iptal edilen dönemde "İPTAL" başlığıyla). Gün ve izin bilgisi, brüt ve ek ödemeler, SGK ve işsizlik payı, GV matrahı ve kümülatifi, GV ve asgari ücret istisnası, damga ve istisnası, kesintiler, net. İşveren maliyeti yalnız bordro yetkilisinin pusulasında; T.C. kimlik no hiçbir pusulada yok; altta "resmi bordro yerine geçmez" notu.
- **Uçlar:** `GET /api/hr/payroll/lines/{lineId}/payslip.pdf` (`hr.payroll.view`; satır kayıt boru hattından okunur, şirket kapsamı uygulanır), `GET /api/hr/payroll/periods/{id}/payslips.pdf` (`hr.payroll.export` + view; en çok 500 satır, aşınca 409), `GET /api/hr/payroll/my-payslips` ve `GET /api/hr/payroll/my-payslips/{lineId}.pdf` (`hr.payroll.own-payslips`).
- **Kendi pusulam:** oturum kullanıcısına bağlı çalışan kartının yalnız kilitli (iptal edilmemiş) dönem satırları. Bordro okuma izni gerekmediği için servis kayıt boru hattı dışında okur; tenant süzgeci (EF filtresi + RLS) geçerlidir, şirket kapsamı uygulanmaz (kişinin kendi verisi). Başkasının satırı, taslak ya da iptal dönem 404 döner (varlık sızdırılmaz). Her pusula indirmesi `IRecordExportAudit` ile denetime yazılır (tutar yok).
- **Ekranlar:** `/ik/pusulalarim` ("Pusulalarım"; yıl görünümleri, telefonda kart listesi), dönem detayında kilitli dönem için "Pusulalar (PDF)" ve Hesap tablosunda satır başına pusula.
- **Bilinen sınırlar:** pusulada şirket adı yok (İK modülü Core şirket kaydının adına sözleşmeyle erişmiyor); toplu PDF bellekte üretilir.

## Dilim 3: tahakkuk fişi (5 Aralık 2026)

- **Karar:** bordro dönemi kilitlenirken, kilitle aynı işlemde muhasebe yevmiyesine tahakkuk fişi yazılır. İK, muhasebeye `Modulix.Modules.Accounting.Contracts.IPayrollJournalPoster` sözleşmesiyle erişir (ADR-0044); muhasebe **isteğe bağlı bağımlılıktır** (`IModule.Dependencies`, ADR-0051): modül yoksa ya da kapalıysa kilit fişsiz başarılır. Fiş kaydedilmeden değişiklik izleyiciye eklenir; kilit geri alınırsa fiş de yazılmamış olur.
- **Atlama (kilit başarılı, yanıtta `journal.status = skipped` + `reason`/`reasonKey`):** muhasebe modülü yazılamıyor (kapalı ya da lisans salt okunur), genel muhasebe bölümü kapalı, `accounting.journal.auto-post` kapalı, dönemin şirketinde hesap planı yok, toplamlar sıfır. Yazıldıysa `journal.status = posted` + `number`.
- **Eşleme bozuksa 409:** otomatik fiş açıkken eşlenen hesap yoksa (pasif ya da grup hesabı dahil) ya da fiş denk değilse kilit 409 döner ve geri alınır (dönem kilitlenmez, fiş yok); muhasebe tarafındaki otomatik fişlerle aynı davranış.
- **İzin:** fişi tetikleyen bordro yöneticisidir (`hr.payroll.manage`); muhasebe izni gerekmez ve fiş muhasebe kayıt boru hattının izin kontrolünden geçmez. Bu bilinçlidir: fiş kullanıcı girdisi değil, kilitlenen dönemin dondurulmuş toplamlarından sunucuda üretilir. Sözleşme yalnızca dönem toplamlarını taşır, çalışan bilgisi muhasebeye gitmez. Fiş dönemin şirketine yazılır, kaynak `payroll`, kaynak kimliği dönem kimliği (aynı dönem için ikinci fiş yazılmaz), tarih ayın son günüdür.
- **Satır şeması** (kodlar `accounting.journal.map.payroll-*` ayarlarıyla değişir): borç 770 (toplam brüt + işveren SGK ve işsizlik payı); alacak 335 (net ücret; kesinti hesabı eşlenmemişse net + kesintiler), 360 (gelir vergisi + damga vergisi), 361 (işçi ve işveren SGK ile işsizlik primleri), kesinti hesabı eşlenmişse (ör. 196) kesintiler o hesaba alacak. Sıfır tutarlı satır yazılmaz.
- **İptal:** kilitli dönem iptal edilince tahakkuk fişi aynı işlemde ters kayıtla sıfırlanır (gerekçe ters kayıt gerekçesidir; yanıtta `journal.status = posted`); fiş yoksa bir şey yapılmaz. Ters kayıt başarısızsa iptal de geri alınır. Ters kayıt, faturadaki iptal gibi, muhasebe sonradan salt okunur ya da otomatik fiş kapalı olsa da yazılır (açık kalan fiş dönemle çelişmesin diye bilinçli).
- **Bilinen sınırlar:** tek fiş dönem toplamıdır; çalışan, masraf merkezi ya da departman kırılımı yoktur. Kilitten sonra yeniden hesap olmadığı için fiş düzeltmesi yalnızca iptal + yeni dönem ile yapılır.

## Dilim 4: maaş ödemesi, ödeme fişi ve banka listesi (26 Aralık 2026)

- **Karar:** ödeme dönem toplamı için tek seferde işaretlenir (çalışan başına ödeme yoktur). `hr.PayrollPeriods`'a boş geçilebilir `PaidOn`, `PaymentMethod`, `PaymentUndoReason` ve `JournalRequestedAt` eklenir; dönem durumu "kilitli" kalır, bu yüzden kümülatif matrah, pusula ve CSV değişmez.
- **Sözleşme:** yeni `IPayrollPaymentJournalPoster` (`Accounting.Contracts`; mevcut arayüz değişmedi). Ödeme fişi güncel 335 ve banka/kasa eşlemesiyle yazılır (kaynak `payroll-payment`); atlama koşulları tahakkukla aynıdır ve tahakkuk fişi yoksa ödeme fişi yazılmaz.
- **Eşzamanlılık:** ödeme, geri alma, fiş üretme ve dönem iptali dönem başına işlem kilidi alır (`hr.payroll-period:{dönem}`) ve dönemi kilitten sonra yeniden okur.
- **Ödeme tutarı:** ödeme tutarı pozitif netlerin toplamıdır; negatif netli satır ödenecek ücretler hesabında kalır (banka listesiyle aynı satırlar).
- **Bilinen sınırlar:** dönemde yalnız son geri alma gerekçesi (`PaymentUndoReason`, en çok 500 karakter) tutulur ve yeniden ödemede temizlenir; geçmişi denetim kaydındadır. Ödeme fişi varsa gerekçe fişin ters kayıt gerekçesine de yazılır. Banka listesi banka dosyası biçimi değil, genel CSV'dir.

## Ek: çalışan başına ve kısmi ödeme (26 Aralık 2026)

Dilim 4'teki "çalışan başına ödeme yoktur" kararı kullanıcı isteğiyle değişti; aşağıdakiler o bölümün çelişen maddelerinin yerine geçer.

- **Model:** `hr.PayrollPayments` (tarih, yöntem, kişi sayısı, durum, geri alma gerekçesi; tutarsız, kayıt boru hattından geçer) ve `hr.PayrollPaymentLines` (satır tutarları; iç tablo). `PayrollPeriods.PaymentRevision` her ödeme ve geri almada artar, böylece eski sürümle gelen istek 409 alır.
- **Kurallar:** ödeme toplu, seçili ya da kısmi olabilir; kalan = `max(net, 0)` eksi geri alınmamış ödemeler. Ödeme düzenlenmez, yalnız bütünüyle geri alınır. `PaidOn` ve `PaymentMethod` artık özettir: yalnız bütün kalanlar sıfırlanınca dolar.
- **Fiş:** ödeme başına bir fiş (kaynak kimliği ödeme kimliği). Ödeme kaydından önceki tam ödeme (dönem kimlikli fiş) veri taşınmadan tek ödeme sayılır ve geri alınırken kayda dönüştürülür.
- **Gerekçe:** geri alma gerekçesi ödeme kaydında kalır ve geçmişte görünür.
- **Yayın penceresi:** şema geriye uyumludur, ancak eski sürüm yeni ödeme kayıtlarını görmez (kısmen ödenmiş dönemi "ödenmedi" sayar, yeniden ödemeye ya da iptale izin verebilir). Sürümlerin birlikte çalışmaması için tek adımda dağıtım önerilir. Eski sürüm (ya da geri dönüş) kısmen ödenmiş dönemi "ödendi" işaretlerse yeni sürüm dönemi ödenmiş sayar: kalan yoktur, yeni ödeme 409 alır. Kayıtlı ödemelerin karşılamadığı fark geçmişte "eski ödeme" olarak görünür ve geri alınabilir; fark dururken kayıtlı ödeme geri alınamaz. Eski sürümün dönem toplamıyla yazdığı ödeme fişi kayıtlı ödeme fişleriyle çakışabilir; muhasebede elle denetlenmelidir.
