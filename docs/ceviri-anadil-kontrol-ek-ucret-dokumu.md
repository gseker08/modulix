# Çeviri anadil kontrolü: teklif ek ücret dökümü (ADR-0034, dilim 26)

Teklifin ek ücret hesap dökümündeki sunucu cümleleri (uygulanmayan kuralın nedeni ve uygulanan kuralın hesabı) sözlüğe taşındı; `GET /api/crm/quotes/{id}/surcharges` bu cümleleri kullanıcının dilinde döndürür. en/az metinleri taslaktır; gözden geçirme için [ceviri-anadil-kontrol-e8.md](ceviri-anadil-kontrol-e8.md) belgesine bakın (yer tutucular `{0}`, `{1}` … aynı sayıda ve anlamda kalır; sayılar ve para birimi kodları değişmez).

Toplam 16 anahtar.

| Anahtar | Türkçe (kaynak) | English | Azərbaycanca | Öneri |
|---|---|---|---|---|
| `server.surcharge.skip.currency` | Kural {0}, teklif {1} para biriminde. | The rule is in {0}; the quote is in {1}. | Qayda {0} valyutasındadır, təklif {1} valyutasındadır. | |
| `server.surcharge.skip.group-closed` | Aynı gruptaki birleşmeyen bir kural çalıştı. | A non-combinable rule in the same group has already run. | Eyni qrupda birləşməyən qayda artıq işləyib. | |
| `server.surcharge.skip.condition` | Koşul sağlanmadı: {0} {1} {2}. | Condition not met: {0} {1} {2}. | Şərt ödənilmədi: {0} {1} {2}. | |
| `server.surcharge.skip.missing-value` | Eksik değer: {0}. | Missing value: {0}. | Çatışmayan dəyər: {0}. | |
| `server.surcharge.skip.missing-base` | Eksik taban: {0}. | Missing base: {0}. | Çatışmayan baza: {0}. | |
| `server.surcharge.skip.no-group-items` | Grupta kalem yok. | No items in the group. | Qrupda element yoxdur. | |
| `server.surcharge.skip.minimum-met` | Asgari bedel aşıldı ({0} ≥ {1}). | Minimum charge exceeded ({0} ≥ {1}). | Minimum məbləğ aşılıb ({0} ≥ {1}). | |
| `server.surcharge.skip.within-free` | Süre serbest süre içinde ({0} ≤ {1}). | Duration is within the free period ({0} ≤ {1}). | Müddət pulsuz müddətin daxilindədir ({0} ≤ {1}). | |
| `server.surcharge.skip.zero` | Hesaplanan tutar sıfır. | The calculated amount is zero. | Hesablanmış məbləğ sıfırdır. | |
| `server.surcharge.explain.fixed` | {0}{1} = {2} {3} | {0}{1} = {2} {3} | {0}{1} = {2} {3} | |
| `server.surcharge.explain.percent` | %{0} × {1}{2} = {3} {4} | {0}% × {1}{2} = {3} {4} | %{0} × {1}{2} = {3} {4} | |
| `server.surcharge.explain.minimum` | asgari {0} − mevcut {1} = {2} {3} | minimum {0} − current {1} = {2} {3} | minimum {0} − mövcud {1} = {2} {3} | |
| `server.surcharge.explain.duration-flat` | {0} × {1} birim{2} = {3} {4} | {0} × {1} units{2} = {3} {4} | {0} × {1} vahid{2} = {3} {4} | |
| `server.surcharge.explain.duration-percent` | %{0} × {1} × {2} birim{3} = {4} {5} | {0}% × {1} × {2} units{3} = {4} {5} | %{0} × {1} × {2} vahid{3} = {4} {5} | |
| `server.surcharge.skip.no-quote-lines` | Teklifte kalem yok. | The quote has no lines. | Təklifdə sətir yoxdur. | |
| `server.surcharge.skip.no-tax-rate` | Vergi oranı tanımlı değil. | No tax rate is defined. | Vergi dərəcəsi təyin edilməyib. | |
