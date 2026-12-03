# Upstream deployment notes

Verified 2026-12-03. These findings describe upstream artifacts and permissions, not the result of a live Steam sign-in or a hosted OpenAI tunnel.

## Linux Docker Hardened Images

| Purpose | Verified Debian 13 tag | Architectures |
| --- | --- | --- |
| Build | `dhi.io/dotnet:11-sdk-debian13` | `linux/amd64`, `linux/arm64` |
| Run | `dhi.io/aspnetcore:11-debian13` | `linux/amd64`, `linux/arm64` |

Both tags are listed in the [Docker .NET SDK catalog](https://hub.docker.com/hardened-images/catalog/dhi/dotnet/images) and [ASP.NET Core catalog](https://hub.docker.com/hardened-images/catalog/dhi/aspnetcore/images). `docker buildx imagetools inspect` confirmed both platform manifests for each. The images pulled locally; a read-only, network-disabled run of the runtime image confirmed `Microsoft.NETCore.App` and `Microsoft.AspNetCore.App` 11.0.0. Its account entries specify UID and GID `65532:65532`. The app's credential volume must be usable by that numeric identity.

[Docker recommends](https://docs.docker.com/guides/dotnet/containerize/) a build stage on `$BUILDPLATFORM` and publishing with `dotnet publish -a` (map Docker `amd64` to .NET `x64`). Do not assume shell utilities are available in the runtime image. [Docker documents registry authentication](https://docs.docker.com/dhi/how-to/use/) with `docker login dhi.io` or CI-issued credentials; successful local pulls do not imply CI registry access.

## OpenAI tunnel sidecar

The [OpenAI v0.0.22 release](https://github.com/openai/tunnel-client/releases/tag/v0.0.22) publishes `ghcr.io/openai/tunnel-client:v0.0.22`. Registry inspection confirmed Linux AMD64 and ARM64 and index digest `sha256:0a7c53089d4e098c0739ad2ea379130d447a4109d8b8f3124c9efbc8ab59dfb9`. Its [image entry point](https://github.com/openai/tunnel-client/blob/v0.0.22/Dockerfile) already runs `/usr/bin/tunnel-client run`; supply flags only in the Compose command. The image does not declare a non-root user.

The [Docker guide](https://github.com/openai/tunnel-client/blob/v0.0.22/docs/deployment/docker.md) and [configuration reference](https://github.com/openai/tunnel-client/blob/v0.0.22/docs/configuration.md) document `CONTROL_PLANE_TUNNEL_ID`, `MCP_SERVER_URL=http://steam-mcp:8080/mcp`, `MCP_STARTUP_WAIT_TIMEOUT` for retries while MCP starts, and `--control-plane.api-key=file:/run/secrets/openai_runtime_key`. `CONTROL_PLANE_POLL_CHANNELS=main` restricts the sidecar to the configured MCP channel. Only the sidecar needs the key. Docker Compose [mounts file secrets](https://docs.docker.com/compose/how-tos/use-secrets/) read-only from the host, so the chosen sidecar UID must be able to read the private source file. Do not copy the key into the image or pass its contents as a command argument.

The tunnel deployment needs a private Docker bridge with outbound access to Steam and OpenAI, but no host port mappings. Compose [can reset](https://docs.docker.com/reference/compose-file/merge/#reset-value) the base service's port list with `ports: !reset []`. The sidecar's default loopback health/admin listener need not be published.

The [Secure MCP Tunnel guide](https://developers.openai.com/api/docs/guides/secure-mcp-tunnels) and [permissions reference](https://github.com/openai/tunnel-client/blob/v0.0.22/docs/permissions.md) distinguish:

- **Manage the tunnel:** Platform Tunnels Read + Manage; keep any admin key off the daemon.
- **Run or select the tunnel:** Platform Tunnels Read + Use; issue a restricted runtime key with these permissions, and associate only the intended organizations and ChatGPT workspaces. An ID is not a credential.
- **Use the ChatGPT plugin:** [Separate ChatGPT workspace access controls](https://help.openai.com/en/articles/12584461-connecting-custom-mcp-servers-in-chatgpt) apply on the web. Business and Enterprise/Edu have full custom MCP support; Pro has read/fetch support, subject to feature availability. Business workspace creation and publication are for admins/owners; Enterprise/Edu can grant creation and access by role. Create the custom MCP server from **Plugins → Add custom MCP server → Connection → Tunnel** and grant access only to intended users. All users of this plugin query the same Steam account.

The pinned image's [credential-free development command](https://github.com/openai/tunnel-client/blob/v0.0.22/docs/development.md#mcp-tunnel-proxy-test-patterns) is `tunnel-client dev proxy --mcp-server-url <url> --print-json`. Override the image entry point with `--entrypoint /usr/bin/tunnel-client` to run `dev proxy`. A local round trip through this command to the upstream `dev mcp-stub` returned the stub's tools; this checks the released development client, not hosted tunnel authentication.

## Tool and release publishing

The [.NET tool guide](https://learn.microsoft.com/en-us/dotnet/core/tools/global-tools-how-to-create) documents `PackAsTool`, `ToolCommandName`, and installation from local package output. This framework-dependent tool also needs the ASP.NET Core 11 shared framework to support HTTP. The [NuGet flat-container index](https://api.nuget.org/v3-flatcontainer/steammcp/index.json) for the provisional `SteamMcp` ID returned HTTP 404; recheck availability before a publish.

[NuGet Trusted Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing) can authorize new package IDs and versions via an owner-scoped policy for the GitHub repository, workflow filename and optional environment. Grant `id-token: write` only to the release job, obtain the short-lived output from [`NuGet/login`](https://github.com/NuGet/login), and pass it to `dotnet nuget push`. GitHub Actions dependencies are tracked through the repository's [workflow lockfile](../.github/workflows/actions.lock); use the [official generator](https://github.com/github/gh-actions-lock) rather than editing it by hand.
