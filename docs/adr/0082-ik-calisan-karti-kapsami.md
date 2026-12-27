# ADR-0082: İK çalışan kartı kayıt kapsamı

- **Durum:** Kabul edildi, 27 Aralık 2026.
- **Bağlam:** `hr.employees.read` olan herkes bütün çalışan kartlarını (sicil, işe giriş, çalışma yeri, notlar, özel alanlar, görev geçmişi) görüyordu; rehber ve organizasyon şeması aynı uçtan okuduğu için kart daraltılamıyordu. Kullanıcı kararı: kartın tamamı kayıt kapsamına girer (çalışan yalnız kendi kartını görür), rehber ve şema için ayrı okuma yolu yazılır.

## Kararlar

- **K1 Sahip bağlı kullanıcı hesabıdır:** `hr.employee` kapsamlı türdür, sahip alanı `userId`; migration yoktur. Hesabı olmayan kart yalnız "Tümü" kapsamında görünür ve yazılır. Rolün varsayılan kapsamı, türe özel istisna, platform tavanı ve yönetici hiyerarşisi (ADR-0070; yalnız okuma) uygulanır. Kart paylaşılamaz.
- **K2 Rehber ve şema ayrı uçtur:** `GET /api/hr/directory` (arama, departman, kimlikler, sayfa) ve `GET /api/hr/org-chart` (ayrılmamışlar, en çok 2000), izin `hr.employees.read`. Kayıt boru hattından geçer (tenant, lisans, izin, gizli alan), sorumlu kapsamı uygulanmaz. Yanıt beyaz listedir: kimlik, ad soyad, unvan, departman, yönetici, iş e-postası, iş telefonu, izinde mi. Sicil numarası, kullanıcı hesabı, özel alan, kişisel ve özlük alanı yoktur; arama sicil numarasıyla eşleşmez. Ayrılanlar yalnız kimlikle (yönetici ve bordro satırı adı) ya da kartı yazan ve bordroyu görenin çalışan seçim listesinde döner; kartı yazamayan ve bordroyu göremeyene ayrılanın e-postası ve telefonu boş gelir, kimlikle çözümlemede arama uygulanmaz. Alan yetkisiyle gizli olan e-posta, telefon ve unvan aramada da eşleşmez.
- **K3 Görev geçmişi kartı izler:** `hr.employee-position` kapsamı `hr.employee` kapsamıdır.
- **K4 Yazma:** `hr.employees.write` ve güncelleme kapsamı. Kullanıcı hesabını bağlamak ya da değiştirmek güncelleme kapsamının "Tümü" olmasını ister; aksi halde yazan, kartı kendi kapsamına alabilirdi. Dar kapsamlı rol bu yüzden yeni kart açamaz. Karta not ve dosya eklemek güncelleme kapsamı ister.
- **K5 Özlük belgeleri (ADR-0079):** özlük izni olan, kartını kapsamında gördüğü kişilerin belgelerini okur (yazmada güncelleyebildiği). İzni olmayan yalnız kendi belgelerini okur. Kural ve arka plan kimliği kapsamsızdır.
- **K6 Yönetici seçicisi muaftır:** `hr.employee.manager` çalışan kartını yazabilene kapsamsız arar (yönetici kendi kapsamı dışında olabilir). Yalnız güncel çalışanları listeler, ikincil bilgi yalnız unvandır ve sicille eşleşmez; kayıttaki yöneticinin adı ayrılmış olsa da kimlikle çözülür. Diğer çalışan seçicileri (izin, masraf, zimmet, süreç) kart kapsamını uygular.
- **K7 Zimmet tutanağı:** sicil ve unvan boru hattından yalnız sorumlu kapsamı atlanarak okunur; `hr.employees.read` yoksa ya da alan gizliyse boş basılır.
- **K8 Kapsamsız kalanlar:** tekillik ve yönetici döngüsü denetimleri, diğer İK depolarının (izin, masraf, zimmet, bordro) çalışanı okuması, olay ve kural işleyicileri.

## Yükseltme notu

- Kapsamı "kendi" olan roller (hazır "Çalışan (rehber)" ve "Yönetici (izin onayı)") artık yalnız kendi çalışan kartını (ve yönetici hiyerarşisindeki astlarınkini) görür. Herkesin kartını görmesi gereken role `hr.employee` türü için "Tümü" verilir. Rehber ve organizasyon şeması değişmez.
- Kapsamı "Tümü" olmayan kart yazan roller (içe aktarma ve departman eşlemesi dahil) yalnız kapsamındaki kartları günceller ve yeni kart açamaz.
- Veri göçü gerekmez.
