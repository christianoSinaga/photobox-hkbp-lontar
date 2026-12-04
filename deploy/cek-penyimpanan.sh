#!/usr/bin/env bash
# Ringkasan pemakaian disk photobox di VPS.
# Jalankan dari folder proyek:  bash deploy/cek-penyimpanan.sh
set -euo pipefail
cd "$(dirname "$0")/.."

echo "== Disk VPS =="
df -h / | awk 'NR == 1 || NR == 2'
used=$(df --output=pcent / | tail -1 | tr -dc '0-9')
if [ "$used" -ge 90 ]; then
  echo "!! BAHAYA: disk terpakai ${used}%. Segera backup lalu bersihkan (lihat DEPLOY.md)."
elif [ "$used" -ge 80 ]; then
  echo "!  Peringatan: disk terpakai ${used}%. Pertimbangkan backup dan membersihkan cache Docker."
fi
echo

echo "== Docker (image, cache build, volume) =="
docker system df
echo

echo "== Foto photobox (volume photobox-data) =="
docker compose exec -T app sh -c '
  cd /data
  du -sh sessions photos 2>/dev/null
  count=$(find sessions -mindepth 1 -maxdepth 1 -type d | wc -l)
  echo "Jumlah sesi (tamu): $count"
  if [ "$count" -gt 0 ]; then
    total=$(du -sk sessions | cut -f1)
    echo "Rata-rata per sesi: $((total / count / 1024)).$(( (total / count % 1024) * 10 / 1024 )) MB"
  fi
'
