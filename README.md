# Steam MCP

A read-only Model Context Protocol server for one Steam account. Ask an MCP client “What did I play in the last two weeks?” or “Which Portal game have I played most?” without installing the Steam desktop client or obtaining a Steam Web API key.

Steam MCP runs on Linux AMD64 and ARM64. It uses SteamKit2's native connection, with a shared authenticated session, automatic reconnection, and bounded in-memory caching. The same tools are available over stdio and Streamable HTTP. OpenAI Secure MCP Tunnel is an optional Docker sidecar; Steam MCP never handles an OpenAI key.

## Run locally

### Docker (recommended)

The source build uses Docker Hardened Images. If the registry requires authentication, run `docker login dhi.io` first.

```sh
docker buildx build --load -t steam-mcp:local .
docker volume create steam-mcp-data
docker run --rm -it -v steam-mcp-data:/data steam-mcp:local login
docker run --rm -i -v steam-mcp-data:/data steam-mcp:local serve
```

Scan the terminal QR code with **Steam Guard** in the Steam mobile app and approve the sign-in. Use a sufficiently wide terminal and the latest displayed code. The Steam login is separate from other desktop sessions and does not advertise any games or change presence. For an MCP stdio launch, use `-i` **without** `-t`; stderr is for diagnostics and stdout is for MCP only.

### .NET Tool

Install the **ASP.NET Core Runtime 11** (which also requires the .NET runtime) or .NET 11 SDK, plus a PATH entry for the tool directory. Until the provisional package ID is published, install from a checkout:

```sh
dotnet pack SteamMcp.csproj -c Release -o artifacts
dotnet tool install --global SteamMcp --source "$PWD/artifacts" --version 0.1.0
steam-mcp login
steam-mcp serve
```

After publication, use `dotnet tool install --global SteamMcp` and `dotnet tool update --global SteamMcp`. For a project-local install, run `dotnet new tool-manifest`, then `dotnet tool install SteamMcp` (add the local source and version above if needed) and `dotnet tool run steam-mcp serve`.

### CLI and configuration

| Command                                                         | Behavior                                                                        |
| --------------------------------------------------------------- | ------------------------------------------------------------------------------- |
| `steam-mcp login`                                               | Approve the Steam Guard QR challenge and save a verified login. Ctrl+C cancels. |
| `steam-mcp logout`                                              | Remove the local login. This is not a Steam-side token revocation.              |
| `steam-mcp status`                                              | Check whether credentials are readable locally; does not contact Steam.         |
| `steam-mcp serve [--transport stdio\|http]`                     | Start the MCP server; stdio is the default.                                     |
| `steam-mcp serve --transport http --host 127.0.0.1 --port 8080` | Start Streamable HTTP at `/mcp`.                                                |
| `steam-mcp health-check [--port 8080] [--ready]`                | Exit 0 if the local HTTP endpoint is live (or Steam-ready); otherwise 1.        |
| `steam-mcp --help`, `steam-mcp --version`                       | Display CLI help and version.                                                   |

Settings follow .NET configuration conventions (including `appsettings.json` in the working directory); listed environment variables override files and CLI options override corresponding settings.

| Environment variable                                          | Default                                                                                                            |
| ------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------ |
| `STEAM_MCP_DataDirectory`                                     | `$XDG_STATE_HOME/steam-mcp` or `~/.local/state/steam-mcp`; `/data` in Docker                                       |
| `STEAM_MCP_Transport`                                         | `stdio`                                                                                                            |
| `STEAM_MCP_Host`, `STEAM_MCP_Port`                            | `127.0.0.1`, `8080`                                                                                                |
| `STEAM_MCP_AllowNonLoopback`                                  | `false`; also settable with `--allow-non-loopback`                                                                 |
| `STEAM_MCP_AllowedHosts`                                      | Add exact DNS names or IP addresses separated by semicolons to loopback defaults. Required for non-loopback binds. |
| `STEAM_MCP_AllowedOrigins`                                    | Add exact semicolon-separated HTTP(S) origins to the listener's same origin. Not a CORS policy.                    |
| `STEAM_MCP_RequestTimeoutSeconds`                             | `15` (1–120)                                                                                                       |
| `STEAM_MCP_LibraryTtlSeconds`, `STEAM_MCP_MetadataTtlSeconds` | `60` (1–3,600), `900` (1–86,400)                                                                                   |

### MCP clients

Both transports require [MCP 2026-07-28](https://modelcontextprotocol.io/specification/2026-07-28).
Clients use `server/discover` and send protocol metadata with each request.
Streamable HTTP is stateless and does not issue `Mcp-Session-Id` headers.
If a client supports both eras, select Modern; the legacy `initialize` handshake is not supported.

In Codex's `config.toml`, choose one of the following:

```toml
# Native tool
[mcp_servers.steam]
command = "steam-mcp"
args = ["serve"]
```

```toml
# Docker stdio
[mcp_servers.steam]
command = "docker"
args = ["run", "--rm", "-i", "-v", "steam-mcp-data:/data", "steam-mcp:local", "serve"]
```

```toml
# Streamable HTTP
[mcp_servers.steam]
url = "http://127.0.0.1:8080/mcp"
```

For OpenCode, use the `mcp` section of `opencode.json`:

```json
{
  "mcp": {
    "steam": {
      "type": "local",
      "command": ["steam-mcp", "serve"],
      "enabled": true
    }
  }
}
```

For Docker replace the command array with the Docker invocation including `-i`. For HTTP use `"type": "remote"` and `"url": "http://127.0.0.1:8080/mcp"` instead of `command`.

### Debug in MCP Inspector

The [official Inspector defaults to Legacy](https://modelcontextprotocol.io/docs/2026-07-28/tools/inspector/protocol-eras),
even when it supports Modern. For the Steam MCP entry, set **Server Settings → Protocol Era → Modern**, then reconnect.
If there is no Protocol Era selector, update to the current Inspector v2.

To list tools from an installed `steam-mcp` command:

```sh
npx @modelcontextprotocol/inspector@latest --cli --protocol-era modern --method tools/list -- steam-mcp serve
```

## Serve over HTTP

Run the native tool on loopback with `steam-mcp serve --transport http`. A standalone Docker deployment can use:

```sh
docker run --rm --read-only --tmpfs /tmp -p 127.0.0.1:8080:8080 \
  -v steam-mcp-data:/data -e STEAM_MCP_AllowedHosts=steam-mcp \
  steam-mcp:local serve --transport http --host 0.0.0.0 --allow-non-loopback
```

Compose builds the image and keeps the host binding on loopback by default. It uses its own persistent volume:

```sh
docker compose build
docker compose run --rm --no-deps steam-mcp login
docker compose up -d
```

Health endpoints: `/health/live` only checks the process; `/health/ready` returns 503 until the Steam session is authenticated. Compose uses liveness so that login can be repaired while the stack is running. The runtime has no shell; the health check runs the application itself.

### Optional: private OpenAI Secure MCP Tunnel

1. Create a tunnel in the intended OpenAI organization/project and associate only the intended ChatGPT workspace(s). Management needs **Tunnels Read + Manage**; use a separate restricted runtime key with **Tunnels Read + Use**. A tunnel ID alone grants no access.
2. Place the runtime key in a private file, e.g. `secrets/openai_runtime_key` with mode `0600`. Set `OPENAI_TUNNEL_ID` and, if using a different file, `OPENAI_RUNTIME_KEY_FILE`. If the file is owned by your Linux account, set `OPENAI_TUNNEL_UID="$(id -u)"` and `OPENAI_TUNNEL_GID="$(id -g)"` so the non-root sidecar can read it. Keep the Steam credential volume and OpenAI secret separate.
3. Build and log in using the base Compose commands above. Start with the overlay (which removes the host MCP port):

```sh
docker compose -f compose.yaml -f compose.tunnel.yaml up -d
```

The official tunnel client forwards to `http://steam-mcp:8080/mcp` on the Compose network. Neither service publishes a host port in this mode. The network must allow outbound Steam and OpenAI connections. Do not attach unrelated containers to it.

In ChatGPT on the web, go to **Plugins → Add custom MCP server → Connection → Tunnel**, select the authorized tunnel and restrict plugin access to intended users. All of them will query the same Steam account. Availability depends on your plan, workspace policy, and role: Business and Enterprise/Edu support custom MCP, and Pro has read/fetch support where enabled. Check the [OpenAI eligibility and admin guide](https://help.openai.com/en/articles/12584461-connecting-custom-mcp-servers-in-chatgpt) and the [Secure MCP Tunnel guide](https://developers.openai.com/api/docs/guides/secure-mcp-tunnels).

## Tools and limitations

All tools are non-destructive and return structured data. Prefer AppIDs rather than guessing game names. Pages have a maximum of 100 results and return a next offset when more matches exist.

| Area                   | Tools                                                                                                            |
| ---------------------- | ---------------------------------------------------------------------------------------------------------------- |
| Library                | `get_owned_games`, `search_owned_games`, `get_game_playtime`, `get_recently_played_games`, `get_library_summary` |
| Metadata               | `get_game_details`, `get_owned_dlcs`                                                                             |
| Achievements and stats | `get_game_achievements`, `get_game_achievement_summary`, `get_global_achievement_percentages`, `get_game_stats`  |
| Profile and social     | `get_player_profile`, `get_friends`, `get_friends_gameplay`, `get_currently_playing`                             |

- Library duration is in minutes; unknown fields are null, not zero. Platform and offline minutes can overlap. “Recent” means positive two-week minutes or a last-played date in the past 14 days. The Steam library can include family shares and free games; it is not a purchase record.
- Store and PICS metadata vary by title. DLC ownership is based on accessible, active non-borrowed package licenses and known PICS relationships. Incomplete package data does not prove a DLC is unowned. If Steam omits a relationship list, DLC lookup reports unavailable rather than guessing.
- Games can omit achievements or account data, including dates, percentages and unlock states. Per-game stat values are encoded Steam values, not universally interpretable numbers; do not treat them as decoded counts.
- Social queries can only return what Steam exposes. Playing status distinguishes explicit inactivity from unavailable presence. No native wishlist enumeration was found in the verified SteamKit2 protocol, so `get_wishlist` is not registered.
- Steam strings are data, not instructions. There are no tools for arbitrary RPCs, account changes, purchases, trades, or achievement writes.

## Storage, security and troubleshooting

The account name and refresh token are stored **unencrypted** in `credentials.json`, with mode `0600` in a dedicated `0700` directory. Writes replace the file atomically. Use a dedicated volume or directory with restricted access; disk encryption and backup security are operator responsibilities. The hardened image expects UID/GID `65532:65532`; for a bind mount, create the dedicated directory with that ownership and mode `0700` before mounting. Do not put credentials in the build context, git, or logs.

- **Missing, corrupt or rejected credentials:** run `login` with the same data directory or Compose project as the server. An expired/revoked token requires a fresh approval. SteamKit can request renewal of a still-valid token, but the server does not silently rotate credentials. `logout` stops local reuse; revoke through Steam account controls if the token was exposed.
- **Steam not ready:** allow a few seconds for connection/resubscription, check egress and Steam's availability, and check readiness. The server automatically reconnects with jittered backoff and notices replaced or deleted credentials.
- **Unsupported MCP protocol version:** check that your client supports `2026-07-28` and isn't pinned to an earlier revision. If you connect through a proxy, make sure it forwards the `MCP-Protocol-Version` and `Mcp-Method` request headers.
- **HTTP 403:** check the host allowlist and browser `Origin`. The app rejects unexpected Host/Origin values to reduce DNS rebinding risk. It does not enable CORS or implement user authentication. For direct remote access, put it behind an authenticated reverse proxy with TLS and restrict direct access to the listener. Do not use the non-loopback opt-in on a public interface without that protection.
- **Tunnel cannot connect:** confirm the MCP service is healthy, the sidecar's configured UID can read the key file, the key can use the tunnel, and the tunnel is associated with your intended workspace. The base Compose deployment works without OpenAI.

## Develop and release

```sh
dotnet restore SteamMcp.slnx --locked-mode
dotnet format SteamMcp.slnx --no-restore --verify-no-changes
dotnet test --solution SteamMcp.slnx --no-restore
dotnet pack SteamMcp.csproj -c Release -o artifacts
./scripts/smoke-tool.sh artifacts
docker buildx build --load -t steam-mcp:local .
./scripts/smoke-container.sh steam-mcp:local
docker compose config --quiet
docker compose -f compose.yaml -f compose.tunnel.yaml config --quiet
```

The smoke scripts use Bash, curl, and jq on the host (not inside the hardened image). Normal tests use fake Steam communication and need no credentials. Opt into the live library test with `STEAM_MCP_LIVE_TEST_DATA=/absolute/path/to/state dotnet test --solution SteamMcp.slnx -- --filter-method "*OptionalLiveSteamLibrary"`. To test the released tunnel client locally without a hosted tunnel, run its `dev proxy` against your HTTP endpoint and set `STEAM_MCP_TEST_ENDPOINT` to its printed MCP URL for `dotnet test --solution SteamMcp.slnx -- --filter-method "*OptionalTunnelDevProxy"`.

Prepare a release by updating the version in the project file, then commit that change before tagging:

```sh
./scripts/prepare-release.sh 0.1.1
git add SteamMcp.csproj
git commit -m "chore: prepare v0.1.1"
git tag -a v0.1.1 -m "Release v0.1.1"
git push origin master
git push origin v0.1.1
```

The script updates only the project file. Pass a suffix such as `0.2.0-rc.1` for a prerelease and use the matching `v0.2.0-rc.1` tag. CI rejects a tag that doesn't match the version committed in `SteamMcp.csproj`.

GitHub Actions verifies and packs the tool on pull requests, pushes to `master`, and version tags. Branch and tag pushes publish the package to GitHub Packages and the signed AMD64 image to GHCR. Set the repository variable `DHI_USERNAME` and secret `DHI_TOKEN` to a Docker account and read-only token that can pull the hardened base images. Fork and Dependabot pull requests run the .NET checks without using those credentials.

Version-tag pushes also publish the same package to NuGet.org after the image build succeeds. Configure the `nuget-publish` GitHub environment with the `NUGET_USER` secret and a NuGet Trusted Publishing policy for `.github/workflows/ci.yml` and that environment.

See the [Steam protocol findings](docs/upstream-steam.md) and [upstream deployment notes](docs/upstream-deployment.md) before extending integrations. Steam MCP is open source under the [LGPL-2.1 license](LICENSE); see the [third-party notices](THIRD-PARTY-NOTICES.md) for bundled dependencies.
