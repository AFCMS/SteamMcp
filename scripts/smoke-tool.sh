#!/usr/bin/env bash
set -euo pipefail

packages=$(realpath "${1:?Usage: smoke-tool.sh PACKAGE_DIRECTORY [VERSION]}")
version=${2:-0.1.0}
scratch=$(mktemp -d)
server_pid=
cleanup() {
  if [[ -n "$server_pid" ]]; then
    kill "$server_pid" 2>/dev/null || true
    wait "$server_pid" 2>/dev/null || true
  fi
  rm -rf -- "$scratch"
}
trap cleanup EXIT
export STEAM_MCP_DataDirectory="$scratch/data"

dotnet tool install SteamMcp --tool-path "$scratch/bin" --source "$packages" --version "$version"
tool="$scratch/bin/steam-mcp"
[[ $("$tool" --version 2>&1) == "$version" ]]
"$tool" --help >/dev/null 2>&1
if "$tool" status; then
  echo "Fresh install unexpectedly has saved credentials" >&2
  exit 1
else
  [[ $? == 1 ]]
fi
./scripts/smoke-stdio.sh "$tool" serve

port=${STEAM_MCP_SMOKE_PORT:-18088}
"$tool" serve --transport http --port "$port" &
server_pid=$!
for ((attempt=0; attempt<100; attempt++)); do
  kill -0 "$server_pid"
  if "$tool" health-check --port "$port"; then
    break
  fi
  sleep 0.1
done
"$tool" health-check --port "$port"
curl -fsS "http://127.0.0.1:$port/health/live" | jq -e '.status == "live"' >/dev/null
! "$tool" health-check --port "$port" --ready
