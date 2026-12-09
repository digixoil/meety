# Meety application image: React build + ASP.NET Core server, non-root, no SDK or Node at runtime.
# Base images are pinned by tag (same pins as .woodpecker/ci.yaml); see doc/development.md.
#
# Several platforms (releases: linux/amd64 and linux/arm64): the web and server stages run on the
# build machine's platform, because their output is the same for every platform (static files, and
# a framework-dependent server without native assets). Only the runtime stage uses the target's base
# image, and it only copies, so no emulation is needed to build.
# BUILDPLATFORM is set by BuildKit; the legacy builder leaves it empty, and "linux" then means this
# machine's architecture. Never give it a default with ARG: that would replace BuildKit's value.
#
#   docker build -t meety:dev \
#     --build-arg SOURCE_REVISION_ID=$(git rev-parse --verify -q HEAD) \
#     --build-arg SOURCE_BRANCH=$(git branch --show-current) .

ARG NODE_IMAGE=node:24.19.0-slim
ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0.404-noble
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0.15-noble-chiseled

# ---- web: Vite production build -------------------------------------------------------------
FROM --platform=${BUILDPLATFORM:-linux} ${NODE_IMAGE} AS web
WORKDIR /src/Meety.Web
COPY src/Meety.Web/package.json src/Meety.Web/package-lock.json src/Meety.Web/.npmrc ./
RUN npm ci --no-audit
COPY src/Meety.Web/ ./
RUN npx tsc -b && npx vite build --outDir /out/wwwroot --emptyOutDir

# ---- server: restore and publish Meety.Server only (tests are not part of the image) -------
FROM --platform=${BUILDPLATFORM:-linux} ${SDK_IMAGE} AS server
ARG SOURCE_REVISION_ID=""
ARG SOURCE_BRANCH=""
ARG REPOSITORY_URL=""
WORKDIR /src
COPY src/global.json src/nuget.config src/Directory.Build.props src/Directory.Build.targets src/Directory.Packages.props ./
COPY src/Meety.Server/Meety.Server.csproj src/Meety.Server/packages.lock.json Meety.Server/
RUN \
    dotnet restore Meety.Server/Meety.Server.csproj --locked-mode
COPY src/Meety.Server/ Meety.Server/
# CI may resolve the commit into Meety.Server/.source-revision: on tag builds the pipeline's
# commit variable can name the annotated tag object instead of the tagged commit.
RUN \
    revision="${SOURCE_REVISION_ID}"; \
    if [ -s Meety.Server/.source-revision ]; then revision="$(cat Meety.Server/.source-revision)"; fi; \
    dotnet publish Meety.Server/Meety.Server.csproj -c Release --no-restore -o /out/app \
      -p:SourceRevisionId="${revision}" \
      -p:SourceBranch="${SOURCE_BRANCH}" \
      -p:RepositoryUrl="${REPOSITORY_URL}" \
      -p:EnableSourceControlManagerQueries=false \
      -p:UseAppHost=false \
 && mkdir -p /out/data/keys

# ---- runtime ---------------------------------------------------------------------------------
FROM ${RUNTIME_IMAGE} AS runtime
WORKDIR /app
COPY --from=server /out/app ./
COPY --from=web /out/wwwroot ./wwwroot
# Writable key ring directory for the non-root user (1654 = $APP_UID in .NET images); a named
# volume mounted here starts with this ownership.
COPY --from=server --chown=1654:1654 /out/data /data
# Chiseled images run as the non-root "app" user ($APP_UID) by default.
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_gcServer=0 \
    Logging__Console__FormatterName=json \
    Logging__Console__FormatterOptions__TimestampFormat=yyyy-MM-ddTHH:mm:ss.fffZ \
    Meety__DataProtection__KeysPath=/data/keys
EXPOSE 8080
HEALTHCHECK --interval=15s --timeout=5s --start-period=20s --retries=3 \
  CMD ["dotnet", "Meety.Server.dll", "--probe"]
ENTRYPOINT ["dotnet", "Meety.Server.dll"]
