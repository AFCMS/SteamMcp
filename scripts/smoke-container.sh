#!/usr/bin/env bash
set -euo pipefail

image=${1:-steam-mcp:local}
volume=$(docker volume create)
container=
cleanup() {
  if [[ -n "$container" ]]; then
    docker rm -f "$container" >/dev/null 2>&1 || true
  fi
  docker volume rm "$volume" >/dev/null
}
trap cleanup EXIT

hardening=(--read-only --cap-drop=ALL --security-opt=no-new-privileges
  --tmpfs /tmp:rw,noexec,nosuid,nodev,size=16m -v "$volume:/data")
docker run --rm --network none "${hardening[@]}" "$image" --version
./scripts/smoke-stdio.sh docker run --rm -i --network none "${hardening[@]}" "$image" serve

container=$(docker run -d "${hardening[@]}" -p 127.0.0.1::8080 \
  -e STEAM_MCP_AllowedHosts=steam-mcp "$image" serve --transport http --host 0.0.0.0 --allow-non-loopback)
for ((attempt=0; attempt<50; attempt++)); do
  if docker exec "$container" dotnet /app/SteamMcp.dll health-check; then
    break
  fi
  sleep 0.2
done
docker exec "$container" dotnet /app/SteamMcp.dll health-check
binding=$(docker port "$container" 8080/tcp)
status=$(curl -sS -w '%{http_code}' "http://$binding/health/ready")
[[ "${status: -3}" == 503 ]]
jq -e '.status == "MissingCredentials"' <<<"${status::-3}" >/dev/null
if docker exec "$container" dotnet /app/SteamMcp.dll health-check --ready; then
  echo "Fresh container unexpectedly reports Steam ready" >&2
  exit 1
fi
