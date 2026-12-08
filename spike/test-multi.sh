#!/usr/bin/env bash
# Stage-1 spike: aggregated multi-sample connectivity test.
# Runs every config in configs-multi/, records per-config verdict, prints a
# per-format success summary.
cd "$(dirname "$0")" || exit 1
mkdir -p logs
PORT=23334
PROBE="https://www.gstatic.com/generate_204"
RESULT=logs/multi-results.tsv
touch "$RESULT"

for f in configs-multi/*.json; do
  name=$(basename "$f" .json)
  grep -q "^$name	" "$RESULT" && continue   # resume: skip already-tested
  ./singbox/sing-box.exe run -c "$f" >/dev/null 2> "logs/$name.err" &
  pid=$!
  sleep 1.2
  code=$(curl -s -o /dev/null -w '%{http_code}' -m 10 -x "socks5h://127.0.0.1:$PORT" "$PROBE" || echo 000)
  kill "$pid" 2>/dev/null
  wait "$pid" 2>/dev/null
  ok=FAIL; [ "$code" = "204" ] && ok=OK
  printf '%s\t%s\t%s\n' "$name" "$ok" "$code" >> "$RESULT"
  echo "$name | $ok | probe=$code"
done

echo "================ summary (format: ok/total) ================"
awk -F'\t' '{key=$1; sub(/-[0-9]+$/,"",key); total[key]++; if($2=="OK") ok[key]++} END {for (k in total) printf "%-28s %d/%d\n", k, ok[k], total[k]}' "$RESULT" | sort
