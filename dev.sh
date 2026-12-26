#!/usr/bin/env bash
# Starts the API (http://localhost:5278) and the Angular dev server (http://localhost:4200).
# Ctrl+C stops both; when one of them ends, the other is stopped too.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"

for port in 5278 4200; do
  if (exec 3<>"/dev/tcp/localhost/$port") 2>/dev/null; then
    echo "Port $port is already in use. Is the API or the web UI still running?" >&2
    exit 1
  fi
done

# npm rewrites node_modules/.package-lock.json on every install
if [[ ! web/node_modules/.package-lock.json -nt web/package-lock.json ]]; then
  echo "Installing web packages..."
  (cd web && npm install)
fi

pids=()
stop() {
  trap - EXIT INT TERM
  # Each server runs in its own process group, so this also reaches the processes it started
  for pid in "${pids[@]}"; do kill -TERM -- "-$pid" 2>/dev/null || true; done
  wait || true
}
trap stop EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

setsid dotnet run --project src/BillCrawler.Api --launch-profile http &
pids+=($!)
(cd web && NG_CLI_ANALYTICS=false exec setsid npx ng serve) &
pids+=($!)

echo "Web UI: http://localhost:4200   API: http://localhost:5278   (Ctrl+C stops both)"
code=0
wait -n || code=$?
echo "One of the servers ended (exit code $code), stopping the other." >&2
exit "$code"
