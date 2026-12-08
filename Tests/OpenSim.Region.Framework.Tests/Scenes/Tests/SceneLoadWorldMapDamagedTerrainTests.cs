/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Collections.Generic;
using System.Net;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Console;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// Loads the region's terrain when a stored terrain or baked terrain row cannot be decoded. The damaged map used to
/// be taken as the region's terrain, and a damaged baked map was copied into a missing terrain row. Now a damaged
/// row is treated as unreadable, the region runs on the baked map or the initial terrain, and neither stored row is
/// written over at load, so the operator still has the original row.
///
/// The stub store decodes its blobs the way the SQLite, MySQL and PostgreSQL stores do, through
/// TerrainData.CreateFromDatabaseBlobFactory, and records every write.
/// </summary>
public class SceneLoadWorldMapDamagedTerrainTests : OpenSimTestCase
{
    private const float StoredHeight = 30f;
    private const float BakedHeight = 40f;

    private sealed class Store
    {
        public byte[] Terrain;
        public byte[] Baked;
        public readonly List<TerrainData> StoredTerrain = new();
        public readonly List<TerrainData> StoredBaked = new();

        public ISimulationDataService Service()
        {
            return StubProxy.Create<ISimulationDataService>((method, args) =>
            {
                switch (method.Name)
                {
                    case nameof(ISimulationDataService.LoadRegionSettings):
                        return (true, new RegionSettings());
                    case nameof(ISimulationDataService.LoadTerrain) when args.Length == 4:
                        return (true, Decode(Terrain, args));
                    case nameof(ISimulationDataService.LoadBakedTerrain):
                        return (true, Decode(Baked, args));
                    case nameof(ISimulationDataService.StoreTerrain):
                        StoredTerrain.Add((TerrainData)args[0]);
                        return (true, null);
                    case nameof(ISimulationDataService.StoreBakedTerrain):
                        StoredBaked.Add((TerrainData)args[0]);
                        return (true, null);
                }
                return (false, null);
            });
        }

        private static TerrainData Decode(byte[] blob, object[] args)
        {
            if (blob is null)
                return null;
            return TerrainData.CreateFromDatabaseBlobFactory(
                (int)args[1], (int)args[2], (int)args[3], (int)DBTerrainRevision.Variable2DGzip, blob);
        }
    }

    private static byte[] Blob(float height)
    {
        TerrainData td = new TerrainData(256, 256, 256);
        td.ClearLand(height);
        return (byte[])td.ToCompressedTerrainSerializationV2DGzip();
    }

    private static byte[] Truncated(float height)
    {
        byte[] blob = Blob(height);
        return blob[..(blob.Length / 2)];
    }

    private static TestScene LoadScene(Store store)
    {
        MainConsole.Instance = new MockConsole();

        RegionInfo regInfo = new RegionInfo(1000, 1000, new IPEndPoint(IPAddress.Loopback, 9000), "127.0.0.1")
        {
            RegionName = "terrain test",
            RegionID = UUID.Random(),
            RegionSizeX = 256,
            RegionSizeY = 256,
        };

        IniConfigSource config = new IniConfigSource();
        config.AddConfig("Terrain").Set("InitialTerrain", "flat");

        TestScene scene = new TestScene(regInfo, new AgentCircuitManager(), store.Service(), null, config, null);
        scene.LoadWorldMap();
        return scene;
    }

    private static void AssertAllHeights(float expected, ITerrainChannel map)
    {
        Assert.NotNull(map);
        Assert.Equal(expected, map[0, 0]);
        Assert.Equal(expected, map[255, 255]);
    }

    [Fact]
    public void LoadWorldMap_DamagedTerrainWithReadableBaked_RunsOnBakedAndWritesNothing()
    {
        Store store = new() { Terrain = Truncated(StoredHeight), Baked = Blob(BakedHeight) };

        TestScene scene = LoadScene(store);

        AssertAllHeights(BakedHeight, scene.Heightmap);
        Assert.Empty(store.StoredTerrain);
        Assert.Empty(store.StoredBaked);
    }

    [Fact]
    public void LoadWorldMap_MissingTerrainWithDamagedBaked_StoresInitialTerrainAndKeepsBakedRow()
    {
        Store store = new() { Terrain = null, Baked = Truncated(BakedHeight) };

        TestScene scene = LoadScene(store);

        AssertAllHeights(TerrainData.DefaultTerrainHeight, scene.Heightmap);
        TerrainData stored = Assert.Single(store.StoredTerrain);
        Assert.Equal(TerrainData.DefaultTerrainHeight, stored[255, 255]);
        Assert.Empty(store.StoredBaked);
    }

    [Fact]
    public void LoadWorldMap_DamagedTerrainAndBaked_RunsOnUntaintedInitialTerrainAndWritesNothing()
    {
        Store store = new() { Terrain = Truncated(StoredHeight), Baked = Truncated(BakedHeight) };

        TestScene scene = LoadScene(store);

        AssertAllHeights(TerrainData.DefaultTerrainHeight, scene.Heightmap);
        AssertAllHeights(TerrainData.DefaultTerrainHeight, scene.Bakedmap);
        Assert.False(scene.Heightmap.GetTerrainData().IsTainted());
        Assert.Empty(store.StoredTerrain);
        Assert.Empty(store.StoredBaked);
    }

    [Fact]
    public void LoadWorldMap_ReadableTerrainWithDamagedBaked_BakesFromTerrainInMemoryOnly()
    {
        Store store = new() { Terrain = Blob(StoredHeight), Baked = Truncated(BakedHeight) };

        TestScene scene = LoadScene(store);

        AssertAllHeights(StoredHeight, scene.Heightmap);
        AssertAllHeights(StoredHeight, scene.Bakedmap);
        Assert.Empty(store.StoredTerrain);
        Assert.Empty(store.StoredBaked);
    }
}
