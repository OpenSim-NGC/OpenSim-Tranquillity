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
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.PhysicsModules.BulletS;
using OpenSim.Region.PhysicsModules.Meshing;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.Tests.Physics;

/// <summary>
/// The region's stored DisablePhysics setting (the estate tools' "Disable Physics") decides Scene.PhysicsEnabled when
/// the scene is made. The BulletSim module, loaded after that, leaves it as the scene set it and passes it to the
/// engine as "Active", which gates BulletSim's separate physics thread.
/// </summary>
public class BulletSimStoredDisablePhysicsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RegionLoaded_StoredDisablePhysics_KeepsTheScenesSetting(bool disablePhysics)
    {
        var helpers = new SceneHelpers();
        UUID id = UUID.Random();
        helpers.SimDataService.StoreRegionSettings(new RegionSettings { RegionUUID = id, DisablePhysics = disablePhysics });
        TestScene scene = helpers.SetupScene("Unit test region", id, 1000, 1000);
        Assert.Equal(!disablePhysics, scene.PhysicsEnabled);   // what the scene read from the stored setting

        IConfigSource config = new IniConfigSource();
        IConfig startup = config.AddConfig("Startup");
        startup.Set("physics", "BulletSim");
        startup.Set("meshing", "Meshmerizer");
        config.AddConfig("BulletSim");

        INonSharedRegionModule mesher = new Meshmerizer();
        mesher.Initialise(config);
        mesher.AddRegion(scene);
        mesher.RegionLoaded(scene);

        var bullet = new BSScene();
        INonSharedRegionModule module = bullet;
        module.Initialise(config);
        module.AddRegion(scene);
        scene.PhysicsScene = bullet;   // as in a region server, where it is the only physics scene (the test scene starts with BasicPhysics)
        try
        {
            module.RegionLoaded(scene);

            Assert.Equal(!disablePhysics, scene.PhysicsEnabled);
            Assert.True(bullet.GetPhysicsParameter("Active", out string active));
            Assert.Equal(!disablePhysics, bool.Parse(active));   // the engine was told the scene's setting
        }
        finally
        {
            module.RemoveRegion(scene);
            bullet.Dispose();
        }
    }
}
