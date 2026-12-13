#!/bin/sh
 
dotnet publish "Source/OpenSim.Server.GridServer/OpenSim.Server.GridServer.csproj" -c Release -r linux-x64 -o ./publish/linux-x64/OpenSim.Server.GridServer 
dotnet publish "Source/OpenSim.Server.RegionServer/OpenSim.Server.RegionServer.csproj" -c Release -r linux-x64 -o ./publish/linux-x64/OpenSim.Server.RegionServer
dotnet publish "Source/OpenSim.Server.MoneyServer/OpenSim.Server.MoneyServer.csproj" -c Release -r linux-x64 -o ./publish/linux-x64/OpenSim.Server.MoneyServer

docker build -t opensim.server.gridserver -f Source/OpenSim.Server.GridServer/Dockerfile -t opensim.server.gridserver:latest .
docker build -t opensim.server.moneyserver -f Source/OpenSim.Server.MoneyServer/Dockerfile -t opensim.server.moneyserver:latest .
docker build -t opensim.server.regionserver -f Source/OpenSim.Server.RegionServer/Dockerfile -t opensim.server.regionserver:latest .

# dotnet publish "Source/OpenSim.Server.GridServer/OpenSim.Server.GridServer.csproj" -c Release -r win-x64 /t:PublishContainer -o ./publish/win-x64/OpenSim.Server.GridServer
# dotnet publish "Source/OpenSim.Server.RegionServer/OpenSim.Server.RegionServer.csproj" -c Release -r win-x64 /t:PublishContainer -o ./publish/win-x64/OpenSim.Server.RegionServer
# dotnet publish "Source/OpenSim.Server.MoneyServer/OpenSim.Server.MoneyServer.csproj" -c Release -r win-x64 -o ./publish/win-x64/OpenSim.Server.MoneyServer


