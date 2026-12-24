#!/bin/sh
# 1. Extract the version (e.g., 1.2.3-g4a5b6c7d8e) and commit ID
VERSION=$(nbgv get-version -v SemVer2)
COMMIT=$(nbgv get-version -v GitCommitId)

dotnet publish "Source/OpenSim.Server.GridServer/OpenSim.Server.GridServer.csproj" -c Release -r linux-x64 -o ./publish/linux-x64/OpenSim.Server.GridServer 
dotnet publish "Source/OpenSim.Server.RegionServer/OpenSim.Server.RegionServer.csproj" -c Release -r linux-x64 -o ./publish/linux-x64/OpenSim.Server.RegionServer
dotnet publish "Source/OpenSim.Server.MoneyServer/OpenSim.Server.MoneyServer.csproj" -c Release -r linux-x64 -o ./publish/linux-x64/OpenSim.Server.MoneyServer

docker build \
    --build-arg APP_VERSION=$VERSION \
    --build-arg GIT_COMMIT=$COMMIT \
    -f Source/OpenSim.Server.GridServer/Dockerfile \
    -t opensim.server.gridserver:"$VERSION" \
    -t opensim.server.gridserver:latest .

docker build \
    --build-arg APP_VERSION=$VERSION \
    --build-arg GIT_COMMIT=$COMMIT \
    -f Source/OpenSim.Server.MoneyServer/Dockerfile \
    -t opensim.server.moneyserver:"$VERSION" \
    -t opensim.server.moneyserver:latest .

docker build \
    --build-arg APP_VERSION=$VERSION \
    --build-arg GIT_COMMIT=$COMMIT \
    -f Source/OpenSim.Server.RegionServer/Dockerfile \
    -t opensim.server.regionserver:"$VERSION" \
    -t opensim.server.regionserver:latest .

# dotnet publish "Source/OpenSim.Server.GridServer/OpenSim.Server.GridServer.csproj" -c Release -r win-x64 /t:PublishContainer -o ./publish/win-x64/OpenSim.Server.GridServer
# dotnet publish "Source/OpenSim.Server.RegionServer/OpenSim.Server.RegionServer.csproj" -c Release -r win-x64 /t:PublishContainer -o ./publish/win-x64/OpenSim.Server.RegionServer
# dotnet publish "Source/OpenSim.Server.MoneyServer/OpenSim.Server.MoneyServer.csproj" -c Release -r win-x64 -o ./publish/win-x64/OpenSim.Server.MoneyServer


