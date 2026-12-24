/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.PhysicsModules.BulletS;
using OpenSim.Region.PhysicsModules.Meshing;
using OpenSim.Region.PhysicsModules.ubODE;
using OpenSim.Region.PhysicsModules.ubODEMeshing;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.Tests.Physics;

/// <summary>Object damage by collision with ubODE and BulletSim; the Jolt tests have the same for Jolt.</summary>
public class BulletDamageTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UbOde_ABulletWithoutAScriptDamagesWhatItHits(bool damageSetWhilePhysical)
    {
        TestScene scene = new SceneHelpers().SetupScene();
        IConfigSource config = new IniConfigSource();
        IConfig startup = config.AddConfig("Startup");
        startup.Set("physics", "ubODE");
        startup.Set("meshing", "ubODEMeshmerizer");
        config.AddConfig("Mesh");
        config.AddConfig("ODEPhysicsSettings");
        Start(new ubODEMeshmerizer(), scene, config);
        Type moduleType = typeof(ODEScene).Assembly
            .GetType("OpenSim.Region.PhysicsModules.ubODE.ubODEModule", throwOnError: true)!;
        ((INonSharedRegionModule)Activator.CreateInstance(moduleType)!).Initialise(config);   // loads the native library
        var ode = new ODEScene(scene, config, "ubODE", "test");
        try
        {
            ode.RegionLoaded();
            scene.PhysicsScene = ode;
            BulletHelpers.ABulletWithoutAScriptDamagesWhatItHits(scene, damageSetWhilePhysical);
        }
        finally
        {
            ode.Dispose();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BulletSim_ABulletWithoutAScriptDamagesWhatItHits(bool damageSetWhilePhysical)
    {
        TestScene scene = new SceneHelpers().SetupScene();
        IConfigSource config = new IniConfigSource();
        IConfig startup = config.AddConfig("Startup");
        startup.Set("physics", "BulletSim");
        startup.Set("meshing", "Meshmerizer");
        config.AddConfig("BulletSim");
        Start(new Meshmerizer(), scene, config);
        var bullet = new BSScene();
        INonSharedRegionModule module = bullet;
        module.Initialise(config);
        module.AddRegion(scene);
        scene.PhysicsScene = bullet;
        try
        {
            module.RegionLoaded(scene);
            BulletHelpers.ABulletWithoutAScriptDamagesWhatItHits(scene, damageSetWhilePhysical);
        }
        finally
        {
            module.RemoveRegion(scene);
            bullet.Dispose();
        }
    }

    private static void Start(INonSharedRegionModule mesher, TestScene scene, IConfigSource config)
    {
        mesher.Initialise(config);
        mesher.AddRegion(scene);
        mesher.RegionLoaded(scene);
    }
}
