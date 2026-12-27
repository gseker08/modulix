# ADR-0084: Onay talebi kayıt kapsamı

- **Durum:** Kabul edildi, 27 Aralık 2026.
- **Bağlam:** Onay talebini yalnız katılanlar (talep sahibi, onaycı, vekil, karar veren) ve `core.approvals.manage` sahipleri görüyordu; ekibinin taleplerini izlemesi gereken kişi için kayıt kapsamı (ADR-0026, ADR-0030, ADR-0070) etkisizdi. Okuma kapsamı normalde bütün rollerin birleşimi ve varsayılanı "Tümü" olduğundan düz uygulama görünürlüğü ilgisiz rollerle açardı.

## Kararlar

- **K1 Kapsam kaynağı:** yalnız `core.approvals.decide` ya da `core.approvals.manage` içeren rollerin kapsamı sayılır (yönetici sistem rolü her zaman). Yalnız `core.approvals.request` taşıyan rol sayılmaz: talep açma izni hemen her kullanıcıda vardır ve rol kapsamının varsayılanı "Tümü" olduğundan sıradan kullanıcı firmanın bütün taleplerini görürdü. Hiçbiri yoksa kapsam "kendi"dir. Kural tek yerdedir (`MembershipPermissions.ContributingRoles`); diğer türlerin hesabı değişmez.
- **K2 Tür:** `core.approval-request` kapsam türleri listesine eklenir: rol ekranında türe özel kapsam ve işlem düzeyi, platform tavanı ve yönetici hiyerarşisi (yalnız okuma) uygulanır. Kapsam talep sahibine (`RequesterId`) göredir.
- **K3 Katılım ve görünürlük ayrıdır:** liste ve ayrıntı "katıldığım ya da kapsamımdaki" talepleri gösterir. Karar, geri çekme, "bekleyenlerim", "açtıklarım" ve pano sayaçları yalnız katılıma bakar; kapsamla gören karar veremez.
- **K4 Yeniden atama:** `core.approvals.manage` yanında talep sahibi güncelleme kapsamında olmalıdır (aksi halde 403). Hepsini görme değişmez.
- **K5 Kayıt bilgisi:** yalnız kapsamla görülen talepte, kaydı (ya da ilgili alanı) okuyamayana kayıt adı, kimliği, bağlantısı, tutarı ve para birimi boş döner; başlık kayıt adından dolmuşsa süreç adı gösterilir.
- **K6 Destek üyeliği:** rol onaycısı sayılmaz (ADR-0027 eki).

## Bilinen sınırlar

- Arama sorgu seviyesindedir: kapsamla görülen talepte kayıt adından dolan başlık, kaydı okuyabilen için de aranmaz.
- Tutara ve başlığa göre sıralamada, yalnız kapsamla görülen ve kayda bağlı taleplerin sıralama anahtarı nötrdür (tutar boş, başlık yerine süreç adı): sıralama gizli tutarı ya da kayıt adını açığa çıkarmaz. Kaydı okuyabilen kapsam izleyicisinde de bu satırlar tutara göre sıralanmaz (bilinen sınır).
- Kapsamla görülen kayda bağlı her satır için ayrı bir kayıt okuması yapılır (sayfa başına en çok 100; bilinen maliyet).
- Kural şablonundan üretilen (kayıt adı ile birebir aynı olmayan) başlık da elle yazılan başlık gibi maskelenmez.
- Elle yazılan başlık, açıklama ve karar notu maskelenmez.

## Yükseltme notu (migration yok)

- **Görünürlük genişler:** rol kapsamının varsayılanı "Tümü"dür; yalnız `core.approvals.decide` ya da `manage` taşıyan ve daraltılmamış roller firmanın bütün onay taleplerini salt okunur görür (yalnız talep açma izni olan rol için görünürlük değişmez). İstenmiyorsa rolde "Onay talebi" türüne "Kendi" (ya da "Ekip") kapsamı verilir ya da platform tavanı konur.
- **Yeniden atama daralabilir:** `manage` izni olup onay talebi güncelleme kapsamı dar olan rol, kapsam dışı talebin onaycısını değiştiremez.
- **Destek ve etkin olmayan üyelik** doğrudan atanmış rolle de onaycı olarak görünmez.
