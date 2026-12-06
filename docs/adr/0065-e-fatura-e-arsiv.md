# ADR-0065: e-Fatura / e-Arşiv — UBL-TR üretimi, sağlayıcı soyutlaması ve durum takibi

- **Durum:** Kabul edildi (6 Aralık 2026), dilim 1.
- **Karar sahibi seçimi (6 Aralık 2026):** "Simülasyonla başla, entegratör sonra": plan ve üç yeni tablo onaylandı; dilim 1 gerçek entegratöre bağlanmaz. Entegratör (sözleşme ve test hesabı karar sahibinden) dilim 2 öncesinde seçilir.

## Bağlam

Muhasebe modülü satış faturasını keser (dilim 1) ama Türkiye'de kesilen fatura GİB'e e-Fatura ya da e-Arşiv olarak iletilmek zorundadır. İletim, mali mühür ve arşivleme özel entegratör üzerinden yapılır; entegratörlerin API'leri birbirinden farklıdır ve seçim ticari bir karardır. Uygulamanın entegratöre bağımlı olmayan büyük kısmı (belge türü seçimi, numara, UBL-TR içeriği, kuyruk, durum, iptal kuralları) seçimden önce kurulabilir ve test edilebilir.

## Kararlar

**K1 — Kapsam (dilim 1):** yalnız **kesilmiş satış faturası** ve yalnız KDV'li kalemler (her kalemde KDV > 0). İade, tevkifat, istisna/muafiyet kodu, ihracat, e-İrsaliye ve gelen e-fatura yoktur; bunlar gönderimden önce doğrulama hatasıyla durur ya da hiç sunulmaz.

**K2 — Sağlayıcı soyutlaması:** `IEDocumentProvider` (mükellef sorgusu, gönder, ETTN ile durum sor, e-Arşiv iptali). Sözleşme: `SendAsync` kesin sonucu döndürür (kabul ya da ret); **istisna "sonuç bilinmiyor" demektir**. Sağlayıcılar `IEDocumentProviders` ile adla bulunur. Dilim 1'de tek uygulama `SimulationEDocumentProvider`'dır (bellek içi, belirlenimci; belgeyi hiçbir yere göndermez). Sağlayıcı kimlik bilgisi dilim 1'de yoktur; gerçek adaptörle birlikte yapılandırmadan/gizli kasadan gelir, koda ve veritabanına düz yazılmaz.

**K3 — Simülasyon açıkça işaretlenir:** belge `IsSimulation` taşır, fatura kartındaki e-Belge bölümü ve ayar ekranı "GİB'e gönderilmez, resmi geçerliliği yoktur" uyarısını gösterir. Simülasyon belgesi gerçek belgeyle karışmaz.

**K4 — Belge türü sunucuda seçilir:** satıcı şirket e-Fatura mükellefi (`EInvoiceEnabled`) ve alıcı sağlayıcının mükellef sorgusunda e-Fatura kullanıcısıysa **e-Fatura** (senaryo Temel/Ticari; `TEMELFATURA`/`TICARIFATURA`), değilse **e-Arşiv** (`EARSIVFATURA`). İstemci tür gönderemez; yalnız e-Faturada senaryoyu seçer.

**K5 — Şirket ayarı ve numara:** `accounting.EDocumentProfiles` şirket başına tek satırdır (satıcı unvanı, VKN/TCKN, vergi dairesi, adres, e-Fatura mükellefiyeti, gönderici etiketi, sağlayıcı, ön ekler). Belge numarası GİB biçimindedir: 16 hane = 3 karakter ön ek + yıl + 9 haneli sıra; e-Fatura ve e-Arşiv ayrı ön ek ve ayrı sayaç kullanır. Sayaç profil satırındadır (çekirdek numara serisi 16 haneli biçimi üretmiyor) ve şirket başına işlem kilidi (`ITransactionLock`) altında artar: numara boşluksuzdur, işlem geri alınırsa numara da geri döner. Numaranın yılı fatura tarihinin yılıdır; sayaç ileri yıla geçtikten sonra önceki yıla ait fatura gönderilirse sayaç geri alınmaz, o yılın sıradaki numarası aynı kilit altında o yılın verilmiş son numarasından bulunur.

**K6 — e-belge kayıt boru hattı varlığıdır** (`accounting.e-document`, `accounting.e-document-profile`): izin, şirket kapsamı, bölüm (ADR-0062), denetim kaydı ve sürüm denetimi boru hattından gelir. e-belge genel kayıt uçlarından **oluşturulamaz, düzenlenemez, silinemez** (409); yalnız gönderim iş akışı (kapı ile) yazar. *Plandaki "faturanın alt satırı" taslağından sapma:* ayrı varlık, izinleri faturadan bağımsız kılar ve denetim kaydını kendiliğinden sağlar.

**K7 — İçerik dondurulur:** ETTN ve numara oluşturulurken verilir ve değişmez. UBL-TR 1.2 (UBL 2.1 Invoice) belgesi `UblTrInvoiceBuilder` ile faturanın kesimde dondurulan verisinden (cari snapshot'ı, kalem ve toplam tutarları; yeniden hesap yok) üretilir, `EDocuments.Xml` sütununda SHA-256 özetiyle saklanır. Belge imzasızdır; mali mühür ve GİB zarfı sağlayıcının işidir. Metin `XElement` ile yazılır (kullanıcı girdisi kaçışlıdır).

**K8 — Durumlar ve geçişler** (`EDocumentRules`): `queued → sending → sent → delivered → accepted | rejected`, ayrıca `failed` ve `cancelled`. Her geçiş `accounting.EDocumentEvents`'e (önceki/yeni durum, ileti, zaman, kişi) yazılır. Bir faturanın aynı anda tek **etkin** e-belgesi olur (süzgeçli benzersiz dizin + iş akışı denetimi); reddedilen ya da iptal edilenin yerine yenisi açılabilir (yeni ETTN, yeni numara).

**K9 — Gönderim arka plan işidir** (`IModuleJob`, `accounting.e-documents`, 60 sn; kuyruk doluyken 5 sn): kuyruktaki belgeyi önce `sending` yapar, sonra sağlayıcıya gönderir. Kabul → `sent`; kesin ret → `failed` (neden yazılır). **Belirsiz sonuçta (istisna, zaman aşımı) kör yeniden gönderim yoktur:** belge `sending` kalır, sonraki turda ETTN ile durum sorulur; sağlayıcı belgeyi tanıyorsa durum ilerler, tanımıyorsa belge kuyruğa döner. "Tanımıyor" yanıtı gönderimden hemen sonra yanıltıcı olabileceğinden belge ancak `RequeueAfterSeconds` (120 sn) dolunca kuyruğa döner; **gerçek sağlayıcı adaptörü aynı ETTN ile ikinci gönderimi tekilleştirmek zorundadır.** Deneme sayısı `MaxAttempts`'e (10) ulaşırsa `failed` olur. Kuyruk önce ve sırayla işlenir; yoldaki belgeler ayrı partide ve rastgele seçilir (bekleyen belgeler yeni gönderimi aç bırakmaz). Sağlayıcı hatasının ayrıntısı kayda yazılmaz (genel ileti ve hata türü). `sent`/`delivered` belgelerin durumu her turda sorulur. İş tenant bağlamında, bölüm ve lisans denetimiyle, zamanlayıcının tenant kilidi altında çalışır.

**K10 — İptal ve yeniden deneme:** gönderilmemiş (`queued`, `failed`) belge, sağlayıcıda bulunmadığı doğrulanarak iptal edilir. Sağlayıcıya ulaşmış **e-Arşiv** gerekçeyle sağlayıcıda iptal edilir; ulaşmış **e-Fatura bu ekrandan iptal edilemez** (GİB kuralı: Temel faturada KEP/noter ya da iade faturası, Ticari faturada alıcının reddi). `sending` belge iptal edilemez. `failed` belge "yeniden dene" ile `sending`e alınır (önce durum sorulur). **Etkin e-belgesi olan satış faturası iptal edilemez**; önce e-belge iptal edilir ya da reddedilir. Satış faturası iptali ile e-belge gönderimi şirketin aynı işlem kilidini alır, ikisi aynı anda geçemez.

**K11 — İzinler ve bölüm:** `accounting.edocuments.read|send|cancel|settings`; şablonlarda muhasebeci dördünü, muhasebe elemanı ve izleyici yalnız okumayı alır. Bölüm `accounting.e-documents` (ADR-0062; satış faturalarına bağlı). *Plandan sapma:* bölüm altyapısında "varsayılan kapalı" seçeneği olmadığından bölüm varsayılan açıktır; şirket ayarı (profil) girilmeden gönderim zaten yapılamaz.

**K12 — Veri:** üç tablo da `TenantId` + RLS altında ve `ICompanyScoped`'dir; tenant dışa aktarımı ve silmesi kapsar. `EDocuments (TenantId, InvoiceId)` faturaya, olaylar belgeye bağlıdır. Migration yalnız yeni tablo ve dizin ekler (geriye uyumlu).

## Sonuçlar

- Entegratör seçilmeden uçtan uca akış (tür seçimi, numara, UBL, kuyruk, durum, iptal) çalışır ve testlidir; gerçek adaptör `IEDocumentProvider`'ın ikinci uygulaması olarak eklenir.
- UBL çıktısı GİB şematron doğrulamasından geçirilmemiştir; gerçek entegratörün test ortamında doğrulanacaktır (dilim 2). O zamana kadar çıktı resmi belge değildir.
- Sağlayıcıda görüntü/PDF alma, e-posta ile iletim ve mükellef listesinin önbelleği yoktur (dilim 2).

## Sonraki dilimler

2. Gerçek entegratör adaptörü (kimlik bilgisi saklama, test ortamı doğrulaması, görüntü/PDF). 3. Gelen e-fatura (alış faturasına dönüştürme, kabul/ret). 4. İade faturası, tevkifat, istisna kodları, e-İrsaliye.
