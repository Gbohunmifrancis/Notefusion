# NoteFusion C# Web API — multi-stage build.
# Build context is the REPO ROOT (project references span src/), so build with:
#   docker build -f src/NoteFusion.Api/Dockerfile -t notefusion-api .
# docker-compose sets this context/dockerfile pair for you.
#
# API only. The admin dashboard used to be built here and served out of wwwroot; it is now a
# separate Next.js app deployed to Vercel from web-admin/, on its own origin and in the API's
# CORS allow-list. Nothing in this image knows about it.

# ── C# API ────────────────────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first so the NuGet layer caches when only source changes. Copy just the
# project files (and the shared props/solution) that restore needs.
COPY Directory.Build.props NoteFusion.slnx ./
COPY src/NoteFusion.Shared/NoteFusion.Shared.csproj          src/NoteFusion.Shared/
COPY src/NoteFusion.Core/NoteFusion.Core.csproj              src/NoteFusion.Core/
COPY src/NoteFusion.Application/NoteFusion.Application.csproj src/NoteFusion.Application/
COPY src/NoteFusion.Infrastructure/NoteFusion.Infrastructure.csproj src/NoteFusion.Infrastructure/
COPY src/NoteFusion.Api/NoteFusion.Api.csproj                src/NoteFusion.Api/
RUN dotnet restore src/NoteFusion.Api/NoteFusion.Api.csproj -r linux-x64

# Copy the rest of the source and publish a framework-dependent build.
COPY src/ src/
# The brand brief the Social page's Claude drafts read (embedded into NoteFusion.Application).
COPY docs/marketing/ docs/marketing/
RUN dotnet publish src/NoteFusion.Api/NoteFusion.Api.csproj -c Release -r linux-x64 --self-contained false -p:DebugType=None -p:DebugSymbols=false -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

COPY --from=build /app/publish ./

# Not root: the image's own unprivileged user (uid 1654). The API writes nothing to disk. Production runs it as the
# deploy user's uid instead (docker-compose.prod.yml), the owner of the JWT key it reads.
USER $APP_UID

# Kestrel binds Heroku's dynamic $PORT, falling back to 8080 for compose.
CMD sh -c "ASPNETCORE_URLS=http://+:${PORT:-8080} dotnet NoteFusion.Api.dll"
