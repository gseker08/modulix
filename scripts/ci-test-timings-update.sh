#!/usr/bin/env bash
# scripts/ci-test-timings.tsv dosyasini bir CI kosusunun olcumleriyle yeniler (scripts/ci-test-shard.sh bu dosyayla dengeler).
#
# Kullanim: scripts/ci-test-timings-update.sh <kosu-numarasi> [depo]
#   kosu-numarasi: main dalindaki YESIL bir CI kosusu (Actions adresindeki /runs/<numara>).
#   depo: varsayilan gseker08/modulix. `gh` oturumu gerekir.
#
# Her integration-tests parcasinin job kaydindaki "#sure<TAB><Sinif><TAB><test><TAB><sn>" satirlari okunur
# ("En yavas siniflar" adimi yazar). Dilimlere bolunmus sinifin parcalardaki sureleri toplanir.
# Sureler kosudan kosuya biraz oynar; dosyayi her PR'da degil, parca sureleri belirgin ayristiginda yenile.
set -euo pipefail

run="${1:?kosu numarasi gerekli}"
repo="${2:-gseker08/modulix}"
target="$(dirname "${BASH_SOURCE[0]}")/ci-test-timings.tsv"

jobs=$(gh api "repos/$repo/actions/runs/$run/jobs?per_page=100" --jq '.jobs[] | select(.name | startswith("integration-tests")) | .id')
[ -n "$jobs" ] || { echo "kosuda integration-tests job'u yok: $run" >&2; exit 1; }

rows=$(
  for job in $jobs; do
    gh api "repos/$repo/actions/jobs/$job/logs"
  done \
    | tr -d '\r' \
    | sed -n -E 's/^[^#]*#sure\t([A-Za-z0-9_+]+)\t[0-9]+\t([0-9.]+)$/\1\t\2/p' \
    | awk -F'\t' '{ total[$1] += $2 } END { for (c in total) printf "%s\t%.1f\n", c, total[c] }' \
    | LC_ALL=C sort -t$'\t' -k1,1
)
[ -n "$rows" ] || { echo "job kayitlarinda #sure satiri yok (kosu bu adimdan eski olabilir): $run" >&2; exit 1; }

{
  echo "# CI entegrasyon testi sinif sureleri (saniye): scripts/ci-test-shard.sh parcalari bu sureye gore dengeler."
  echo "# Bicim: <Sinif><TAB><toplam test suresi>. Listede olmayan sinifin suresi test sayisindan tahmin edilir."
  echo "# Yenileme: scripts/ci-test-timings-update.sh <main dalindaki yesil CI kosusunun numarasi>"
  echo "# Kaynak: CI kosusu $run ($(date -u +%Y-%m-%d))."
  echo "$rows"
} > "$target"

echo "$(echo "$rows" | wc -l) sinif yazildi: $target"
