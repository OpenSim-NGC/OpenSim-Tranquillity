/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.PhysicsModules.Jolt.Tests;

/// <summary>
/// The region's stored DisablePhysics setting (the estate tools' "Disable Physics") decides Scene.PhysicsEnabled when
/// the scene is made. The Jolt module, loaded after that, leaves it as the scene set it. Serial with the other native
/// tests.
/// </summary>
[Collection(JoltNativeSerial.Name)]
public class StoredDisablePhysicsTests
{
    private const int Size = 256;
    private const float Heartbeat = 0.0909f;

    private static JoltScene NewJolt()
    {
        var config = new IniConfigSource();
        IConfig startup = config.AddConfig("Startup");
        startup.Set("physics", "Jolt");
        startup.Set("meshing", "Meshmerizer");
        var jolt = new JoltScene();
        jolt.Initialise(config);
        var heights = new float[Size * Size];
        Array.Fill(heights, 25f);
        jolt.InitialiseWithoutScene("Test Region", Size, Size, heights, 20f, Heartbeat);
        return jolt;
    }

    private static TestScene SceneWithStoredDisablePhysics(bool disablePhysics)
    {
        var helpers = new SceneHelpers();
        UUID id = UUID.Random();
        helpers.SimDataService.StoreRegionSettings(new RegionSettings { RegionUUID = id, DisablePhysics = disablePhysics });
        return helpers.SetupScene("Unit test region", id, 1000, 1000);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RegionLoaded_StoredDisablePhysics_KeepsTheScenesSetting(bool disablePhysics)
    {
        TestScene scene = SceneWithStoredDisablePhysics(disablePhysics);
        Assert.Equal(!disablePhysics, scene.PhysicsEnabled);   // what the scene read from the stored setting
        JoltScene jolt = NewJolt();
        try
        {
            jolt.RegionLoaded(scene);

            Assert.Equal(!disablePhysics, scene.PhysicsEnabled);
        }
        finally { jolt.Dispose(); }
    }
}
