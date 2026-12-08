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
using OpenSim.Region.PhysicsModules.ubODE;
using OpenSim.Region.PhysicsModules.ubODEMeshing;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.Tests.Physics;

/// <summary>
/// The region's stored DisablePhysics setting (the estate tools' "Disable Physics") decides Scene.PhysicsEnabled when
/// the scene is made. The ubODE module, loaded after that, leaves it as the scene set it.
/// </summary>
public class UbOdeStoredDisablePhysicsTests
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
        startup.Set("physics", "ubODE");
        startup.Set("meshing", "ubODEMeshmerizer");
        config.AddConfig("Mesh");
        config.AddConfig("ODEPhysicsSettings");

        INonSharedRegionModule mesher = new ubODEMeshmerizer();
        mesher.Initialise(config);
        mesher.AddRegion(scene);
        mesher.RegionLoaded(scene);

        // The module's Initialise loads and checks the native library; the scene is then made as its AddRegion does.
        // (The test scene already has BasicPhysics as its PhysicsScene, so the ODE scene is held here directly.)
        Type moduleType = typeof(ODEScene).Assembly
            .GetType("OpenSim.Region.PhysicsModules.ubODE.ubODEModule", throwOnError: true)!;
        var module = (INonSharedRegionModule)Activator.CreateInstance(moduleType)!;
        module.Initialise(config);
        var ode = new ODEScene(scene, config, "ubODE", "test");
        try
        {
            ode.RegionLoaded();

            Assert.Equal(!disablePhysics, scene.PhysicsEnabled);
        }
        finally
        {
            ode.Dispose();
        }
    }
}
