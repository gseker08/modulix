# Tema tokenları

Kaynak: `src/Modulix.Web/wwwroot/css/tokens.css` içindeki `:root, [data-theme="light"]` ve `[data-theme="dark"]` blokları. Bileşenler yalnızca bu adları kullanır.

## Marka renkleri

Modulix paleti **saf monokrom** (14.12.2026 kararı, "Yön A"): siyah/beyaz ve nötr griler; renk yalnızca durum (başarı, uyarı, hata) ve grafik verisinde kalır. Önceki lacivert / mavi / turkuaz paleti (31.10.2026) bu kararla kalktı. Logo (`wwwroot/img/modulix-logo*.png`, `modulix-mark*.png`, `favicon.png`, `icon-192.png`) monokromdur; koyu tema için `-dark` sürümleri. Dolu siyah (koyu temada dolu beyaz) yalnızca birincil düğmede kullanılır; aktif modül kartı, avatar, geçerli sayfa düğmesi ve sekme sayacı nötr yüzey + çerçeve ile seçilir.

| Token | Açık | Koyu | Kullanım |
|---|---|---|---|
| `--mx-brand-navy` | `#111113` | — | Ana marka rengi: birincil düğme dolgusu (`--mx-fill-primary`), logo |
| `--mx-brand-navy-light` | `#2A2A2E` | — | Koyu nötr ikinci ton (hover) |
| `--mx-brand-primary` | `#1F1F23` | `#F4F4F5` | Ana etkileşim rengi: birincil buton, bağlantı, odak, aktif sekme, aktif menü çizgisi |
| `--mx-brand-primary-hover` | `#000000` | `#FFFFFF` | Hover/active |
| `--mx-brand-teal` | `#8A8A92` | `#A1A1AA` | Nötr orta gri (adı geriye uyum için kaldı) |
| `--mx-brand-teal-dark` | `#3F3F46` | `#D4D4D8` | Nötr koyu gri (adı geriye uyum için kaldı) |

Birincil renk beyaz metinle çok yüksek kontrast verir (AA üstü); koyu temada birincil açık gri/beyazdır ve metni `--mx-text-on-brand` (`#0C0C0D`) olur.

## Yüzey ve metin

| Token | Açık | Koyu |
|---|---|---|
| `--mx-background` | `#FFFFFF` | `#0C0C0D` |
| `--mx-surface` | `#FFFFFF` | `#171718` |
| `--mx-surface-muted` | `#F4F4F5` (seçili menü, hafif vurgu) | `#1F1F21` |
| `--mx-surface-control` | `#EBEBED` (ikincil düğme dolgusu, avatar, geçerli sayfa düğmesi) | `#29292C` |
| `--mx-surface-control-hover` | `#DCDCE0` (ikincil düğme hover/basılı) | `#3A3A3F` |
| `--mx-surface-hover` | `#F7F7F8` | `#1B1B1D` |
| `--mx-border` | `#E4E4E7` | `#2C2C30` |
| `--mx-border-strong` | `#C4C4C9` | `#48484E` |
| `--mx-text-primary` | `#18181B` | `#EDEDEF` |
| `--mx-text-secondary` | `#63636B`* | `#A1A1AA` |
| `--mx-text-quiet` | `#44444B` (tablo gövde hücre metni) | `#B4B4BC` |
| `--mx-text-label` | `#33333A` | `#D0D0D5` |
| `--mx-text-on-brand` | `#FFFFFF` | `#0C0C0D` |

\* Referanstaki `#64748B` sayfa zemininde 4.47:1, seçili menü zemininde 4.32:1 kontrast verdiği için WCAG AA'yı (4.5:1) sağlayan en yakın ton `#5D6B81` seçildi (sayfa zemininde 5.1:1, seçili menü zemininde 4.9:1).

## Durum renkleri (semantik, marka renklerinden ayrı)

`--mx-success #10B981`, `--mx-warning #F59E0B`, `--mx-danger #EF4444`, `--mx-info #0EA5E9`, metin olarak hata için `--mx-danger-text`.

Bu doygun renkler küçük metinde kullanılmaz. Rozet ve uyarılarda açık zemin + koyu metin çiftleri kullanılır:

| Ton | Zemin / metin (açık) | Kontrast |
|---|---|---|
| `--mx-tone-neutral-*` | `#F0F0F2` / `#4B4B53` | 7.6:1 |
| `--mx-tone-brand-*` | `#ECECEE` / `#27272A` | 12.6:1 |
| `--mx-tone-info-*` | `#E0F2FE` / `#075985` | AA |
| `--mx-tone-success-*` | `#D1FAE5` / `#065F46` | 6.8:1 |
| `--mx-tone-warning-*` | `#FEF3C7` / `#92400E` | 6.4:1 |
| `--mx-tone-danger-*` | `#FEE2E2` / `#991B1B` | 6.8:1 |
| `--mx-tone-violet-*` | `#EDE9FE` / `#5B21B6` | 7.6:1 |
| `--mx-tone-teal-*` | `#ECECEE` / `#3F3F46` | 8.9:1 |

Nötr tonal yüzeylerin hover/basılı zemini (`btn-tonal`, satır eylemleri, etiket kaldırma düğmesi) `--mx-border-strong`dur (açık `#C4C4C9`, koyu `#48484E`; `--mx-tone-brand-fg` ile AA). `--mx-tone-info-*` yalnızca bilgi rozeti ve uyarısı içindir.

Aktivite aileleri bu tonlara bağlıdır (`fam-*` sınıfları `--fam-bg` / `--fam-fg` verir): görev → teal, arama → violet, toplantı → info, ziyaret → warning, e-posta → success, meşgul (özel) → neutral.

Koyu temada her ton koyu zemin + açık metin olarak yeniden tanımlıdır (en düşük 8:1 civarı; marka tonu `#2A2A2E` / `#EDEDEF` 12.2:1).

## Belge kâğıdı

Belge şablonu düzenleyicisinin kâğıdı PDF çıktısını temsil eder; bu yüzden tokenlar yalnız `:root`'ta bir kez tanımlıdır ve koyu tema ezmez.

| Token | Değer | Kullanım |
|---|---|---|
| `--mx-paper-bg` / `--mx-paper-text` | `#FFFFFF` / `#18181B` | Kâğıt zemini ve metni |
| `--mx-paper-muted` | `#63636B` | Üst/alt bilgi |
| `--mx-paper-border` | `#D4D4D8` | Ayırıcı ve tablo çizgisi |
| `--mx-paper-chip-bg` / `--mx-paper-chip-text` | `#ECECEE` / `#27272A` | Alan çipi |
| `--mx-paper-chip-warn-bg` / `--mx-paper-chip-warn-text` | `#FEF3C7` / `#92400E` | Uyarılı alan çipi |

## Tipografi

Yazı tipi **Manrope** (OFL lisanslı, değişken ağırlık 400–800). Dosyalar `wwwroot/fonts/` altından yerel sunulur (`manrope-latin.woff2`, `manrope-latin-ext.woff2`; `latin-ext` Türkçe karakterleri ve ₺ simgesini içerir), `@font-face` bildirimi `app.css` başındadır; dış CDN'e bağımlılık yoktur (on-prem uyumlu). Yüklenemezse Segoe UI / system-ui'ye düşer. Önceki yazı tipi Inter'di (31.10.2026 → seçenek 4 kararı).

| Token | Değer | Kullanım |
|---|---|---|
| `--mx-fs-page-title` | 28px / 700 | `h1` |
| `--mx-fs-section-title` | 18px / 650 | `h2` |
| `--mx-fs-card-title` | 16px / 600 | `h3` |
| `--mx-fs-body` | 14px | gövde, buton, input |
| `--mx-fs-label` | 13px / 600 | `form-label` |
| `--mx-fs-helper` | 12px | yardım metni, doğrulama, rozet, tablo başlığı |
| `--mx-fs-table` | 14px | tablo hücresi |
| `--mx-fs-kpi` | 24px / 700 | KPI/özet değerleri |
| `--mx-fs-hero` | 44px / 800 | pano bandının ana rakamı (telefonda 34px) |

## Boşluk, köşe, gölge

- Boşluk (4px tabanlı): `--mx-space-1` 4px · `-2` 8px · `-3` 12px · `-4` 16px · `-5` 20px · `-6` 24px · `-8` 32px.
- Köşe: input 9px, button 10px, card 12px, drawer 16px, modal 16px, badge hap (999px) (`--mx-radius-*`).
- Gölge: `--mx-shadow-control` (etkin sekme gibi küçük denetimler), `--mx-shadow-card` (kart), `--mx-shadow-raised` (hover), `--mx-shadow-popover` (açılır menü/panel): siyah tabanlı (`rgba(0,0,0,…)`), yumuşak. Parlama gölgesi (`--mx-shadow-glow`) 12.11.2026'da kaldırıldı; düğmeler `--mx-shadow-control` / `--mx-shadow-raised` kullanır.
- Birincil eylem (CTA, 12.11.2026 görsel kararı): `--mx-gradient-cta` (açık `#2E2E33` → `#111113`, beyaz metin; koyu `#FFFFFF` → `#D4D4D8` + koyu metin), `--mx-gradient-cta-hover`, ışıma `--mx-shadow-cta` / `--mx-shadow-cta-hover`. `.btn-primary`, bildirim sayacı bunu kullanır. Etkin sekme çizgisi `--mx-gradient-tab-line` (siyah→gri; koyu temada beyaz→gri).
- Kabuk yüzeyleri: `--mx-panel-bg` (içerik paneli degradesi), `--mx-panel-border`, `--mx-radius-panel` (24px), `--mx-shadow-panel`. Kart köşesi `--mx-radius-card` 16px'tir.
- Düğme renkleri: `--mx-fill-primary` artık birincil düğmede kullanılmaz (eski çizgili stil kalktı; token geriye uyumluluk için kalır); `--mx-fill-danger` yıkıcı onay düğmesinin dolgusudur. Değerler: `--mx-fill-primary` (açık temada `--mx-brand-navy` `#111113`, hover `--mx-brand-navy-light`; koyu temada `#EDEDEF`, hover `#FFFFFF`) ve `--mx-fill-danger` (`#DC2626`, hover `#B91C1C`; koyu temada `#F87171`, hover `#FCA5A5`). Metin `--mx-text-on-brand` (beyaz / `#0C0C0D`); kontrast AA (en düşük: beyaz üstünde `#DC2626` yaklaşık 4,8:1).
- Marka degradesi: `--mx-gradient-brand` (`#3F3F46` → `#18181B`; koyu temada `#FFFFFF` → `#C4C4C9` + koyu metin) etkin sekme çizgisi ve sayaç rozeti, etkin çip, bölüm kartı ikonu için; `--mx-gradient-brand-hover` hover durumu; `--mx-nav-active-bg` seçili menü öğesi. Pano bandı için `--mx-gradient-hero` (açık sağ uç `#3F3F46`, koyu `#34343A`; ikincil metin `--mx-text-on-hero-muted` ile AA), kutular `--mx-hero-tile` / `--mx-hero-tile-hover`. Beyaz metinle en düşük kontrast 4.5:1'dir (AA); bu yüzden açık uç `#3F3F46`'dan açık tutulmaz. Güzergâh haritası (`--mx-map-*`) nötr koyu gri zemin kullanır; rota renkleri veri rengidir.
- Pano göstergesi (`dash-hero`, `GoalMeter`): bant `--mx-gradient-hero` ve `--mx-text-on-hero*` tokenlarını kullanır. `--mx-hero-track` gösterge zemini, `--mx-hero-line` ayırıcı, `--mx-hero-fill-realized` ve `--mx-hero-fill-weighted` gösterge dolguları (zeminle en az 3:1). Bant parlama gölgesi almaz.
- Seçilebilirlik (14.12.2026): tablodaki kayıt adı bağlantısı ağırlık 800, `--mx-text-primary` renkli, alt çizgisiz ve sonunda 14 px sağ-yukarı ok (`--mx-text-secondary`, mask SVG) taşır; `.page-breadcrumb a` kalın ve birincil renklidir.
- Odak: `--mx-focus-ring` (3px, birincil rengin %28'i).
- Kabuk: `--mx-header-height` 64px, `--mx-sidebar-width` 248px, `--mx-sidebar-collapsed-width` 72px, `--mx-control-height` 36px (dokunmatik ekranda 44px; `btn-sm` 30px, dokunmatikte 36px).

## Grafik serileri

`--chart-c0` … `--chart-c5`: siyah, koyu gri, amber, gri, kırmızı, açık gri (c2 ve c4 durum rengidir). Koyu temada açık tonları tanımlıdır.

## Firmanın değiştirebileceği tokenlar (E8, 22.11.2026)

Çalışma alanı rengi (CRM epik E8, R4) için firma yöneticisi tasarım sistemini değil, aşağıdaki **kapalı listeyi** değiştirir. Liste dışındaki her token (yüzey, metin, durum, ton, tipografi, boşluk, köşe, gölge; CTA degradesi ve ışıması vurgudan türer) bütün firmalarda aynıdır; firma bileşene ya da ekrana özel renk veremez. Firma ayarı yoksa `tokens.css` varsayılanları geçerlidir.

| Firma ayarı | Etkilediği token | Açık / koyu | Kullanım |
|---|---|---|---|
| Vurgu rengi (açık tema) | `--mx-brand-primary` | firma değeri | Bağlantı, odak, aktif sekme çizgisi, aktif menü çizgisi, `--bs-primary`, `--bs-link-color` |
| Vurgu rengi (koyu tema) | `--mx-brand-primary` | firma değeri | Aynı; koyu zeminde açık ton gerekir |

Firmadan yalnızca bu iki değer (açık/koyu, `#RRGGBB`) alınır; Web (`shell.js`) şunları **türetir**, firma ayrıca girmez: `--mx-brand-primary-rgb` (rgb üçlüsü), `--mx-brand-primary-hover` (açık temada %12 koyulaştırılmış, koyu temada %12 açılmış ton) ve odak halkası (`--mx-focus-ring` zaten `-rgb`'den üretilir). Birincil düğmenin (CTA) degradesi de vurgudan türetilir: `--mx-gradient-cta` vurgudan başlayıp açık temada %20 koyulaşan, koyu temada %20 açılan uca gider; `--mx-gradient-cta-hover` %12 → %30, ışıma `--mx-shadow-cta*` vurgunun rgb'siyle (açık 0.28, koyu 0.18 alfa; hover'da +0.08). Uçlar vurgudan yalnızca beyaz metne (açık) ya da koyu metne (koyu) doğru uzaklaştığı için yukarıdaki kontrast kuralı CTA için de yeterlidir. Firma ayarı yoksa `tokens.css`'teki monokrom degrade aynen geçerlidir. `--mx-brand-teal*` ile marka degradesi (`--mx-gradient-brand*`) sabit kalır.

**Kontrast kuralı (sunucuda doğrulanır, geçmeyen renk reddedilir; arayüz yalnızca önizler):**

- Açık tema: vurgu rengi `--mx-surface` (`#FFFFFF`) üzerinde en az 4.5:1 (bağlantı/odak metni) ve `--mx-text-on-brand` (`#FFFFFF`) ile en az 4.5:1 (vurgu dolgulu sayaç rozeti, etkin çip). Sayfa zemini ve seçili menü zemini kurala girmez: varsayılan marka rengi bu kuralı rahatça geçer.
- Koyu tema: vurgu rengi `--mx-surface` (`#171718`), `--mx-background` (`#0C0C0D`) ve `--mx-surface-muted` (`#1F1F21`) üzerinde en az 4.5:1 ve `--mx-text-on-brand` (`#0C0C0D`) ile en az 4.5:1.
- Kontrast WCAG göreli parlaklığı ile hesaplanır; hesap tek yerde (sunucu) yazılır, Web önizlemesi aynı sonucu API'den alır.
- Firma yalnızca `#RRGGBB` verebilir (ad, `rgb()`, `var()`, alfa kabul edilmez); değer CSS'e yazılmadan önce bu desenle doğrulanır, bu yüzden CSS enjeksiyonu yoktur.

**Uygulama biçimi:** Ayarlar `core.appearance.accent-light` ve `core.appearance.accent-dark` anahtarlarıyla Yönetim > Ayarlar'da tutulur (migration gerekmez, firma ayarı deposu). Web, oturum yüklenince bunları okur ve `<style id="mx-accent-style">` ile yalnızca yukarıdaki tokenleri (`--mx-brand-primary`, `-hover`, `-rgb` ve CTA degrade/ışıma tokenleri) açık/koyu temaya göre yazar; bileşen CSS'i değişmez. Ayar yoksa hiçbir şey yazılmaz. Yönetim > Ayarlar'daki renk seçici (`AccentColorField`) rengi `POST /api/settings/accent/preview` ile (sunucudaki aynı kural) kaydetmeden önce denetler ve rengi, seçilen temanın yüzeyini taşıyan (`data-theme`) bir önizleme kutusunda yalnızca `--mx-brand-primary` geçersiz kılınarak gösterir. Marka renginin açık ve koyu temada ekran görüntüsü kontrolü (görsel QA) yeni değer için de yapılır.

Karar kaydı ve rol bazlı menü düzeni: [ADR-0055](../adr/0055-calisma-alani-rengi-ve-rol-menusu.md). Hover tonu sunucuda ayrıca doğrulanmaz: türetme temel renkten daha okunaklı bir ton verir (ADR'de gerekçe).

**Kapsam dışı (bu liste büyütülmeden eklenmez):** yazı tipi, durum renkleri, yüzey/metin renkleri, köşe ve gölge. Yeni bir token firmaya açılacaksa önce bu tabloya, kontrast kuralıyla birlikte yazılır.

## Geriye uyumluluk

Eski adlar (`--mx-indigo`, `--mx-lilac`, `--mx-cream`, `--mx-ink`, `--mx-muted`, `--mx-teal`, `--mx-radius`, `--mx-shadow`…) yeni tokenlara takma addır; mevcut CSS çalışmaya devam eder. Adları eski paletten kalmadır (`--mx-indigo` artık birincil maviyi, `--mx-lilac` seçili menü zeminini verir). Yeni kodda kullanılmaz, dokunulan kurallarda yeni adlara geçilir.
