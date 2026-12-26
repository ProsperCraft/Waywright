#!/usr/bin/env bash
# Usage: all.sh <vanilla|waywright> [rounds] [shards] [entity code] [extra mods ...]
# Runs every course, split over several throwaway servers at once.
set -eu
here="$(cd "$(dirname "$0")" && pwd)"; mode=$1; rounds=${2:-3}; shards=${3:-4}; ent=${4:-wwlab:walker}; shift $(( $# < 4 ? $# : 4 ))
mapfile -t names < <(grep -oP 'return (C|Cellar)\("\K[^"]+' "$here/Courses.cs")
tmp=$(mktemp -d "$WW_WORK/all.XXXX"); pids=()
for ((s = 0; s < shards; s++)); do
  list=""; for ((i = s; i < ${#names[@]}; i += shards)); do list+="${list:+,}${names[i]}"; done
  "$here/run.sh" "$mode" "$rounds" "$list" "$ent" "$@" > "$tmp/$s" 2>&1 & pids+=($!)
done
for p in "${pids[@]}"; do wait "$p" || true; done
grep -hv -E '^(TOTAL|/)' "$tmp"/[0-9]* | sort > "$tmp/table"; if [ -n "${BRIEF:-}" ]; then awk '{split($3,a,"/"); if (a[1]!=a[2]) print}' "$tmp/table"; else cat "$tmp/table"; fi
grep -h '^TOTAL' "$tmp"/[0-9]* | awk '{split($2,a,"/"); o+=a[1]; t+=a[2]} END {print "TOTAL " o "/" t}'
echo "logs: $(grep -h '^/' "$tmp"/[0-9]* | tr '\n' ' ')"
grep -h 'waywright\] [0-9]* searches' $(grep -h '^/' "$tmp"/[0-9]* | sed 's/$/\/out.txt/') 2>/dev/null | cut -d']' -f3- | sort -t, -k3 | tail -3 || true
grep -h 'Server Error\]\|^ERROR' $(grep -h '^/' "$tmp"/[0-9]* | sed 's/$/\/out.txt/') "$tmp"/[0-9]* 2>/dev/null | cut -c1-250 | sort | uniq -c | head -5 || true
