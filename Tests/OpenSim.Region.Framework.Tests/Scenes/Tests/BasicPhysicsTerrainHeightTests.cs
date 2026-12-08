/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.PhysicsModules.BasicPhysics;
using OpenSim.Region.PhysicsModules.SharedBase;
using OpenSim.Tests.Common;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// The basic engine stands an avatar on the terrain cell under it. The heightmap it is given is serialised with X as
/// the row (height = map[y * sizeX + x], see TerrainChannel.GetFloatsSerialised), so on a region that is not square
/// the row stride must be the region's X size.
/// </summary>
public class BasicPhysicsTerrainHeightTests : OpenSimTestCase
{
    private static BasicScene EngineFor(Scene scene)
    {
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Startup");
        config.Configs["Startup"].Set("physics", "basicphysics");

        BasicScene engine = new();
        ((INonSharedRegionModule)engine).Initialise(config);
        ((INonSharedRegionModule)engine).AddRegion(scene);
        return engine;
    }

    private static float[] TerrainWithMark(uint sizeX, uint sizeY, int markX, int markY, float markHeight)
    {
        TerrainChannel terrain = new((int)sizeX, (int)sizeY);
        for (int x = 0; x < sizeX; x++)
            for (int y = 0; y < sizeY; y++)
                terrain[x, y] = 10f;
        terrain[markX, markY] = markHeight;
        return terrain.GetFloatsSerialised();
    }

    [Theory]
    [InlineData(256u, 512u, 200, 400)]
    [InlineData(512u, 256u, 300, 100)]
    public void Simulate_NonSquareRegion_StandsAvatarOnTerrainUnderIt(uint sizeX, uint sizeY, int x, int y)
    {
        TestHelpers.InMethod();
        Scene scene = new SceneHelpers().SetupScene("wide", UUID.Random(), 1000, 1000, sizeX, sizeY, new IniConfigSource());
        BasicScene engine = EngineFor(scene);
        engine.SetTerrain(TerrainWithMark(sizeX, sizeY, x, y, 42f));
        Vector3 size = new(0.45f, 0.6f, 1.8f);
        PhysicsActor avatar = engine.AddAvatar("avatar", new Vector3(x + 0.5f, y + 0.5f, 60f), Vector3.Zero, size, false);

        engine.Simulate(0.1f);

        Assert.Equal(42f + size.Z, avatar.Position.Z, 0.001f);
    }
}
