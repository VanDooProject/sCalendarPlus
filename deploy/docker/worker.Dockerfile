# check=skip=ConsistentInstructionCasing
# sCalendarPlus worker image (docs/deployment/coolify.md §2). Build context: repository root.
#   docker build -f deploy/docker/worker.Dockerfile -t scalenderplus-worker .
# Framework-dependent, RID-neutral publish (no apphost): the build stage runs natively on the build
# platform and the output runs on any target architecture of the runtime image (linux/amd64, linux/arm64).
# `from` in lower case on purpose: Coolify's default settings insert an `ARG` for every variable, secrets
# included, after each line starting with `FROM`, which stores the values in the image history
# (checked by deploy/coolify/test-build.sh).

from --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 as build
WORKDIR /src
ENV DOTNET_NOLOGO=true DOTNET_CLI_TELEMETRY_OPTOUT=true

# Restore first (cached layer): only project files, lock files and MSBuild/SDK settings.
# No `--mount=type=cache` for ~/.nuget/packages: the restored packages must live in this layer, because
# CI's layer cache (cache-to: type=gha) restores the layer but not cache-mount contents, and the
# `--no-restore` publish below would then find an empty package folder (NETSDK1064).
COPY global.json .editorconfig ./
COPY backend/Directory.Build.props backend/Directory.Packages.props backend/
COPY backend/src/SCalendarPlus.Core/*.csproj backend/src/SCalendarPlus.Core/packages.lock.json backend/src/SCalendarPlus.Core/
COPY backend/src/SCalendarPlus.Application/*.csproj backend/src/SCalendarPlus.Application/packages.lock.json backend/src/SCalendarPlus.Application/
COPY backend/src/SCalendarPlus.Infrastructure/*.csproj backend/src/SCalendarPlus.Infrastructure/packages.lock.json backend/src/SCalendarPlus.Infrastructure/
COPY backend/src/SCalendarPlus.Worker/*.csproj backend/src/SCalendarPlus.Worker/packages.lock.json backend/src/SCalendarPlus.Worker/
RUN dotnet restore backend/src/SCalendarPlus.Worker/SCalendarPlus.Worker.csproj --locked-mode

COPY backend/src/ backend/src/
# OpenApiGenerateDocuments=false: the committed backend/openapi/v1.json is not part of the image.
RUN dotnet publish backend/src/SCalendarPlus.Worker/SCalendarPlus.Worker.csproj --no-restore --configuration Release --output /app \
      -p:UseAppHost=false -p:OpenApiGenerateDocuments=false

# Most package licenses require shipping their copyright notice and text with the binaries.
COPY deploy/docker/nuget-notices.sh deploy/docker/
COPY deploy/licenses/ deploy/licenses/
RUN bash deploy/docker/nuget-notices.sh /app deploy/licenses > /tmp/notices \
    && mv /tmp/notices /app/THIRD-PARTY-NOTICES.txt

# Chiseled Ubuntu: no shell or package manager, runs as the non-root `app` user (UID 1654).
from mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled as runtime
ARG VERSION=0.0.0-dev
ARG REVISION=unknown
LABEL org.opencontainers.image.title="scalenderplus-worker" \
      org.opencontainers.image.description="sCalendarPlus background job worker" \
      org.opencontainers.image.source="https://github.com/VanDooProject/sCalendarPlus" \
      org.opencontainers.image.version="${VERSION:-0.0.0-dev}" \
      org.opencontainers.image.revision="${REVISION:-unknown}"
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8081
COPY --from=build --chown=root:root /app ./
USER $APP_UID
EXPOSE 8081
# Built-in probe (no curl in chiseled images): GET /health/ready on localhost, exit 0/1.
HEALTHCHECK --interval=15s --timeout=5s --start-period=30s --retries=5 \
  CMD ["dotnet", "SCalendarPlus.Worker.dll", "healthcheck"]
ENTRYPOINT ["dotnet", "SCalendarPlus.Worker.dll"]
