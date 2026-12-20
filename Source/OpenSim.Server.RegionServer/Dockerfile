FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
RUN mkdir -p /app/config /app/data /app/logdata && chown app:app /app/config /app/data /app/logdata
ENV CONFIGDIR=/app/config
ENV DATADIR=/app/data
ENV LOGDIR=/app/logdata

USER app
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG configuration=Release
WORKDIR /src
COPY . .

RUN dotnet restore "Source/OpenSim.Server.RegionServer/OpenSim.Server.RegionServer.csproj"

FROM build AS publish
ARG configuration=Release
ARG APP_VERSION=0.0.0-local
ARG GIT_COMMIT=unknown

# Pass the version to dotnet publish
RUN dotnet publish "Source/OpenSim.Server.RegionServer/OpenSim.Server.RegionServer.csproj" \
    --no-restore \
    -c $configuration \
    -o /app/publish \
    -p:InformationalVersion="${APP_VERSION}+${GIT_COMMIT}" \
    /p:UseAppHost=false

FROM base AS opensim.server.regionserver
WORKDIR /app

# Install additional apt packages and clean up cache
USER root
RUN apt-get update && apt-get install -y --no-install-recommends \
    curl \
    libgdiplus \
    libfontconfig1 \
    && rm -rf /var/lib/apt/lists/*

USER app

COPY --from=publish /app/publish .

# Re-declare ARGs after the new FROM instruction
ARG APP_VERSION
ARG GIT_COMMIT

# Expose as OCI labels and runtime environment variables
LABEL org.opencontainers.image.version="$APP_VERSION"
LABEL org.opencontainers.image.revision="$GIT_COMMIT"
ENV APP_VERSION="$APP_VERSION"

ENTRYPOINT ["dotnet", "OpenSim.Server.RegionServer.dll"]