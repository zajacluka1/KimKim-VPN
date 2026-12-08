#!/usr/bin/env bash
# Stage-1 spike: live connectivity test per format.
# Runs each generated sing-box config as a LOCAL mixed proxy (no TUN, no route
# changes), then probes generate_204 and api.ipify.org through it.
cd "$(dirname "$0")" || exit 1
mkdir -p logs
PORT=23334
PROBE="https://www.gstatic.com/generate_204"
IPAPI="https://api.ipify.org"

BASE_IP=$(curl -s -m 10 "$IPAPI" || echo "direct-failed")
echo "direct exit ip: $BASE_IP"
echo "------------------------------------------------"

for f in configs/*.json; do
  name=$(basename "$f" .json)
  ./singbox/sing-box.exe run -c "$f" >/dev/null 2> "logs/$name.err" &
  pid=$!
  sleep 1.5
  code=$(curl -s -o /dev/null -w '%{http_code}' -m 12 -x "socks5h://127.0.0.1:$PORT" "$PROBE" || echo 000)
  ip=$(curl -s -m 12 -x "socks5h://127.0.0.1:$PORT" "$IPAPI" || echo "-")
  kill "$pid" 2>/dev/null
  wait "$pid" 2>/dev/null
  echo "$name | probe=$code | exit_ip=$ip"
done
