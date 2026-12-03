FROM --platform=$BUILDPLATFORM dhi.io/dotnet:11-sdk-debian13 AS build

ARG VERSION=0.1.0
USER 0:0
WORKDIR /src

COPY SteamMcp.csproj packages.lock.json ./
RUN dotnet restore SteamMcp.csproj --locked-mode

COPY Program.cs README.md LICENSE THIRD-PARTY-NOTICES.md ./
COPY src/ src/

# The output is portable IL; the target-platform runtime below supplies the native framework.
RUN dotnet publish SteamMcp.csproj \
    --no-restore \
    --configuration Release \
    -p:UseAppHost=false \
    -p:Version="$VERSION" \
    --output /app \
    && install -d -m 0700 /volume/data


FROM dhi.io/aspnetcore:11-debian13

LABEL org.opencontainers.image.title="Steam MCP" \
    org.opencontainers.image.description="Read-only MCP server for Steam accounts" \
    org.opencontainers.image.source="https://github.com/AFCMS/SteamMcp" \
    org.opencontainers.image.licenses="LGPL-2.1-only"

WORKDIR /app
COPY --from=build /app/ /app/
COPY --from=build --chown=65532:65532 /volume/ /

ENV STEAM_MCP_DataDirectory=/data
USER 65532:65532
VOLUME ["/data"]
EXPOSE 8080

ENTRYPOINT ["dotnet", "/app/SteamMcp.dll"]
CMD ["serve"]
