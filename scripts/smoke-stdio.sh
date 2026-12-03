#!/usr/bin/env bash
set -euo pipefail

coproc MCP { exec "$@"; }
server_pid=$MCP_PID
trap 'kill "$server_pid" 2>/dev/null || true' EXIT
exec {input_fd}>&"${MCP[1]}" {output_fd}<&"${MCP[0]}"

protocol_version=2026-07-28

send_request() {
  local id=$1
  local method=$2

  jq -cn \
    --argjson id "$id" \
    --arg method "$method" \
    --arg version "$protocol_version" \
    '{
      jsonrpc: "2.0",
      id: $id,
      method: $method,
      params: {
        _meta: {
          "io.modelcontextprotocol/protocolVersion": $version,
          "io.modelcontextprotocol/clientInfo": {name: "smoke", version: "1"},
          "io.modelcontextprotocol/clientCapabilities": {}
        }
      }
    }' >&"$input_fd"
}

send_request 1 server/discover
IFS= read -r -t 20 -u "$output_fd" line
jq -e --arg version "$protocol_version" \
  '.id == 1 and .result.supportedVersions == [$version]' <<<"$line" >/dev/null

send_request 2 tools/list
IFS= read -r -t 20 -u "$output_fd" line
jq -e '.id == 2 and any(.result.tools[]; .name == "get_library_summary")' <<<"$line" >/dev/null

# Close the two copies of stdin so the server can exit without a signal.
starter_fd=${MCP[1]}
exec {input_fd}>&- {starter_fd}>&-
wait "$server_pid"
