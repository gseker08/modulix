# ADR-0067: Firma e-posta ayarları ve gönderim kayıtları (dilim d1a-3)

- **Durum:** Kabul edildi, 11 Aralık 2026.
- **Bağlam:** E-posta kuyruğu ve dispatcher platformdadır (tenant bağlamsız, RLS dışı). Firmalar giden e-postada kendi görünen adını ve yanıt adresini istiyor, ayrıca kendi gönderimlerini izleyip başarısızı yeniden denemek istiyor.

## Kararlar

- **Global tablo:** ayarlar `platform.TenantEmailSettings`'te tutulur (firma başına tek satır, sürüm alanı). Dispatcher tenant bağlamı olmadan çalıştığı için tablo RLS dışındadır; bunun karşılığı olarak serviste her sorgu `TenantId` süzgeçlidir. Tablo tenant-export ve tenant-delete kapsamındadır.
- **Gönderen:** From adresi platformundur (SPF/DKIM ve kötüye kullanım riski); firma yalnızca görünen ad ve Reply-To tanımlar. Ayar kuyruğa yazarken değil gönderim anında uygulanır.
- **Platform e-postası:** `TenantId`'siz satıra (parola sıfırlama, davet vb.) firma ayarı asla uygulanmaz.
- **Gönderim kayıtları:** liste ve özet gövdesizdir (alıcı, konu, durum, sayaçlar, kısaltılmış hata); denetim kaydına da gövde girmez.
- **Yeniden deneme:** yalnızca `Failed` satır, satır başına en çok 3 el ile deneme; koşullu `ExecuteUpdate` ile (dispatcher yalnızca Pending talep eder, çakışmaz); güncelleme ve denetim kaydı tek transaction'dadır.
- **İzinler:** `core.email.read` (okuma), `core.email.manage` (ayar yazma, yeniden deneme).
- **Sonraya:** dilim 2 firma SMTP'si (sırların saklanması ayrı karar), dilim 3 posta kutuları.

## Sonuçlar ve riskler

- Platform tablosunda tenant süzgeci unutulursa RLS koruması yoktur; testler tenant izolasyonunu denetler ve yeni sorgu bu kurala uymalıdır.
- Firma yalnız ad ve Reply-To değiştirebildiği için sahte gönderen (spoofing) yüzeyi açılmaz; kendi alan adıyla gönderim dilim 2'ye kalır.
- Yeniden deneme sınırı kötü adreslere sonsuz döngüyü önler; sınır dolunca satır Failed kalır (409).
- Migration yalnızca yeni tablo ekler; geriye uyumludur, geri dönüş önceki sürüme dönmektir.
