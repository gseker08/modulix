#!/usr/bin/env bash
# CI: entegrasyon testlerini N parcaya boler ve verilen parcanin `dotnet test --filter` ifadesini yazar.
#
# Kullanim:
#   dotnet test <proje> --no-build --list-tests | scripts/ci-test-shard.sh <parca> <parca-sayisi>
#
# - Parca numarasi 1'den baslar. Bolme test SINIFI duzeyindedir: ayni sinifin testleri ayni parcada kalir
#   (siniflar IClassFixture<ModulixApiFactory> ve [Collection] paylasir). Tek istisna cok yavas siniflardir (asagida).
# - Dengeleme SUREYE goredir: sinif sureleri scripts/ci-test-timings.tsv dosyasindan okunur (onceki CI kosusunun
#   olcumu; scripts/ci-test-timings-update.sh ile yenilenir). Dosyada olmayan (yeni) sinifin suresi test sayisindan
#   tahmin edilir: 10 + 2 x test sn, en cok 35 sn. Birimler sureye gore buyukten kucuge siralanir, her birim o an
#   en az yuklu parcaya verilir. Girdi ayni oldukca sonuc deterministiktir; her parca ayni listeden kendi payini hesaplar.
# - Cok yavas sinif: bir sinifin testleri sirayla kostugu icin suresi CI_SHARD_SPLIT_SECONDS'i (varsayilan 400 sn)
#   asan sinif tek basina parcanin suresini belirler. Boyle bir sinif test YONTEMI duzeyinde esit dilimlere bolunur ve
#   dilimler ayri parcalara dagitilir (her parca kendi veritabaninda kostugu icin dilimler birbirini etkilemez).
#   Sinifin testleri birbirinin sirasina ya da verisine bagliysa sinifi hizlandir ya da siniri yukselt.
# - Filtre sinif icin `FullyQualifiedName~<Sinif>.` bicimindedir (sondaki nokta onemli: `Foo.` filtresi `FooBar`
#   sinifini yakalamaz), dilim icin `FullyQualifiedName=<Sinif>.<Yontem>` (tam eslesme; [Theory] satirlari birlikte kalir).
# - Parca bos kalirsa (birim sayisi parcadan azsa) hicbir testle eslesmeyen bir ifade yazilir.
set -euo pipefail

shard="${1:?parca numarasi gerekli (1..N)}"
count="${2:?parca sayisi gerekli}"

if ! [[ "$shard" =~ ^[0-9]+$ && "$count" =~ ^[0-9]+$ ]] || ((shard < 1 || shard > count)); then
  echo "gecersiz parca: $shard / $count" >&2
  exit 2
fi

timings="${CI_TEST_TIMINGS:-$(dirname "${BASH_SOURCE[0]}")/ci-test-timings.tsv}"
limit="${CI_SHARD_SPLIT_SECONDS:-400}"

if ! [[ "$limit" =~ ^[0-9]+$ ]] || ((limit < 1)); then
  echo "gecersiz CI_SHARD_SPLIT_SECONDS: $limit" >&2
  exit 2
fi

# Birimler: "<sure>\t<ad>\t<filtre>" satirlari. Test adinin ilk uc parcasi sinif adidir
# (Modulix.IntegrationTests.<Sinif>.<Yontem>(...)); [Theory] satirlari parantezden kesilip tek yonteme iner.
units=$(
  grep -E '^[[:space:]]+Modulix\.IntegrationTests\.' \
    | sed -E 's/^[[:space:]]+//; s/\(.*$//' \
    | LC_ALL=C sort \
    | awk -F. -v timings="$timings" -v limit="$limit" '
        BEGIN {
          while ((getline line < timings) > 0) {
            if (line ~ /^#/ || line == "") continue
            split(line, f, "\t")
            seconds[f[1]] = f[2] + 0
          }
        }
        NF >= 4 {
          cls = $1 "." $2 "." $3
          if (!(cls in tests)) { order[++n] = cls; short[cls] = $3 }
          tests[cls]++
          if ($0 != last) { method[cls, ++methods[cls]] = $0; last = $0 }
        }
        END {
          for (c = 1; c <= n; c++) {
            cls = order[c]
            if (short[cls] in seconds) weight = seconds[short[cls]]
            else { weight = 10 + 2 * tests[cls]; if (weight > 35) weight = 35 }

            pieces = 1
            if (weight > limit) {
              pieces = int((weight + limit - 1) / limit)
              if (pieces > methods[cls]) pieces = methods[cls]
            }
            if (pieces < 2) {
              printf "%.1f\t%s\tFullyQualifiedName~%s.\n", weight, cls, cls
              continue
            }

            # Yontemler ada gore sirali; sirayla dilimlere dagitilir.
            for (p = 0; p < pieces; p++) { filter[p] = ""; size[p] = 0 }
            for (m = 1; m <= methods[cls]; m++) {
              p = (m - 1) % pieces
              filter[p] = filter[p] (size[p] > 0 ? "|" : "") "FullyQualifiedName=" method[cls, m]
              size[p]++
            }
            for (p = 0; p < pieces; p++)
              printf "%.1f\t%s#%d/%d\t%s\n", weight * size[p] / methods[cls], cls, p + 1, pieces, filter[p]
          }
        }' \
    | LC_ALL=C sort -t$'\t' -k1,1nr -k2,2
)

if [ -z "$units" ]; then
  echo "test listesi bos; --list-tests ciktisi okunamadi" >&2
  exit 3
fi

selected=$(
  echo "$units" | awk -F'\t' -v shard="$shard" -v count="$count" '
    {
      # En az yuklu parcayi bul (esitlikte en kucuk numara).
      best = 1
      for (i = 2; i <= count; i++) if (load[i] + 0 < load[best] + 0) best = i
      load[best] += $1
      if (best == shard) picked[++n] = $3
    }
    END {
      for (i = 1; i <= n; i++) print picked[i]
      printf "#yuk %.0f sn (tahmini toplam test suresi)\n", load[shard] > "/dev/stderr"
    }'
)

if [ -z "$selected" ]; then
  echo "FullyQualifiedName=Modulix.IntegrationTests.__bos_parca__"
  exit 0
fi

echo "$selected" | awk '{ printf "%s%s", (NR > 1 ? "|" : ""), $0 }'
echo
