# ADR-0081: Satış hedefi kayıt kapsamı

- **Durum:** Kabul edildi, 27 Aralık 2026.
- **Bağlam:** Rol/kapsam denetimi, satış hedeflerinin ([ADR-0035](0035-raporlama-ve-satis-tahmini.md)) kayıt kapsamına (ADR-0026, ADR-0030, ADR-0070) uymadığını gösterdi: `crm.sales-targets.read|manage` izni olan herkes bütün hedefleri görüyor ve yazıyordu.

## Kararlar

- **K1 Kapsam hedefin kapsamından çözülür:** sorumlu alanı eklenmez (migration yok). Kayıt türü `crm.sales-target` kapsamlı türdür; rolün varsayılan kapsamı ve türe özel istisnası uygulanır. Kural tek yerdedir (`SalesTargetScope`). Sahip kümesi "Tümü" ise süzgeç yoktur.
- **K2 Okuma:** firma hedefi izni olan herkese; kullanıcı hedefi sahibi kapsamdaysa; ekip hedefi okuyan ekibin etkin üyesiyse ya da ekibin bütün etkin üyeleri kapsamdaysa. Üyesiz ya da silinmiş ekibin hedefi yalnız "Tümü" kapsamında görünür.
- **K3 Yazma okumadan dardır** (güncelleme, silme, atama): firma hedefi yazılamaz; ekip hedefi yalnız bütün etkin üyeler yazma kapsamındaysa (üyelik yazma vermez); kullanıcı hedefi sahibi yazma kapsamındaysa. Aynı kural oluşturmada uygulanır. Kayıt deposu sözleşmesine bunun için işleme duyarlı `IsInOwnerScopeAsync` eklendi; varsayılanı eski kuraldır.
- **K4 Paylaşım yok:** kapsamlı olmak türü paylaşılabilir yapardı (ADR-0069); `IRecordStore.SupportsSharing` ile kapatıldı. Diğer türlerin davranışı değişmez.
- **K5 Okuma yolları:** liste, tek kayıt, revizyon, rapor veri kümesi, dışa aktarma, hedef ağacı, satış genel görünümü ve ekip analizi aynı süzgeçten geçer. Gizli hedef üst toplama girmez; ağaç "kapsamınız kısıtlı" uyarısı verir; genel görünüm, hedef kapsamı gerçekleşenin kapsamından darsa ve firma hedefi yoksa hedef göstermez ("None"), kısmi toplamı bütün gerçekleşenle kıyaslamaz.
- **K6 Çakışma doğrulaması kapsamsızdır:** aynı kapsam, ölçüt ve dönemde ikinci hedef, mevcut hedef görünmese de reddedilir. Bu, gizli bir hedefin var olduğunu belli edebilir; değeri sızdırmaz ve veri bütünlüğü için kabul edilmiştir.

## Yükseltme notu

- `crm.sales-targets.read|manage` taşıyan ve kapsamı "Tümü" olmayan roller bu sürümden sonra daha az hedef görür; `manage` sahibi olanlar firma hedefini artık yazamaz. Gerekiyorsa role `crm.sales-target` türü için "Tümü" istisnası verilir.
- Kapsamı "Tümü" olan roller (hazır "Satış yöneticisi" ve "Salt okur" dahil) etkilenmez.
- Yönetici hiyerarşisi (ADR-0070) okuma kapsamını genişletir.
- Veri göçü gerekmez.
