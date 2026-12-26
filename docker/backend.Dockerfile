# syntax=docker/dockerfile:1
#
# Caxadia backend: the ASP.NET Core API and MCP endpoint.
#
#   docker build -f docker/backend.Dockerfile -t caxadia-backend .
#
# Build from the repository root. The container listens on 8080.


# Use the same locked portable framework-dependent build for every runtime image.
# The target runtime selects the appropriate native assets.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0@sha256:75e4e163eab3277548a21815b44d3ac4aef3ecfd86150ab7543ba9074555dc2e AS build
WORKDIR /src

# Restore in its own layer, so it is reused until a project file changes.
# The wildcards make solution-level files optional.
COPY backend/*.slnx backend/*.props backend/*.target[s] backend/global.jso[n] ./
COPY backend/NuGet.Config ./
COPY backend/vendor/ vendor/
COPY backend/Caxadia.Domain/*.csproj backend/Caxadia.Domain/packages.lock.json Caxadia.Domain/
COPY backend/Caxadia.Application/*.csproj backend/Caxadia.Application/packages.lock.json Caxadia.Application/
COPY backend/Caxadia.Infrastructure/*.csproj backend/Caxadia.Infrastructure/packages.lock.json Caxadia.Infrastructure/
COPY backend/Caxadia.Api/*.csproj backend/Caxadia.Api/packages.lock.json Caxadia.Api/
RUN dotnet restore Caxadia.Api/Caxadia.Api.csproj --locked-mode

COPY backend/ ./
# Declared here, not earlier: every RUN after an ARG depends on its value, so
# a new version would otherwise invalidate the cached restore.
ARG VERSION=0.0.0-dev
RUN dotnet publish Caxadia.Api/Caxadia.Api.csproj \
      --configuration Release \
      --self-contained false \
      --no-restore \
      --output /app \
      -p:UseAppHost=false \
      -p:Version="$VERSION" \
      -p:InformationalVersion="$VERSION" \
      -p:IncludeSourceRevisionInInformationalVersion=false


# The portable SkiaSharp package also carries Windows symbols and other
# operating systems. Keep only the target glibc library in the runtime layer.
ARG TARGETARCH
RUN set -eu; \
    case "$TARGETARCH" in amd64) rid=linux-x64 ;; arm64) rid=linux-arm64 ;; *) exit 1 ;; esac; \
    test -s /app/runtimes/$rid/native/libSkiaSharp.so; \
    find /app/runtimes -type f -name 'libSkiaSharp.*' ! -path "/app/runtimes/$rid/native/*" -delete

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:48d998547a4ababd526e52f9d11420393ca8671648025978813ec7f46feae8b4 AS runtime

ARG VERSION=0.0.0-dev
ARG REVISION=""
LABEL org.opencontainers.image.title="caxadia-backend" \
      org.opencontainers.image.description="Caxadia API and MCP endpoint" \
      org.opencontainers.image.source="https://github.com/jagveerllc/caxadia" \
      org.opencontainers.image.licenses="AGPL-3.0-only" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${REVISION}"

WORKDIR /app
COPY --from=build --link /app ./

# ASPNETCORE_HTTP_PORTS=8080 comes from the base image. Optional settings are
# read from /app/config/appsettings.extra.json (the Helm chart mounts it).

# Non-root user provided by the base image (uid 1654).
USER $APP_UID
EXPOSE 8080

HEALTHCHECK --interval=30s --timeout=5s --start-period=60s --start-interval=2s --retries=3 \
  CMD ["dotnet", "Caxadia.Api.dll", "--healthcheck"]

ENTRYPOINT ["dotnet", "Caxadia.Api.dll"]
